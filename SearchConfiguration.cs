using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Midna;

internal sealed record SearchBinding(string Query, string? Hotkey);
internal sealed record SearchQuicklink(string Title, string Template, string? App);
internal sealed record SearchConfiguration(
    Dictionary<string, SearchBinding>? Aliases, Dictionary<string, string>? Snippets,
    Dictionary<string, SearchQuicklink>? Quicklinks, string[]? ClipboardIgnore)
{
    internal static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midna", "Search");
    internal static readonly string FilePath = Path.Combine(DirectoryPath, "search.json");
    internal static readonly string ScriptPath = Path.Combine(DirectoryPath, "Scripts");
    internal static SearchConfiguration Read()
    {
        try
        {
            using var file = File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length <= 512_000)
                return JsonSerializer.Deserialize<SearchConfiguration>(file, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                }) ?? new(null, null, null, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new(null, null, null, null);
    }

    internal static string Expand(string value, Func<string> clipboard) => Regex.Replace(value,
        @"\{(date|time|clipboard)\}", match => match.Groups[1].Value switch
        {
            "date" => DateTime.Now.ToString("d"),
            "time" => DateTime.Now.ToString("t"),
            _ => clipboard()
        });

    internal static void CreateExample()
    {
        if (File.Exists(FilePath)) return;
        using var file = File.Open(FilePath, FileMode.CreateNew);
        using var writer = new StreamWriter(file);
        writer.Write("""
            {
              // Set "hotkey" to a chord such as "Ctrl+Alt+V".
              "aliases": { "vs": { "query": "Visual Studio Code", "hotkey": null } },
              // Type ;date followed by Space or Tab to expand in the focused app.
              "snippets": { "date": "{date}" },
              "quicklinks": { "gh": { "title": "GitHub search", "template": "https://github.com/search?q={query}" } },
              "clipboardIgnore": []
            }
            """);
    }
}
