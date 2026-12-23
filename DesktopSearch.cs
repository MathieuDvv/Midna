using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

internal sealed partial class DesktopShell
{
    private long searchSession;
    private nint searchWindow;
    private DesktopWindow? searchForeground;
    private CancellationTokenSource? searchMenus;
    private Dictionary<string, Action> searchActions = [];
    private FilePreview? launcherPreview;
    private SearchClipboard? searchClipboard;
    private SearchSnippets? searchSnippets;
    private bool ExpandSearchSnippet(uint key, uint scan, bool released) =>
        !lockScreen.IsLocked && searchSnippets?.Key(key, scan, released) == true;
    private bool browsingClipboard;
    private bool searchDockHidden;
    private SearchHotkey? alternateSearchHotkey;
    private SearchShortcutChoice? activeSearchShortcutChoice;
    private StreamSources? streams;
    private bool searchOpen;
    private bool captureMonitorLocked;

    private void ConfigureSearch()
    {
        bool enabled = preferences.SearchEnabled;
        previewWindow?.ConfigureLauncher(enabled, preferences.RupeeEnabled);
        if (!preview && streams is null && (enabled || preferences.CaptureInMenuBar))
        {
            streams = new StreamSources(preferences, Save, app.Dispatcher, settingsFile);
            streams.Changed += PublishStreams;
            streams.SignalsChanged += PublishCaptureShortcut;
        }
        UpdateCaptureMonitor();
        if (enabled && searchSnippets is null)
        {
            var snippets = new SearchSnippets();
            searchSnippets = snippets;
            searchClipboard = new SearchClipboard(() => snippets.IgnoredApplications);
            searchClipboard.Changed += PublishClipboard;
        }
        else if (!enabled && searchSnippets is not null)
        {
            searchOpen = false;
            browsingClipboard = false;
            searchMenus?.Cancel();
            searchActions.Clear();
            searchForeground = null;
            launcherPreview?.Close();
            launcherPreview = null;
            searchClipboard?.Dispose();
            searchClipboard = null;
            searchSnippets.Dispose();
            searchSnippets = null;
        }
    }

    private void ConfigureSearchHotkey()
    {
        var binding = !preview && preferences.SearchEnabled ? SearchShortcutChoice.Resolve(preferences.SearchHotkey) : null;
        keyboard?.EnableSearchChord(binding?.Name == SearchShortcutChoice.Default);
        if (binding != activeSearchShortcutChoice)
        {
            alternateSearchHotkey?.Dispose();
            alternateSearchHotkey = binding is { Modifiers: > 0 } ? new SearchHotkey(binding.Modifiers, () =>
            {
                if (running && preferences.SearchEnabled && !lockScreen.IsLocked) SystemActions.TryMidnaSearch();
            }) : null;
            activeSearchShortcutChoice = binding;
        }
        SystemActions.SearchShortcut = binding?.Name == SearchShortcutChoice.Default && keyboard?.Installed == true ||
            alternateSearchHotkey?.Installed == true ? binding?.Name : null;
    }

    private void PublishClipboard()
    {
        if (browsingClipboard && searchClipboard is { } history)
            previewWindow?.ReplyToLauncher(new(searchSession, "search-clipboard-results", Entries: history.Results()));
    }

    /// <summary>Sends capture cards and Parsec computers again when they change while Search is open.</summary>
    private void PublishStreams()
    {
        PublishCaptureShortcut();
        if (searchOpen && streams is { } sources)
            previewWindow?.ReplyToLauncher(new(searchSession, "search-streams", Entries: sources.Entries()));
    }

    private void UpdateCaptureMonitor()
    {
        captureMonitorLocked = DesktopLocked;
        streams?.WatchSignals(preferences.CaptureInMenuBar && !captureMonitorLocked);
        PublishCaptureShortcut();
    }

    private void PublishCaptureShortcut()
    {
        var live = preferences.CaptureInMenuBar && !captureMonitorLocked ? streams?.LiveCaptures() ?? [] : [];
        foreach (var (bar, _) in bars.Values) bar.UpdateCaptureShortcut(live);
    }

    private async void OpenCaptureFromMenuBar(CaptureSource source)
    {
        if (!preferences.CaptureInMenuBar || DesktopLocked) return;
        await OpenStream(StreamSources.CapturePrefix + source.Id);
    }

