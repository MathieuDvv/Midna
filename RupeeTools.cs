using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Midna;

internal sealed partial class RupeeAgent
{
    internal Action<int>? StartFocusTimer { get; set; }
    internal Action? ShowMidnaSettings { get; set; }
    private InstalledApp[] installedApps = [];
    private DateTimeOffset catalogRefreshed;
    private static readonly Dictionary<string, string> SettingsPages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["home"] = "", ["display"] = "display", ["sound"] = "sound", ["wifi"] = "network-wifi",
        ["bluetooth"] = "bluetooth", ["storage"] = "storagesense", ["battery"] = "batterysaver",
        ["personalization"] = "personalization", ["notifications"] = "notifications", ["default apps"] = "defaultapps",
        ["installed apps"] = "appsfeatures", ["update"] = "windowsupdate"
    };
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".csv", ".tsv", ".log", ".json", ".xml" };
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".xlsx", ".pptx", ".pdf", ".rtf", ".odt", ".ods", ".odp", ".png", ".jpg", ".jpeg", ".gif",
          ".webp", ".bmp", ".mp4", ".mkv", ".mov", ".mp3", ".m4a", ".wav", ".flac" };
    private static readonly EnumerationOptions SearchFiles = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 4,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };

    private async Task<string> Execute(string name, string first, string second, ErrandAttachment? attachment,
        ErrandContext? context, CancellationToken token)
    {
        switch (name)
        {
            case "current_window" when context is not null:
                return JsonSerializer.Serialize(new { app = Limit(context.App, 48), title = Limit(context.Title, 160), stillOpen = context.Alive });
            case "read_selection" or "read_window_text" when context is not null:
                if (!context.Alive) return $"Error: The {context.App} window has closed.";
                bool selection = name == "read_selection";
                using (var reading = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    var read = Task.Run(() => selection ? ScreenText.Selection(context, reading.Token) : ScreenText.Visible(context, reading.Token), reading.Token);
                    string? text;
                    try { text = await read.WaitAsync(TimeSpan.FromSeconds(6), token); }
                    catch (TimeoutException) { reading.Cancel(); return $"Error: {context.App} didn’t share its text in time."; }
                    if (string.IsNullOrWhiteSpace(text))
                        return selection ? $"Error: No selected text was found in {context.App}. Ask the user to select text first."
                            : $"Error: {context.App} doesn’t expose readable text.";
                    return JsonSerializer.Serialize(new { app = Limit(context.App, 48), text = Limit(text, ScreenText.Limit),
                        truncated = text.Length > ScreenText.Limit });
                }
            case "local_time":
                return DateTimeOffset.Now.ToString("dddd, yyyy-MM-dd HH:mm zzz", CultureInfo.CurrentCulture);
            case "list_windows":
                return JsonSerializer.Serialize(windows().Take(10).Select(window =>
                    new { app = Limit(window.Name, 48), title = Limit(window.Title, 100) }));
            case "focus_window":
                var window = MatchWindow(first);
                if (window is null) return $"Error: No unique open window matches {first}.";
                Native.Activate(window.Handle);
                await Task.Delay(90, token);
                return Native.GetForegroundWindow() == window.Handle ? $"Switched to {window.Name}."
                    : $"Error: Windows did not bring {window.Name} to the foreground.";
            case "find_apps":
                var apps = await GetApps(token);
                string requested = CanonicalAppName(first);
                bool office = requested is "Word" or "Excel" or "PowerPoint" or "Outlook";
                return JsonSerializer.Serialize(apps.Where(app => office ? Same(app.Name, requested) || Same(app.Name, "Microsoft " + requested)
                    : Matches(app.Name, requested)).Select(app => app.Name).Take(12));
            case "open_app":
                return await OpenApp(first, token);
            case "open_settings":
                return SettingsPages.TryGetValue(first, out var page) ? Launch("ms-settings:" + page, $"{first} Settings")
                    : "Error: That Settings page is unavailable.";
            case "list_files":
                return await Task.Run(() => ListFiles(first, second, token), token);
            case "read_file" or "file_info" or "open_file" or "open_folder":
                var item = await Task.Run(() => ResolveItem(first, second, name == "open_folder"), token);
                token.ThrowIfCancellationRequested();
                if (item is null) return "Error: That local path was not found. Use the exact relative path from list_files.";
                if (name == "file_info")
                {
                    var info = new FileInfo(item);
                    return JsonSerializer.Serialize(new { info.Name, bytes = info.Length, modified = info.LastWriteTime });
                }
                if (name == "read_file")
                    return await Task.Run(() => ReadFile(item), token);
                string extension = Path.GetExtension(item);
                if (name == "open_file" && !TextExtensions.Contains(extension) && !DocumentExtensions.Contains(extension))
                    return "Error: This file type cannot be opened by Rupee.";
                if (isLocked()) throw new OperationCanceledException();
                return Launch(item, Path.GetFileName(Path.TrimEndingDirectorySeparator(item)));
            case "read_attachment":
                return attachment is null ? "Error: No text was attached to this errand."
                    : JsonSerializer.Serialize(new { attachment.Name, attachment.Text });
            case "save_note":
                return SaveNote(first, second);
            case "copy_text":
                if (first.Length is 0 or > 8000) return "Error: Clipboard text must contain 1 to 8,000 characters.";
                Clipboard.SetText(first);
                return "Copied the text to the clipboard.";
            case "list_audio_outputs":
                return JsonSerializer.Serialize((await Task.Run(MicrophoneActivity.PlaybackDevices, token)).Take(12)
                    .Select(device => new { device.Name, current = device.Detail == "Current audio output" }));
            case "switch_audio_output":
                return await Task.Run(() => SwitchAudioOutput(first, token), token);
            case "start_focus_timer":
                if (StartFocusTimer is null || !int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) || minutes is < 1 or > 180)
                    return "Error: Choose a focus duration between 1 and 180 minutes.";
                StartFocusTimer(minutes);
                return $"Started the {minutes}-minute focus timer.";
            case "system_status":
                var power = System.Windows.Forms.SystemInformation.PowerStatus;
                var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
                var performance = new PerformanceSampler().Read(null);
                return JsonSerializer.Serialize(new
                {
                    pluggedIn = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online,
                    batteryPercent = power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
                        ? (int?)null : (int)Math.Round(power.BatteryLifePercent * 100),
                    totalRamGiB = Math.Round(performance.MemoryTotal / (double)(1L << 30), 1),
                    usedRamGiB = Math.Round(performance.MemoryUsed / (double)(1L << 30), 1),
                    systemDriveFreeGiB = Math.Round(drive.AvailableFreeSpace / (double)(1L << 30), 1)
                });
            default:
                return "Error: This tool is unavailable.";
        }
    }

    private DesktopWindow? MatchWindow(string query)
    {
        if (query.Length == 0) return null;
        var candidates = windows().Where(window => Native.IsWindow(window.Handle)).ToArray();
        var title = candidates.Where(window => Same(window.Title, query)).ToArray();
        if (title.Length == 1) return title[0];
        var app = candidates.Where(window => Same(window.Name, query)).ToArray();
        if (app.Length == 1) return app[0];
        var matching = candidates.Where(window => NamesRequestedTarget(window.Title, query) ||
            NamesRequestedTarget(window.Name, query)).Take(2).ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }

    private async Task<InstalledApp[]> GetApps(CancellationToken token)
    {
        if (DateTimeOffset.UtcNow - catalogRefreshed > TimeSpan.FromMinutes(1))
        {
            installedApps = await Task.Run(() => InstalledApps.Read().Concat(LocalAppFallbacks())
                .DistinctBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), token);
            catalogRefreshed = DateTimeOffset.UtcNow;
        }
        return installedApps;
    }

    private async Task<string> OpenApp(string name, CancellationToken token)
    {
        string canonical = CanonicalAppName(name);
        if (canonical == "Midna Settings") return OpenMidnaSettings();
        var apps = await GetApps(token);
        token.ThrowIfCancellationRequested();
        if (isLocked()) throw new OperationCanceledException();
        var exact = apps.FirstOrDefault(app => Same(app.Name, name) || Same(CanonicalAppName(app.Name), canonical));
        if (exact is not null) return Launch(exact.Target, exact.Name);
        string? target = canonical.ToLowerInvariant() switch
        {
            "settings" => "ms-settings:",
            "display settings" => "ms-settings:display",
            "sound settings" => "ms-settings:sound",
            _ => null
        };
        return target is null ? $"Error: {name} was not found among the installed apps." : Launch(target, canonical);
    }

    private static string CanonicalAppName(string name) => name.ToLowerInvariant() switch
    {
        "explorer" or "file manager" => "File Explorer",
        "word" or "microsoft word" or "ms word" => "Word",
        "excel" or "microsoft excel" or "ms excel" => "Excel",
        "powerpoint" or "microsoft powerpoint" or "ms powerpoint" => "PowerPoint",
        "outlook" or "microsoft outlook" or "ms outlook" => "Outlook",
        "midna" or "midna settings" => "Midna Settings",
        _ => name
    };

    private static bool NamesRequestedTarget(string prompt, string target)
    {
        static string Words(string value) => " " + Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim() + " ";
        string input = Words(prompt);
        string requested = Words(target);
        if (requested.Length <= 2) return false;
        if (input.Contains(requested, StringComparison.Ordinal)) return true;
        var canonical = CanonicalAppName(target);
        if (canonical == "File Explorer") return input.Contains(" explorer ", StringComparison.Ordinal) ||
            input.Contains(" file manager ", StringComparison.Ordinal);
        if (canonical == "Midna Settings") return input.Contains(" midna ", StringComparison.Ordinal);
        return canonical is "Word" or "Excel" or "PowerPoint" or "Outlook" &&
            input.Contains(Words(canonical), StringComparison.Ordinal);
    }

    private string OpenMidnaSettings()
    {
        if (ShowMidnaSettings is null) return "Error: Midna Settings is unavailable in this session.";
        ShowMidnaSettings();
        return "Opened Midna Settings.";
    }

    private static IEnumerable<InstalledApp> LocalAppFallbacks()
    {
        yield return new("File Explorer", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "Windows");
        yield return new("Notepad", Path.Combine(Environment.SystemDirectory, "notepad.exe"), "Windows");
        yield return new("Calculator", "calculator:", "Windows");
        foreach (var (name, executable) in new[] { ("Word", "WINWORD.EXE"), ("Excel", "EXCEL.EXE"),
            ("PowerPoint", "POWERPNT.EXE"), ("Outlook", "OUTLOOK.EXE") })
            if (RegisteredOfficeApp(executable) is { } path) yield return new(name, path, "App Paths");
    }

    private static string? RegisteredOfficeApp(string executable)
    {
        string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + executable;
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var pathKey = root.OpenSubKey(key);
            if (pathKey?.GetValue(null) is not string value) continue;
            var path = value.Trim('"');
            if (Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && File.Exists(path)) return path;
        }
        return null;
    }

    private string? RootFolder(string folder)
    {
        string path = folder.ToLowerInvariant() switch
        {
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" => DownloadsStack.KnownFolder() ?? "",
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "notes" => notesFolder,
            _ => ""
        };
        return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(path)
            ? Path.TrimEndingDirectorySeparator(path) : null;
    }

    private string ListFiles(string folder, string query, CancellationToken token)
    {
        if (RootFolder(folder) is not { } root) return "Error: That local folder is unavailable.";
        var candidates = new List<FileSystemInfo>();
        foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos("*", SearchFiles).Take(6000))
        {
            token.ThrowIfCancellationRequested();
            if (Matches(item.Name, query)) candidates.Add(item);
        }
        return JsonSerializer.Serialize(candidates.OrderByDescending(item => Same(item.Name, query))
            .ThenByDescending(item => item.LastWriteTimeUtc).Take(10)
            .Select(item => new { path = Path.GetRelativePath(root, item.FullName), folder = item is DirectoryInfo }));
    }

    private string? ResolveItem(string folder, string relative, bool directory)
    {
        if (RootFolder(folder) is not { } root) return null;
        relative = relative.Trim().Replace('/', '\\');
        if (relative.Length == 0) return directory ? root : null;
        if (relative.Length > 512 || Path.IsPathRooted(relative) || relative.Contains(':')) return null;
        string current = root;
        foreach (string component in relative.Split('\\'))
        {
            if (component.Length == 0 || component.TrimEnd(' ', '.').Length == 0 || component != component.TrimEnd(' ', '.')) return null;
            current = Path.Combine(current, component);
            if ((!Directory.Exists(current) && !File.Exists(current)) || File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        return (directory ? Directory.Exists(current) : File.Exists(current)) ? current : null;
    }

    private static string ReadFile(string file)
    {
        const int limit = 2800;
        string extension = Path.GetExtension(file);
        string text;
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(file);
            if (zip.GetEntry("word/document.xml") is not { Length: > 0 and <= 2_000_000 } entry)
                return "Error: This Word document is unavailable or too large to read.";
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2_000_000 });
            XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var paragraphs = XDocument.Load(reader).Descendants(word + "p")
                .Select(p => string.Concat(p.Descendants(word + "t").Select(span => span.Value)));
            text = string.Join("\n", paragraphs);
        }
        else if (TextExtensions.Contains(extension))
        {
            using var reader = new StreamReader(file);
            char[] buffer = new char[limit + 1];
            text = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
        }
        else return "Error: Rupee can read text files and Word .docx documents.";
        return JsonSerializer.Serialize(new { name = Path.GetFileName(file), text = Limit(text, limit), truncated = text.Length > limit });
    }

    private string SwitchAudioOutput(string query, CancellationToken token)
    {
        var devices = MicrophoneActivity.PlaybackDevices();
        var exact = devices.Where(device => Same(device.Name, query)).ToArray();
        var choices = exact.Length == 0 ? devices.Where(device => query.Length > 0 && Matches(device.Name, query)).Take(2).ToArray() : exact;
        if (choices.Length != 1) return "Error: No unique audio output matches. Use list_audio_outputs to see the current names.";
        token.ThrowIfCancellationRequested();
        if (isLocked()) throw new OperationCanceledException();
        var choice = choices[0];
        return MicrophoneActivity.SetPlaybackDevice(choice.Target) ? $"Switched sound output to {choice.Name}."
            : $"Error: Windows could not switch to {choice.Name}.";
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.CurrentCultureIgnoreCase);
    private static bool Matches(string name, string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(word => name.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    private static string Launch(string target, string display) => DesktopApps.Launch(target) ? $"Opened {display}."
        : $"Error: Windows could not open {display}.";
}
