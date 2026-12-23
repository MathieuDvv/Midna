using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Radios;

namespace Midna.Settings;

public sealed partial class LauncherWindow
{
    private readonly LauncherUsage usage = new();
    private SearchConfiguration configuration = new(null, null, null, null);
    private LauncherResult[] scripts = [], searchContext = [], appMenus = [], clipboard = [], audioOutputs = [];
    private readonly Dictionary<int, string> hotkeys = [];
    private FileSystemWatcher? searchFiles;
    private nint previousWindow;
    private int shellProcess;
    private long searchSession;
    private bool menuRequested, menuLoaded, clipboardRequested, clipboardLoaded, audioRequested, audioLoaded, layoutAvailable, featuresLoaded;
    private bool previewArmed, previewHeld;
    private bool previewTypeSpace;
    private LauncherResult? previewItem;
    private CancellationTokenSource? previewDelay;
    private string foregroundName = "";
    private SubclassProc? subclass;
    internal Action<FilePreviewMessage>? SendToShell { get; init; }
    private bool rupeeEnabled;
    internal void SetRupeeEnabled(bool enabled)
    {
        if (rupeeEnabled == enabled) return;
        rupeeEnabled = enabled;
        if (!enabled) recent.RemoveAll(item => item.Kind == LauncherKind.Errand);
        if (visible) Refresh();
    }
    internal Action<nint, string, DesktopAlignment.Rect>? ShowWindowPreview { get; init; }

