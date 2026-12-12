using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Midna;

// Midna reserves its bar and dock in the Windows work area, which GlazeWM already honors.
// Older builds widened GlazeWM's outer gaps instead; Restore undoes those edits.
internal sealed class GlazeGaps(GlazeLayout glaze)
{
    private const string Mark = " # Midna gap ";
    private const string LegacyMark = " # WinOS gap ";
    private static readonly Regex Gaps = new(@"(?ms)^gaps:[^\r\n]*\r?\n(?<body>.*?)(?=^[^\s#]|\z)");
    private static readonly Regex Outer = new(@"(?ms)^  outer_gap:[ \t]*(?:#[^\r\n]*)?\r?\n(?<edges>.*?)(?=^ {0,2}[^\s#]|\z)");
    private static readonly Regex Edge = new(@"(?m)^    (?<edge>top|bottom):[^\r\n]*");
    private static readonly Regex Original = new(@"^    (?<edge>top|bottom):[ \t]*['"" ]*(?<amount>\d+)[ \t]*px['"" ]*(?:#.*)?$");
    internal void Restore()
    {
        var path = FindConfig();
        if (path is null) return;
        try { if (Edit(path, null, 0, 96, out bool changed) && changed) glaze.Reload(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static string? FindConfig()
    {
        var path = Environment.GetEnvironmentVariable("GLAZEWM_CONFIG_PATH");
        if (string.IsNullOrWhiteSpace(path)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".glzr", "glazewm", "config.yaml");
        return File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    private static bool Edit(string path, int? top, int bottom, int dpi, out bool changed)
    {
        changed = false;
        var stamp = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bool bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf });
        var text = Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        string? replacement = Rewrite(text, top, bottom, dpi);
        if (replacement is null) return false;
        if (text == replacement) return true;

        string pending = path + ".midna-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pending, replacement, new UTF8Encoding(bom));
            if (File.GetLastWriteTimeUtc(path) != stamp) return false;
            File.Replace(pending, path, null);
            changed = true;
            return true;
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    internal static string? Rewrite(string text, int? top, int bottom, int dpi)
    {
        var body = Gaps.Match(text).Groups["body"];
        if (!body.Success) return null;
        var edges = Outer.Match(body.Value).Groups["edges"];
        if (!edges.Success) return null;
        int scale = Regex.IsMatch(body.Value, @"(?m)^  scale_with_dpi:[ \t]*false\b") ? dpi : 96;
        bool valid = true;
        int count = 0;
        var result = Edge.Replace(edges.Value, entry =>
        {
            count++;
            string original = entry.Value;
            string marker = original.Contains(Mark, StringComparison.Ordinal) ? Mark : LegacyMark;
            int marked = original.IndexOf(marker, StringComparison.Ordinal);
            if (marked >= 0)
            {
                var tokens = original[(marked + marker.Length)..].Split(' ', 2);
                if (tokens.Length == 2)
                {
                    // A user edit to the managed value supersedes the saved value.
                    if (original[..marked] == Format(entry.Groups["edge"].Value, tokens[0]))
                    {
                        try { original = Encoding.UTF8.GetString(Convert.FromBase64String(tokens[1])); }
                        catch (FormatException) { valid = false; return entry.Value; }
                    }
                    else original = original[..marked];
                }
            }
            if (top is null) return original;
            var row = Original.Match(original);
            if (!row.Success || !int.TryParse(row.Groups["amount"].Value, out int baseline) || baseline > 100_000) { valid = false; return entry.Value; }
            string edge = row.Groups["edge"].Value;
            int offset = edge == "top" ? top.Value : bottom;
            if (offset == 0) return original;
            string amount = (baseline + (int)Math.Round(offset * scale / 96d)).ToString(CultureInfo.InvariantCulture);
            return Format(edge, amount) + Mark + amount + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(original));
        });
        if (!valid || count != 2) return null;
        int start = body.Index + edges.Index;
        return string.Concat(text.AsSpan(0, start), result, text.AsSpan(start + edges.Length));
    }

    private static string Format(string edge, string amount) => $"    {edge}: '{amount}px'";
}
