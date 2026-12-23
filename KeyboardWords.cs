using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Midna;

/// <summary>The English words the typing model may finish or correct to, read from the keyboard firmware's packed list (MKW1).</summary>
internal sealed class KeyboardWords
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz'";
    private const int End = 27, Start = 27, Longest = 24, MaxShared = 15, LetterTables = 56;
    private readonly HashSet<string> known;
    private readonly string[] sorted;

    internal KeyboardWords(string path)
    {
        known = Read(File.ReadAllBytes(path));
        sorted = [.. known];
        Array.Sort(sorted, StringComparer.Ordinal);
    }

    internal int Count => sorted.Length;
    internal bool Contains(string word) => known.Contains(word);

    /// <summary>The words that start with <paramref name="prefix"/>, in order.</summary>
    internal IEnumerable<string> StartingWith(string prefix)
    {
        int at = Array.BinarySearch(sorted, prefix, StringComparer.Ordinal);
        for (at = at < 0 ? ~at : at; at < sorted.Length && sorted[at].StartsWith(prefix, StringComparison.Ordinal); at++) yield return sorted[at];
    }

    // Stems are sorted and share letters with the one before. Each letter is Huffman-coded given the letter before it,
    // and a stem's flags say which endings it also takes, such as "walk" with "s" and "ed".
    private static HashSet<string> Read(byte[] packed)
    {
        if (packed.Length < 10 || !packed.AsSpan(0, 4).SequenceEqual("MKW1"u8)) throw new InvalidDataException("The keyboard word list is not usable.");
        int stems = BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(4)), blocks = BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(6));
        int blockSize = packed[8], at = 10;
        var endings = new string[packed[9]];
        for (int i = 0; i < endings.Length; i++)
        {
            int stop = Array.IndexOf(packed, (byte)0, at);
            endings[i] = Encoding.ASCII.GetString(packed, at, stop - at);
            at = stop + 1;
        }
        var flagValues = new int[packed[at++]];
        for (int i = 0; i < flagValues.Length; i++, at += 2) flagValues[i] = BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(at));
        int lengths = at, nibble = 0;
        var sharedCodes = Codes(MaxShared + 1);
        var letterCodes = Enumerable.Range(0, LetterTables).Select(_ => Codes(Alphabet.Length + 1)).ToArray();
        var flagCodes = Codes(flagValues.Length);
        int index = lengths + (nibble + 1) / 2, stream = index + 3 * blocks, bit = 0;

        var words = new HashSet<string>(StringComparer.Ordinal);
        var stem = new StringBuilder();
        for (int i = 0; i < stems; i++)
        {
            if (i % blockSize == 0)
            {
                int entry = index + i / blockSize * 3;
                bit = packed[entry] | packed[entry + 1] << 8 | packed[entry + 2] << 16;
                stem.Clear();
            }
            else stem.Length = Decode(sharedCodes);
            int before = stem.Length > 0 ? Alphabet.IndexOf(stem[^1]) : Start;
            for (int table = 0; ; table = Alphabet.Length + 1)
            {
                int symbol = Decode(letterCodes[table + before]);
                if (symbol == End) break;
                if (stem.Length == Longest) throw new InvalidDataException("The keyboard word list is damaged.");
                stem.Append(Alphabet[symbol]);
                before = symbol;
            }
            string word = stem.ToString();
            words.Add(word);
            int flags = flagValues[Decode(flagCodes)];
            for (int ending = 0; ending < endings.Length; ending++)
                if ((flags >> ending & 1) != 0) words.Add(word + endings[ending]);
        }
        return words;

        // Canonical codes: shorter codes first, and symbols in order within a length.
        Dictionary<(int Length, int Code), int> Codes(int size)
        {
            var symbols = Enumerable.Range(nibble, size)
                .Select((position, symbol) => (Length: packed[lengths + position / 2] >> (position % 2 == 0 ? 4 : 0) & 15, Symbol: symbol))
                .Where(entry => entry.Length > 0).OrderBy(entry => entry.Length).ThenBy(entry => entry.Symbol).ToArray();
            nibble += size;
            var codes = new Dictionary<(int, int), int>();
            int code = 0, previous = 0;
            foreach (var (length, symbol) in symbols)
            {
                code <<= length - previous;
                codes[(length, code++)] = symbol;
                previous = length;
            }
            return codes;
        }

        int Decode(Dictionary<(int, int), int> codes)
        {
            for (int length = 1, code = 0; length <= 15; length++, bit++)
            {
                code = code << 1 | packed[stream + bit / 8] >> 7 - bit % 8 & 1;
                if (codes.TryGetValue((length, code), out int symbol)) { bit++; return symbol; }
            }
            throw new InvalidDataException("The keyboard word list is damaged.");
        }
    }
}