    private static readonly LauncherResult[] BuiltInActions =
    [
        new("Rupee", "Type rupee followed by your errand", "", LauncherKind.Errand),
        new("Lock screen", "Midna", "lock", LauncherKind.Shell),
        new("Midna Settings", "Midna", "settings", LauncherKind.Shell),
        new("Hide dock", "Hide until Show dock is run", "hide-dock", LauncherKind.Shell),
        new("Show dock", "Restore the dock", "show-dock", LauncherKind.Shell),
        new("Start focus timer", "25 minutes · or type a duration", "focus-timer", LauncherKind.Shell) { Number = 25 },
        new("Toggle Wi-Fi", "Windows radio", "wifi", LauncherKind.System),
        new("Toggle Bluetooth", "Windows radio", "bluetooth", LauncherKind.System),
        new("Toggle dark mode", "Windows appearance", "dark", LauncherKind.System),
        new("Toggle Do Not Disturb", "Windows notifications", "do-not-disturb", LauncherKind.Shell),
        new("Switch audio output", "Browse playback devices", "scope:audio-output", LauncherKind.System),
        new("Switch power plan", "Browse available plans", "scope:power-plan", LauncherKind.System),
        new("Search menu items", "Commands in the focused app", "scope:Menus", LauncherKind.System),
        new("Switch windows", "Jump to an open window", "scope:Windows", LauncherKind.System),
        new("Clipboard history", "Browse copied items and pins", "scope:Clipboard", LauncherKind.System),
        new("Snippets", "Browse saved text", "scope:Snippets", LauncherKind.System),
        new("Emoji and symbols", "Browse emoji and symbols", "scope:Emoji", LauncherKind.System),
        new("Kill process", "Browse running processes", "scope:Processes", LauncherKind.System),
        new("Search WinGet", "Find a package to install or update", "scope:winget", LauncherKind.System),
        new("Edit Search configuration", "Aliases, hotkeys, snippets and quicklinks", "search-config", LauncherKind.System),
        new("Open Search scripts folder", "PowerShell and Python commands", "search-scripts", LauncherKind.System)
    ];
    private static readonly LauncherResult[] SnapActions = new[]
    {
        ("Left Half", "LeftHalf"), ("Right Half", "RightHalf"), ("Top Half", "TopHalf"), ("Bottom Half", "BottomHalf"),
        ("Fill", "Fill"), ("Center", "Center"), ("Left Third", "LeftThird"), ("Center Third", "CenterThird"),
        ("Right Third", "RightThird"), ("Left Two Thirds", "LeftTwoThirds"), ("Right Two Thirds", "RightTwoThirds"),
        ("Top Left", "TopLeft"), ("Top Right", "TopRight"), ("Bottom Left", "BottomLeft"), ("Bottom Right", "BottomRight"),
        ("Next Display", "NextDisplay"), ("Previous Display", "PreviousDisplay"), ("Restore", "Restore")
    }.Select(item => new LauncherResult("Snap window · " + item.Item1, "Window layout", "snap:" + item.Item2, LauncherKind.Shell)).ToArray();
    private static readonly LauncherResult[] LayoutActions = new[] { "left", "right", "up", "down" }
        .SelectMany(direction => new[]
        {
            new LauncherResult("Focus window " + direction, "Window layout", "focus --direction " + direction, LauncherKind.Layout),
            new LauncherResult("Move window " + direction, "Window layout", "move --direction " + direction, LauncherKind.Layout)
        })
        .Concat([new("Toggle tiling", "Window layout", "toggle-tiling", LauncherKind.Layout),
            new("Toggle tiling direction", "Window layout", "toggle-tiling-direction", LauncherKind.Layout),
            new("Arrange windows", "Window layout", "arrange", LauncherKind.Layout)])
        .Concat(Enumerable.Range(1, 9).SelectMany(index => new LauncherResult[]
        {
            new($"Move to space {index}", "Window layout", $"move --space {index}", LauncherKind.Layout),
            new($"Go to space {index}", "Window layout", $"focus --space {index}", LauncherKind.Layout)
        })).ToArray();
    private static readonly LauncherResult[] Emoji = """
        😀 grinning smile|😊 smiling happy|😂 laugh tears joy|🤣 rolling laugh|🙂 slight smile|🙃 upside down|😉 wink|😍 heart eyes|🥰 love hearts|😘 kiss|😎 sunglasses cool|🤔 thinking|🤩 star struck|😭 loudly crying|😢 sad tear|😅 sweat smile|😬 grimace|😴 sleep|🙄 eye roll|😮 surprised|🤯 mind blown|😡 angry|🫠 melting|🫡 salute|🥹 holding back tears|🤷 shrug|👍 thumbs up yes|👎 thumbs down no|🙏 prayer thanks|👏 clap|🙌 celebration hands|🤝 handshake|👋 wave hello|💪 flex strong|✌️ peace victory|🤞 crossed fingers|❤️ red heart|💙 blue heart|💚 green heart|💛 yellow heart|💜 purple heart|🖤 black heart|💔 broken heart|✨ sparkle|⭐ star|🌟 glowing star|🔥 fire|💯 hundred|🎉 party popper|🎊 confetti|🎂 birthday cake|🎁 gift|🎈 balloon|🏆 trophy|🥇 first place|✅ check done|❌ cross no|⚠️ warning|❗ exclamation|❓ question|💡 idea|📌 pushpin|📎 paperclip|🔗 link|🔒 lock|🔑 key|🔍 search|📅 calendar|⏰ alarm clock|⏱️ stopwatch|📍 location pin|💻 laptop|⌨️ keyboard|📱 phone|📷 camera|🎵 music|🎧 headphones|📧 email|💬 speech|📝 note memo|📁 folder|📄 page file|🚀 rocket|🐛 bug|🛠️ tools|⚙️ gear|🐱 cat|🐶 dog|☕ coffee|🍕 pizza|🌈 rainbow|☀️ sun|🌙 moon|❄️ snow|🌍 globe earth|✓ check mark|✗ cross mark|→ right arrow|← left arrow|↑ up arrow|↓ down arrow|↔ both arrows|• bullet|· middle dot|… ellipsis|— em dash|– en dash|© copyright|® registered|™ trademark|€ euro|£ pound|¥ yen|° degree|∞ infinity|± plus minus|× multiply|÷ divide|≠ not equal|≤ less or equal|≥ greater or equal
        """.Split('|').Select(entry =>
    {
        var split = entry.IndexOf(' ');
        return new LauncherResult(entry[..split] + "  " + entry[(split + 1)..], "", entry[..split], LauncherKind.Emoji);
    }).ToArray();

