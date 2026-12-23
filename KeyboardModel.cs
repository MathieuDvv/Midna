using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Midna;

/// <summary>
/// The English typing model: likely next letters, word completions and typo fixes, all worked out on this PC.
/// The decision rules and their values are those of the makes-sense keyboard firmware.
/// </summary>
internal sealed class KeyboardModel
{
    private const int StartSymbol = 1, UnknownSymbol = 8, SpaceSymbol = 9, DigitSymbol = 16, FirstLetter = 17;
    private const string Marks = " '.,?!-";
    private const int LongestCompletion = 16, LongestWord = 24, MostListed = 32;
    // What a wrong completion costs in keystrokes, and how sure a fix must be.
    private const float WrongCost = 2, FixAt = 0.9f;
    // Log-weights: keeping an unlisted word, a likely slip, and an unlikely one.
    private const float KeepWeight = -0.010050336f, LikelySlip = -6.2265367f, UnlikelySlip = -9.7330946f;

    private readonly KeyboardNetwork network;
    private readonly KeyboardWords words;
    private readonly List<int> held = [];
    private readonly float[] scores = new float[KeyboardNetwork.Symbols];

    internal static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "KeyboardModel");
    internal static bool Available => File.Exists(ModelPath(DirectoryPath));
    private static string ModelPath(string directory) => Path.Combine(directory, "model-s2.bin");

    internal KeyboardModel(string directory) : this(ModelPath(directory), Path.Combine(directory, "words.bin")) { }

    internal KeyboardModel(string model, string wordList)
    {
        network = new(model);
        words = new(wordList);
    }

    /// <summary>The three likeliest next letters, likeliest first.</summary>
    internal string NextLetters(string text)
    {
        Read(Window(Clean(text), CompletionRoom));
        return string.Concat(Enumerable.Range(0, 26).OrderByDescending(letter => scores[FirstLetter + letter]).Take(3).Select(letter => (char)('a' + letter)));
    }

    /// <summary>What would finish the text at the cursor, or nothing when a guess is not worth the risk.</summary>
    internal string Complete(string text)
    {
        string before = text.TrimEnd(' ');
        // The model reads lower case, so it cannot start a sentence.
        if (before.Length == 0 || text.EndsWith(' ') && before[^1] is '.' or '?' or '!') return "";
        string clean = Clean(text), word = clean[WordStart(clean)..].TrimStart('\'').ToLowerInvariant();
        string[]? listed = null;
        if (word.Length > 0)
        {
            if (word.Length > LongestWord) return "";
            listed = words.StartingWith(word).Take(MostListed + 1).ToArray();
            if (listed.Length == 0) return "";
            // Too many words start like this to choose from, so let the model write freely.
            if (listed.Length > MostListed) listed = null;
        }

        Read(Window(clean, CompletionRoom));
        string draft = "", best = "";
        float chance = 1, bestValue = 0;
        while (true)
        {
            int pick = -1;
            float allowed = 0;
            for (int symbol = 0; symbol < scores.Length; symbol++)
            {
                if (listed is not null)
                {
                    if (!KeepsListed(CharacterOf(symbol))) continue;
                    allowed += MathF.Exp(scores[symbol]);
                }
                if (pick < 0 || scores[symbol] > scores[pick]) pick = symbol;
            }
            float value = chance * (draft.Length - 1) - (1 - chance) * WrongCost;
            if (draft.Length > 0 && value > bestValue) (best, bestValue) = (draft, value);
            char next = pick < 0 ? '\0' : CharacterOf(pick);
            if (next == '\0' || draft.Length == LongestCompletion) return best;
            chance *= listed is null ? MathF.Exp(scores[pick]) : MathF.Exp(scores[pick]) / allowed;
            draft += next;
            if (listed is not null && InWord(next)) word += next;
            else listed = null;
            Step(pick);
        }

        bool KeepsListed(char next) => InWord(next)
            ? listed.Any(entry => entry.Length > word.Length && entry[word.Length] == next && entry.StartsWith(word, StringComparison.Ordinal))
            : listed.Contains(word);
    }

    /// <summary>The text with the word before its final space fixed, or null when that word should stay.</summary>
    /// <param name="usKey">What the key that types a letter would type on a US board, so slips are judged by where the keys are.</param>
    internal string? Correct(string text, Func<char, char>? usKey = null)
    {
        if (!text.EndsWith(' ')) return null;
        int start = text.LastIndexOf(' ', Math.Max(0, text.Length - 2)) + 1;
        string typed = text[Math.Min(start, text.Length - 1)..^1], low = typed.ToLowerInvariant();
        if (typed.Length is 0 or > LongestWord + 1 || !typed.All(char.IsAsciiLetter) || words.Contains(low) || !ReadsAsEnglish(text[..start])) return null;
        string[] options = [.. words.StartingWith(low[..1]).Where(word => word.Length > 1 && OneEditAway(low, word)), low];
        if (options.Length == 1) return null;
        // In order, words that start alike follow each other and their shared letters are read once.
        Array.Sort(options, StringComparer.Ordinal);

        Read(Window(Clean(text[..start]), KeyboardNetwork.Context - 2 - options.Max(word => word.Length)));
        int origin = held.Count;
        var after = new List<float[]> { scores.ToArray() };
        string previous = "";
        string? chosen = null;
        float bestScore = float.NegativeInfinity;
        var results = new List<float>();
        foreach (string option in options)
        {
            int shared = 0;
            while (shared < previous.Length && shared < option.Length && previous[shared] == option[shared]) shared++;
            Truncate(origin + shared);
            after.RemoveRange(shared + 1, after.Count - shared - 1);
            foreach (char letter in option[shared..])
            {
                Step(SymbolOf(letter));
                after.Add(scores.ToArray());
            }
            float score = after[option.Length][SpaceSymbol];
            for (int i = 0; i < option.Length; i++) score += after[i][SymbolOf(option[i])];
            score += option == low ? KeepWeight : LikelyMistake(option, low, usKey ?? (letter => letter)) ? LikelySlip : UnlikelySlip;
            results.Add(score);
            if (score > bestScore) (chosen, bestScore) = (option, score);
            previous = option;
        }
        if (chosen == low || 1 / results.Sum(score => MathF.Exp(score - bestScore)) < FixAt) return null;
        if (typed.Length > 1 && typed.All(char.IsAsciiLetterUpper)) chosen = chosen!.ToUpperInvariant();
        else if (char.IsAsciiLetterUpper(typed[0])) chosen = char.ToUpperInvariant(chosen![0]) + chosen[1..];
        return text[..start] + chosen + " ";
    }

    // Reading

    private const int CompletionRoom = KeyboardNetwork.Context - 1 - LongestCompletion;

    /// <summary>Brings the model to these symbols, rereading only what changed, with the scores of what follows.</summary>
    private void Read(List<int> wanted)
    {
        int same = 0;
        while (same < held.Count && same < wanted.Count - 1 && held[same] == wanted[same]) same++;
        Truncate(same);
        for (int i = same; i < wanted.Count; i++) Step(wanted[i]);
    }

    private void Step(int symbol)
    {
        network.Step(symbol, scores);
        held.Add(symbol);
    }

    private void Truncate(int length)
    {
        network.Truncate(length);
        if (length < held.Count) held.RemoveRange(length, held.Count - length);
    }

    /// <summary>The start mark and the whole text, or the end of a longer text from the start of a word.</summary>
    private static List<int> Window(string text, int room)
    {
        var symbols = new List<int>(room);
        if (text.Length < room) symbols.Add(StartSymbol);
        else if (text.Length > room)
        {
            text = text[^room..];
            text = text[(text.IndexOf(' ') + 1)..];
        }
        for (int i = 0; i < text.Length; i++)
            if (text[i] != ' ' || i == 0 || text[i - 1] != ' ') symbols.Add(SymbolOf(text[i]));
        if (symbols.Count == 0) symbols.Add(SpaceSymbol);
        return symbols;
    }

    private static string Clean(string text) => text.Replace("<", "").Replace(">", "");
    private static bool InWord(char value) => char.IsAsciiLetter(value) || value == '\'';

    private static int WordStart(string text)
    {
        int start = text.Length;
        while (start > 0 && InWord(text[start - 1])) start--;
        return start;
    }

    private static int SymbolOf(char value) =>
        char.IsAsciiLetter(value) ? FirstLetter + (value | 0x20) - 'a' :
        char.IsAsciiDigit(value) ? DigitSymbol :
        Marks.IndexOf(value) is >= 0 and var mark ? SpaceSymbol + mark : UnknownSymbol;

    /// <summary>What a symbol types, or zero for one that ends a completion.</summary>
    private static char CharacterOf(int symbol) =>
        symbol >= FirstLetter ? (char)('a' + symbol - FirstLetter) :
        symbol >= SpaceSymbol && symbol < SpaceSymbol + Marks.Length ? Marks[symbol - SpaceSymbol] : '\0';

    /// <summary>Whether most of the last few words are English, so words of another language are not "fixed" into English ones.</summary>
    private bool ReadsAsEnglish(string text)
    {
        string[] recent = [.. text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('\'', '.', ',', '?', '!', '-', ':', ';', '"', '(', ')')).Where(word => word.Any(char.IsAsciiLetter)).TakeLast(6)];
        return recent.Count(words.Contains) * 3 >= recent.Length * 2;
    }

    // Typing slips

    /// <summary>Whether one letter added, dropped, replaced or swapped with its neighbor separates two words.</summary>
    private static bool OneEditAway(string typed, string word)
    {
        int at = FirstDifference(typed, word);
        if (typed.Length == word.Length)
            return at < typed.Length && (Same(at + 1, at + 1) || Swapped(typed, word, at));
        return typed.Length + 1 == word.Length ? Same(at, at + 1) : typed.Length == word.Length + 1 && Same(at + 1, at);

        bool Same(int typedFrom, int wordFrom) => typed.AsSpan(typedFrom).SequenceEqual(word.AsSpan(wordFrom));
    }

    /// <summary>Whether fingers often slip this way: a neighboring key, two letters swapped, one missed or one doubled.</summary>
    private static bool LikelyMistake(string meant, string typed, Func<char, char> usKey)
    {
        int at = FirstDifference(typed, meant);
        if (typed.Length < meant.Length) return true;
        if (typed.Length == meant.Length) return Touch(typed[at], meant[at]) || Swapped(typed, meant, at);
        char extra = typed[at];
        return at > 0 && (typed[at - 1] == extra || Touch(typed[at - 1], extra)) || at + 1 < typed.Length && Touch(typed[at + 1], extra);

        bool Touch(char left, char right) => char.IsAsciiLetter(left) && char.IsAsciiLetter(right) && KeysTouch(usKey(left), usKey(right));
    }

    private static int FirstDifference(string left, string right)
    {
        int at = 0;
        while (at < left.Length && at < right.Length && left[at] == right[at]) at++;
        return at;
    }

    private static bool Swapped(string typed, string word, int at) => at + 1 < typed.Length && typed[at] == word[at + 1] &&
        typed[at + 1] == word[at] && typed.AsSpan(at + 2).SequenceEqual(word.AsSpan(at + 2));

    // The letter positions of a US board. AZERTY types M with the semicolon key.
    private static readonly (string Keys, float Shift)[] Rows = [("qwertyuiop", 0), ("asdfghjkl;", 0.25f), ("zxcvbnm", 0.75f)];

    private static bool KeysTouch(char left, char right)
    {
        if (left == right || Place(left) is not var (row, x) || Place(right) is not var (otherRow, otherX)) return false;
        return Math.Abs(row - otherRow) <= 1 && Math.Abs(x - otherX) <= 1.1f;

        static (int Row, float X)? Place(char key)
        {
            int row = Array.FindIndex(Rows, entry => entry.Keys.Contains(key));
            return row < 0 ? null : (row, Rows[row].Keys.IndexOf(key) + Rows[row].Shift);
        }
    }
}
