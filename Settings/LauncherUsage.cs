using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Midna.Settings;

internal sealed class LauncherUsage
{
    private sealed record Usage(int Count, DateTime Last);
    private readonly string path = Path.Combine(SearchConfiguration.DirectoryPath, "usage.json");
    private readonly Dictionary<string, Usage> entries = new(StringComparer.OrdinalIgnoreCase);

    internal LauncherUsage()
    {
        try
        {
            if (File.Exists(path))
                foreach (var entry in JsonSerializer.Deserialize<Dictionary<string, Usage>>(File.ReadAllText(path)) ?? [])
                    entries[entry.Key] = entry.Value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal double Score(string target)
    {
        if (!entries.TryGetValue(target, out var usage)) return 0;
        return Math.Min(Math.Log2(usage.Count + 1), 6) * Math.Pow(.5, Math.Max(0, (DateTime.UtcNow - usage.Last).TotalDays) / 14);
    }

    internal void Record(LauncherResult result)
    {
        if (result.Kind is not (LauncherKind.App or LauncherKind.Command or LauncherKind.File or LauncherKind.Folder or
            LauncherKind.Menu or LauncherKind.Layout or LauncherKind.Shell or LauncherKind.Script or LauncherKind.System or LauncherKind.Stream)) return;
        string key = result.Kind == LauncherKind.Menu ? "menu:" + result.Detail + "/" + result.Name : result.Target;
        entries[key] = new(Math.Min((entries.GetValueOrDefault(key)?.Count ?? 0) + 1, 10_000), DateTime.UtcNow);
        if (entries.Count > 512) entries.Remove(entries.MinBy(entry => entry.Value.Last).Key);
        try
        {
            Directory.CreateDirectory(SearchConfiguration.DirectoryPath);
            string temporary = path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries));
            File.Move(temporary, path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal double Score(LauncherResult result) => Score(result.Kind == LauncherKind.Menu ?
        "menu:" + result.Detail + "/" + result.Name : result.Target);
}