    private void WarmSearchFeatures()
    {
        if (featuresLoaded) return;
        LoadSearchFeatures();
        if (SendToShell is null) return;
        subclass = SearchWindowMessage;
        SetWindowSubclass(hwnd, subclass, 1, 0);
        try
        {
            Directory.CreateDirectory(SearchConfiguration.ScriptPath);
            searchFiles = new(SearchConfiguration.DirectoryPath) { IncludeSubdirectories = true, NotifyFilter =
                NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName };
            searchFiles.Changed += SearchFileChanged;
            searchFiles.Created += SearchFileChanged;
            searchFiles.Deleted += SearchFileChanged;
            searchFiles.Renamed += SearchFileChanged;
            searchFiles.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        RegisterSearchHotkeys();
    }

    private void SearchFileChanged(object? sender, FileSystemEventArgs args)
    {
        if (!args.FullPath.Equals(SearchConfiguration.FilePath, StringComparison.OrdinalIgnoreCase) &&
            !args.FullPath.StartsWith(SearchConfiguration.ScriptPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        DispatcherQueue.TryEnqueue(async () =>
        {
            int version = ++reloadVersion;
            await Task.Delay(180);
            if (version != reloadVersion || searchFiles is null) return;
            LoadSearchFeatures();
            if (visible) Refresh();
        });
    }

    private int reloadVersion;

    private void LoadSearchFeatures()
    {
        configuration = SearchConfiguration.Read();
        scripts = LauncherProviders.Scripts();
        featuresLoaded = true;
        RegisterSearchHotkeys();
    }

    private void DisposeSearchFeatures()
    {
        StopPreview();
        searchFiles?.Dispose();
        searchFiles = null;
        foreach (int id in hotkeys.Keys) UnregisterHotKey(hwnd, id);
        hotkeys.Clear();
        if (subclass is not null) RemoveWindowSubclass(hwnd, subclass, 1);
    }

    private void RegisterSearchHotkeys()
    {
        if (subclass is null) return;
        foreach (int id in hotkeys.Keys) UnregisterHotKey(hwnd, id);
        hotkeys.Clear();
        int next = 100;
        foreach (var (alias, binding) in configuration.Aliases ?? [])
        {
            if (next >= 200 || string.IsNullOrWhiteSpace(binding?.Query) || string.IsNullOrWhiteSpace(binding.Hotkey)) continue;
            string[] parts = binding.Hotkey.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            uint modifier = 0;
            foreach (string part in parts[..^1])
                modifier |= part.ToLowerInvariant() switch { "alt" => 1u, "ctrl" => 2u, "shift" => 4u, "win" => 8u, _ => 0u };
            string key = parts[^1].ToUpperInvariant();
            uint code = key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]) ? key[0] :
                key.StartsWith('F') && uint.TryParse(key.AsSpan(1), out uint function) && function is >= 1 and <= 24 ? 111 + function : 0;
            if ((modifier & 11) != 0 && code != 0 && RegisterHotKey(hwnd, next, 0x4000 | modifier, code))
                hotkeys.Add(next++, alias);
        }
    }

    private nint SearchWindowMessage(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x0312 && hotkeys.TryGetValue((int)wParam, out var alias))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                var foreground = GetForegroundWindow();
                if (!visible)
                {
                    GetCursorPos(out var pointer);
                    Toggle(pointer, foreground, shellProcess == 0 ? FindShellProcess() : shellProcess);
                }
                Query.Text = alias;
                Query.SelectAll();
                _ = RunHotkey(alias, searchSession);
            });
            return 0;
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private static int FindShellProcess()
    {
        using var host = Process.GetCurrentProcess();
        string? executable = host.MainModule?.FileName;
        string? parent = executable is null ? null : Directory.GetParent(Path.GetDirectoryName(executable)!)?.FullName;
        foreach (var process in Process.GetProcessesByName("Midna"))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(Path.GetDirectoryName(process.MainModule?.FileName), parent, StringComparison.OrdinalIgnoreCase))
                        return process.Id;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
            }
        }
        return 0;
    }

    private async Task RunHotkey(string alias, long session)
    {
        string query = ResolveAlias(alias);
        var commands = CommandResults(query, LauncherSearch.Words(query));
        var match = commands.FirstOrDefault(item => item.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            item.Target.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            appCatalog ??= Task.Run(LauncherSearch.LoadApps);
            var catalog = await appCatalog;
            match = catalog.FirstOrDefault(item => item.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                item.Target.Equals(query, StringComparison.OrdinalIgnoreCase));
        }
        if (visible && session == searchSession && Query.Text == alias && match is not null) Run(match);
    }

    private string ResolveAlias(string query) => configuration.Aliases?.FirstOrDefault(entry =>
        entry.Key.Equals(query, StringComparison.OrdinalIgnoreCase)).Value?.Query?.Trim() is { Length: > 0 } alias ? alias : query;

    private void BeginSearchSession(nint foreground, int ownerProcess)
    {
        WarmSearchFeatures();
        previousWindow = foreground;
        if (ownerProcess > 0) shellProcess = ownerProcess;
        searchSession++;
        searchContext = appMenus = clipboard = audioOutputs = [];
        menuRequested = menuLoaded = clipboardRequested = clipboardLoaded = audioRequested = audioLoaded = layoutAvailable = previewArmed = false;
        foregroundName = "";
        SendToShell?.Invoke(new(searchSession, "search-begin", AnchorWindow: hwnd, SourceWindow: previousWindow));
    }

    internal void ReceiveShell(FilePreviewMessage message)
    {
        if (!visible || message.Id != searchSession) return;
        if (message.Command == "search-preview-open") { Run(previewItem); return; }
        if (message.Command == "search-preview-close") { StopPreview(); return; }
        if (message.Command == "search-clipboard-status") { if (clipboardLayout) SetActivity(message.Text ?? ""); return; }
        if (message.Command == "search-clipboard-preview-result") { _ = ShowClipboardPreview(message); return; }
        LauncherResult[] rows = (message.Entries ?? []).Select(entry => Enum.TryParse<LauncherKind>(entry.Kind, out var kind)
            ? new LauncherResult(entry.Name, entry.Detail, entry.Target, kind) { ClipboardFormat = entry.Format } : null).OfType<LauncherResult>().ToArray();
        switch (message.Command)
        {
            case "search-context":
                searchContext = rows;
                appMenus = rows.Where(item => item.Kind == LauncherKind.Menu).ToArray();
                layoutAvailable = (message.Entries ?? []).Any(entry => entry.Kind == "Layout");
                foregroundName = message.Title;
                if (scope is LauncherScope.All or LauncherScope.Apps or LauncherScope.Windows or LauncherScope.Menus or LauncherScope.Commands) Refresh();
                break;
            case "search-streams":
                // Capture sources and Parsec computers can arrive after the first context, once discovery finishes.
                searchContext = searchContext.Where(item => item.Kind != LauncherKind.Stream).Concat(rows).ToArray();
                if (scope is LauncherScope.All or LauncherScope.Apps && (Query.Text.Length > 0 || scope == LauncherScope.Apps)) Refresh();
                break;
            case "search-menu-results":
                appMenus = rows.Concat(appMenus).DistinctBy(item => (item.Name, item.Detail)).ToArray();
                searchContext = searchContext.Where(item => item.Kind != LauncherKind.Menu).Concat(appMenus).ToArray();
                menuLoaded = true;
                if (PreviousAppHasFocus()) Activate();
                if (scope == LauncherScope.Menus || Query.Text.StartsWith("menu", StringComparison.OrdinalIgnoreCase)) Refresh();
                break;
            case "search-clipboard-results":
                if (!clipboardLayout) break;
                clipboard = rows;
                clipboardLoaded = true;
                Refresh();
                break;
            case "search-audio-results":
                audioOutputs = rows;
                audioLoaded = true;
                if (Query.Text.StartsWith("audio output", StringComparison.OrdinalIgnoreCase)) Refresh();
                break;
        }
    }

    private bool PreviousAppHasFocus()
    {
        if (previousWindow == 0) return false;
        nint foreground = GetForegroundWindow();
        return foreground == previousWindow || GetAncestor(foreground, 3) == previousWindow;
    }

    private static string ResultIdentity(LauncherResult? item) => item is null ? "" :
        (item.IsClipboard ? LauncherKind.Clipboard : item.Kind) + "|" + item.Target.ToUpperInvariant() +
        (item.Target == "power-plan" ? item.Argument : "");

    private double MatchScore(LauncherResult item, string query, string[] words)
    {
        int score = Math.Max(LauncherSearch.Fuzzy(item.Name, query, words), item.Kind is LauncherKind.Window or LauncherKind.Menu or
            LauncherKind.Clipboard or LauncherKind.Pinned or LauncherKind.Stream ? LauncherSearch.Fuzzy(item.Detail, query, words) * 4 / 5 : 0);
        if (item.Kind == LauncherKind.Window && item.Detail.Equals(query, StringComparison.OrdinalIgnoreCase)) score = 111;
        if (item.Target.Equals(query, StringComparison.OrdinalIgnoreCase)) score = 110;
        if (score == 0) return 0;
        if (item.Target == "scope:Clipboard" && query.Length > 0 && LauncherSearch.Fuzzy("Clipboard", query, words) > 0)
            score += 32;
        return score + usage.Score(item) * 5 + (item.Kind == LauncherKind.Pinned ? 8 : 0) - (item.Kind == LauncherKind.Menu ? 5 : 0);
    }

    private IEnumerable<LauncherResult> CommandResults(string query, string[] words) =>
        LauncherSearch.Commands.Concat(BuiltInActions).Concat(scripts).Concat(layoutAvailable ? LayoutActions : SnapActions)
        .Where(item => rupeeEnabled || item.Kind != LauncherKind.Errand)
            .Where(item => MatchScore(item, query, words) > 0);

    private bool HandlePreviewKey(bool repeat)
    {
        if (previewHeld) return true;
        if (repeat ||
            Results.SelectedItem is not LauncherResult { Kind: LauncherKind.File or LauncherKind.Window } item ||
            (item.Kind == LauncherKind.File ? SendToShell is null : ShowWindowPreview is null)) return false;
        previewTypeSpace = Query.FocusState != FocusState.Unfocused && !previewArmed;
        previewHeld = true;
        previewItem = item;
        _ = PreviewAfterHold(item);
        return true;
    }

    private async Task PreviewAfterHold(LauncherResult item)
    {
        using var hold = new CancellationTokenSource();
        previewDelay = hold;
        try
        {
            await Task.Delay(250, hold.Token);
            if (hold.IsCancellationRequested) return;
            previewTypeSpace = false;
            if (item.Kind == LauncherKind.File) SendToShell?.Invoke(new(searchSession, "search-preview", Text: item.Target));
            else if (long.TryParse(item.Target, out long window))
            {
                var bounds = WindowBounds();
                var (_, work, _, _) = DesktopAlignment.DisplayAt(new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
                ShowWindowPreview?.Invoke((nint)window, item.Name, work);
            }
        }
        catch (OperationCanceledException) when (hold.IsCancellationRequested) { }
        finally { if (previewDelay == hold) previewDelay = null; }
    }

    private void StopPreview()
    {
        previewArmed = false;
        previewTypeSpace = false;
        if (!previewHeld) return;
        previewHeld = false;
        previewDelay?.Cancel();
        if (previewItem?.Kind == LauncherKind.Window) ShowWindowPreview?.Invoke(0, "", default);
        else SendToShell?.Invoke(new(searchSession, "search-preview-hide"));
        previewItem = null;
    }

    private void FinishPreviewKey()
    {
        bool typeSpace = previewTypeSpace && Query.FocusState != FocusState.Unfocused;
        StopPreview();
        if (!typeSpace || Query.Text.Length - Query.SelectionLength >= Query.MaxLength) return;
        int cursor = Query.SelectionStart;
        Query.Text = Query.Text.Remove(cursor, Query.SelectionLength).Insert(cursor, " ");
        Query.Select(cursor + 1, 0);
    }

    internal void ActivatePreviewResult() => Run(previewItem);
    internal void CloseSearchPreview() => StopPreview();

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
}