    private async Task OpenStream(string target)
    {
        if ((streams is { } sources && await sources.Open(target, windows)) || disposed) return;
        System.Windows.MessageBox.Show("Midna couldn’t open this source. Check that it’s still connected.", "Midna",
            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    /// <summary>The menu bar app menu for a capture card viewer window.</summary>
    private IReadOnlyList<MenuEntry> StreamViewerMenu(DesktopWindow window) =>
        parsecWindows.ViewerMenu(window, streams?.SourceFor(window) is null ? null : () => streams?.Rename(window));

    private void ReceiveSearch(FilePreviewMessage message)
    {
        if (disposed || !preferences.SearchEnabled || lockScreen.IsLocked || previewWindow is null) return;
        if (message.Command == "search-begin")
        {
            searchMenus?.Cancel();
            launcherPreview?.Dismiss();
            searchSession = message.Id;
            browsingClipboard = false;
            searchWindow = (nint)message.AnchorWindow;
            var previous = (nint)message.SourceWindow;
            searchForeground = apps.Read(previous) ?? (focused is { } active && Native.IsWindow(active.Handle) ? active : null);
            var entries = windows.Where(window => !overlayApps.Excludes(window.AppKey))
                .Select(window => new LauncherEntry(window.Title, window.Name, window.Handle.ToString(), "Window")).ToList();
            if (windowManager is not null) entries.Add(new("Window layout", "", "", "Layout"));
            var menus = searchForeground is null || AppMenus.IsMidnaSettings(searchForeground) ? [] :
                searchForeground.Handle == focused?.Handle ? activeMenus : AppMenus.Shortcuts(searchForeground);
            (var results, searchActions) = SearchMenuEntries(menus, CancellationToken.None, expand: false, "menu:");
            entries.AddRange(results);
            searchOpen = true;
            if (streams is not null) entries.AddRange(streams.Entries());
            previewWindow.ReplyToLauncher(new(message.Id, "search-context", Title: searchForeground?.Name ?? "", Entries: [.. entries]));
            return;
        }
        if (message.Id != searchSession) return;
        switch (message.Command)
        {
            case "search-end":
                searchOpen = false;
                browsingClipboard = false;
                searchMenus?.Cancel();
                launcherPreview?.Dismiss();
                break;
            case "search-clipboard":
                browsingClipboard = true;
                PublishClipboard();
                break;
            case "search-clipboard-stop":
                browsingClipboard = false;
                break;
            case "search-clipboard-preview" when browsingClipboard && message.Text is { } id:
                if (searchClipboard is { } history) previewWindow.ReplyToLauncher(history.Preview(message.Id, id));
                break;
            case "search-clipboard-action":
                bool changed = searchClipboard?.Use(message.Text ?? "", message.Kind) == true;
                if (message.Kind == "copy" || !changed)
                    previewWindow.ReplyToLauncher(new(message.Id, "search-clipboard-status",
                        Text: changed ? "Copied to clipboard" : "The clipboard action couldn’t be completed."));
                break;
            case "search-audio":
                _ = ReadSearchAudio(message.Id);
                break;
            case "search-errand":
                SendSearchErrand(message.Text);
                break;
            case "search-menus":
                if (searchForeground is { } window && !AppMenus.IsMidnaSettings(window))
                    _ = ReadSearchMenus(message.Id, window);
                else previewWindow.ReplyToLauncher(new(message.Id, "search-menu-results", Entries: []));
                break;
            case "search-preview":
                if (message.Text is { } path && System.IO.Path.IsPathFullyQualified(path))
                {
                    launcherPreview ??= new FilePreview();
                    launcherPreview.Present(path, searchWindow, 0, 1,
                        () => previewWindow?.ReplyToLauncher(new(message.Id, "search-preview-open")),
                        () => previewWindow?.ReplyToLauncher(new(message.Id, "search-preview-close")));
                }
                break;
            case "search-preview-hide":
                launcherPreview?.Dismiss();
                break;
            case "search-preview-source":
                launcherPreview?.ToggleSource();
                break;
            case "search-rename-capture" when message.Text is { } capture:
                streams?.Rename(capture);
                break;
            case "search-run":
                _ = RunSearchAction(message);
                break;
        }
    }

    private async Task ReadSearchAudio(long id)
    {
        var outputs = await Task.Run(MicrophoneActivity.PlaybackDevices);
        if (id == searchSession && !disposed) previewWindow?.ReplyToLauncher(new(id, "search-audio-results", Entries: outputs));
    }

    private async Task ReadSearchMenus(long id, DesktopWindow window)
    {
        searchMenus?.Cancel();
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        searchMenus = request;
        nint owner = searchWindow;
        try
        {
            var (entries, actions) = await Task.Run(() =>
            {
                AppMenuAutomation.SearchWindow = owner;
                try
                {
                    var menus = AppMenus.Read(window, request.Token);
                    if (!menus.Any(AppMenus.IsAppCommand)) menus = [.. AppMenus.Shortcuts(window), .. menus];
                    return SearchMenuEntries(menus, request.Token, expand: true, "expanded-menu:");
                }
                finally { AppMenuAutomation.SearchWindow = 0; }
            });
            if (id != searchSession || request != searchMenus || disposed) return;
            foreach (var (key, action) in actions) searchActions[key] = action;
            previewWindow?.ReplyToLauncher(new(id, "search-menu-results", Entries: entries));
        }
        catch (Exception error) when (AppMenus.Unavailable(error))
        {
            if (id == searchSession && request == searchMenus)
                previewWindow?.ReplyToLauncher(new(id, "search-menu-results", Entries: []));
        }
        finally
        {
            if (request == searchMenus) searchMenus = null;
        }
    }

    private static (LauncherEntry[], Dictionary<string, Action>) SearchMenuEntries(
        IReadOnlyList<MenuEntry> menus, CancellationToken token, bool expand, string prefix)
    {
        var entries = new List<LauncherEntry>();
        var actions = new Dictionary<string, Action>();
        void Visit(IReadOnlyList<MenuEntry> children, string parent, int depth)
        {
            if (depth > 6) return;
            foreach (var item in children)
            {
                if (token.IsCancellationRequested || entries.Count >= 450) return;
                if (!item.Enabled || item.Label.Length == 0) continue;
                if (item.Action is { } action)
                {
                    string key = prefix + entries.Count;
                    entries.Add(new(item.Label, string.Join("  ·  ", new[] { parent, item.Shortcut }
                        .Where(value => !string.IsNullOrEmpty(value))), key, "Menu"));
                    actions.Add(key, action);
                }
                var group = item.Children ?? item.Loader?.Cached;
                if (group is null && expand && item.Loader is { } loader) group = loader.Load(token);
                if (group is { Count: > 0 }) Visit(group, parent.Length == 0 ? item.Label : parent + " › " + item.Label, depth + 1);
            }
        }
        Visit(menus, "", 0);
        return ([.. entries], actions);
    }

    private async Task RunSearchAction(FilePreviewMessage message)
    {
        if (message.Text is not { } action) return;
        if (message.Kind == "Window")
        {
            if (long.TryParse(action, out long handle) && apps.Read((nint)handle) is not null) Native.Activate((nint)handle);
            return;
        }
        if (message.Kind == "Menu")
        {
            if (searchForeground is { } window && Native.IsWindow(window.Handle) && searchActions.TryGetValue(action, out var command))
            {
                searchMenus?.Cancel();
                Native.Activate(window.Handle);
                AppMenus.RunAutomation(command);
            }
            return;
        }
        if (message.Kind == "Stream")
        {
            await OpenStream(action);
            return;
        }
        if (message.Kind == "Audio")
        {
            if (!await Task.Run(() => MicrophoneActivity.SetPlaybackDevice(action))) DesktopApps.Launch("ms-settings:sound");
            return;
        }
        if (message.Kind == "Snippet")
        {
            if (action.Length <= 4096 && searchForeground is { } target &&
                !SearchClipboard.PrivateOwner(target.Handle, searchSnippets?.IgnoredApplications))
            {
                Native.Activate(target.Handle);
                await Task.Delay(65);
                if (Native.GetForegroundWindow() == target.Handle)
                {
                    string value = SearchConfiguration.Expand(action, SearchClipboard.ReadSnippetText);
                    if (value.Length <= 4096) Native.ReplaceTypedText(0, value);
                }
            }
            return;
        }
        if (message.Kind == "Shell")
        {
            switch (action)
            {
                case "lock":
                    SystemActions.Lock();
                    break;
                case "settings":
                    ShowSettings(null);
                    break;
                case "do-not-disturb":
                    if (!await ShellFlyouts.ToggleDoNotDisturb()) DesktopApps.Launch("ms-settings:notifications");
                    break;
                case "hide-dock" or "show-dock":
                    searchDockHidden = action == "hide-dock";
                    if (searchDockHidden) HideDock();
                    else if (primary is { } display && !IsShellHidden(display)) ShowDock(display);
                    break;
                case "focus-timer" when message.Width is >= 1 and <= 180:
                    StartFocusTimer(message.Width);
                    break;
                case var snap when snap.StartsWith("snap:", StringComparison.Ordinal) && WindowSnapping.Parse(snap[5..]) is { } position:
                    if (searchForeground is { } snapped && Native.IsWindow(snapped.Handle))
                    {
                        Native.Activate(snapped.Handle);
                        WindowSnapping.Snap(snapped.Handle, position);
                    }
                    break;
            }
            return;
        }
        if (message.Kind != "Layout" || searchForeground is not { } arranged) return;
        Native.Activate(arranged.Handle);
        windowManager?.Command(action, arranged.Handle);
    }
}
