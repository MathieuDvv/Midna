using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Midna;

/// <summary>
/// A zip of everything that makes Midna yours: settings.json (dock, widgets, menu bar and feature settings), widgets.json,
/// Rupee's routines, history and notes, and Search's configuration, scripts and saved positions. Encrypted clipboard
/// pins stay out because only the Windows account that saved them can read them. Shared by the shell and Settings.
/// </summary>
internal static class MidnaBackup
{
    private const string MidnaRoot = "Midna/", SearchRoot = "Search/";
    private const long EntryLimit = 25L << 20, TotalLimit = 200L << 20;
    private static readonly string[] MidnaFiles = ["settings.json", "widgets.json", "errands.json"];
    private static readonly string[] SearchFiles = ["search.json", "usage.json"];
    private static readonly string[] SearchFolders = ["Placement", "Scripts"];
    private const string NotesFolder = "Errand Notes";

    internal static string SearchFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midna", "Search");
    internal static string SafetyFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midna", "Backups");

    /// <summary>Writes a backup of the Midna folder (next to Midna.exe) to <paramref name="destination"/>.</summary>
    internal static int Create(string midnaFolder, string destination)
    {
        var temporary = destination + ".partial";
        int count = 0;
        try
        {
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                foreach (var (source, name) in Sources(midnaFolder))
                {
                    try
                    {
                        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        if (input.Length > EntryLimit) continue;
                        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                        entry.LastWriteTime = File.GetLastWriteTime(source);
                        using var output = entry.Open();
                        input.CopyTo(output);
                        count++;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            File.Move(temporary, destination, overwrite: true);
            return count;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>Checks that <paramref name="archive"/> is a Midna backup, returning what it holds.</summary>
    internal static IReadOnlyList<string> Inspect(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        var names = zip.Entries.Where(entry => entry.Length > 0 || entry.Name.Length > 0)
            .Select(entry => Target(entry.FullName, "", "") is not null ? entry.FullName : null).OfType<string>().ToList();
        if (!names.Contains(MidnaRoot + "settings.json", StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("This file isn’t a Midna backup.");
        return names;
    }

    /// <summary>
    /// Replaces Midna's files with the backup's. Run it while Midna is closed. Entries outside the known files are
    /// ignored, so a backup can't write anywhere else.
    /// </summary>
    internal static int Restore(string archive, string midnaFolder)
    {
        Inspect(archive);
        using var zip = ZipFile.OpenRead(archive);
        long total = 0;
        int count = 0;
        // Replace Search's folders wholesale so scripts removed since the backup don't linger.
        foreach (var folder in SearchFolders)
        {
            var path = Path.Combine(SearchFolder, folder);
            if (zip.Entries.Any(entry => entry.FullName.StartsWith(SearchRoot + folder + "/", StringComparison.OrdinalIgnoreCase)) && Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0 || Target(entry.FullName, midnaFolder, SearchFolder) is not { } path) continue;
            if (entry.Length > EntryLimit || (total += entry.Length) > TotalLimit) throw new InvalidDataException("The backup is too large.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var pending = path + ".restore";
            entry.ExtractToFile(pending, overwrite: true);
            File.Move(pending, path, overwrite: true);
            count++;
        }
        return count;
    }

    /// <summary>Keeps one backup a day in <paramref name="folder"/> and the newest <paramref name="keep"/> of them.</summary>
    internal static bool CreateDaily(string midnaFolder, string folder, int keep = 7)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) return false;
        string today = Path.Combine(folder, $"Midna backup {DateTime.Now:yyyy-MM-dd}.zip");
        if (File.Exists(today)) return false;
        Create(midnaFolder, today);
        foreach (var old in Directory.EnumerateFiles(folder, "Midna backup ????-??-??.zip").OrderByDescending(Path.GetFileName).Skip(keep))
        {
            try { File.Delete(old); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return true;
    }

    private static IEnumerable<(string Source, string Name)> Sources(string midnaFolder)
    {
        foreach (var file in MidnaFiles)
            if (File.Exists(Path.Combine(midnaFolder, file))) yield return (Path.Combine(midnaFolder, file), MidnaRoot + file);
        var notes = Path.Combine(midnaFolder, NotesFolder);
        if (Directory.Exists(notes))
            foreach (var note in Directory.EnumerateFiles(notes, "*.txt").Take(2000))
                yield return (note, MidnaRoot + NotesFolder + "/" + Path.GetFileName(note));
        foreach (var file in SearchFiles)
            if (File.Exists(Path.Combine(SearchFolder, file))) yield return (Path.Combine(SearchFolder, file), SearchRoot + file);
        foreach (var folder in SearchFolders)
        {
            var root = Path.Combine(SearchFolder, folder);
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                { RecurseSubdirectories = true, MaxRecursionDepth = 4, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }).Take(2000))
                yield return (file, SearchRoot + folder + "/" + Path.GetRelativePath(root, file).Replace('\\', '/'));
        }
    }

    /// <summary>Where an entry restores to, or null for anything that isn't one of Midna's files.</summary>
    private static string? Target(string name, string midnaFolder, string searchFolder)
    {
        name = name.Replace('\\', '/');
        if (name.Contains("..", StringComparison.Ordinal) || name.Contains(':') || name.StartsWith('/')) return null;
        string? root = null, relative = null;
        if (name.StartsWith(MidnaRoot, StringComparison.OrdinalIgnoreCase))
        {
            relative = name[MidnaRoot.Length..];
            bool notes = relative.StartsWith(NotesFolder + "/", StringComparison.OrdinalIgnoreCase) &&
                relative.Count(c => c == '/') == 1 && relative.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
            if (!notes && !MidnaFiles.Contains(relative, StringComparer.OrdinalIgnoreCase)) return null;
            root = midnaFolder;
        }
        else if (name.StartsWith(SearchRoot, StringComparison.OrdinalIgnoreCase))
        {
            relative = name[SearchRoot.Length..];
            if (!SearchFiles.Contains(relative, StringComparer.OrdinalIgnoreCase) &&
                !SearchFolders.Any(folder => relative.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))) return null;
            root = searchFolder;
        }
        if (root is null || relative is null) return null;
        if (root.Length == 0) return relative; // Inspect only checks the name.
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var boundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return full.StartsWith(boundary, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
