using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using Windows.System;
using Windows.UI.Core;

namespace Midna.Settings;

public sealed partial class LauncherWindow : Window
{
    private const int WidthDip = 620, ClipboardWidthDip = 860, BarHeightDip = 60, RowHeightDip = 50, FooterHeightDip = 53;
    private const int Cloak = 13; // The DWM attribute that hides a window while it goes on drawing.
    private readonly nint hwnd;
    private readonly DesktopAlignment alignment = new();
    private readonly LauncherPlacement placement = new();
    private readonly List<LauncherResult> recent = [];
    private readonly ObservableCollection<LauncherResult> displayedResults = [];
    private readonly LauncherIcons icons = new();
    private readonly SemaphoreSlim scanSlot = new(1, 1);
    private Task<LauncherResult[]>? appCatalog;
    private CancellationTokenSource? search;
    private LauncherScope scope;
    private DesktopAlignment.Point grab, origin;
    private int requestedRows;
    private LauncherResult? actionItem;
    private bool confirmingRemoval;
    private bool visible, dragging, moved, rendering, browsing, rehearsed, rehearsing, closed;
    private string? preferredResult;
    private string activity = "";
    internal bool ExitOnHide { get; init; }

    public LauncherWindow()
    {
        InitializeComponent();
        Results.ItemsSource = displayedResults;
        Title = "Midna Search";
        SystemBackdrop = new DesktopAcrylicBackdrop();
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        WindowFrame.HideFromTaskbar(hwnd);
        WindowFrame.Round(hwnd);
        WindowFrame.SetAttribute(hwnd, 3, 1); // Disable DWM show and hide transitions for Search.

        foreach (var target in Enum.GetValues<LauncherScope>())
        {
            var option = new MenuFlyoutItem { Text = target.ToString() };
            option.Click += (_, _) =>
            {
                SetScope(target);
                Query.Focus(FocusState.Programmatic);
            };
            ScopeMenu.Items.Add(option);
        }
        Query.TextChanged += (_, _) =>
        {
            if (changingTool) return;
            StopPreview();
            if (string.IsNullOrWhiteSpace(Query.Text)) preferredResult = null;
            browsing = false;
            Refresh();
        };
        Layout.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, args) =>
        {
            if (args.Key == VirtualKey.Space && previewHeld) { FinishPreviewKey(); args.Handled = true; }
        }), true);
        Layout.Loaded += (_, _) => { if (visible) Query.Focus(FocusState.Programmatic); };
        Layout.PreviewKeyDown += OnKey;
        Results.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is LauncherResult { IsClipboard: true } item)
            {
                preferredResult = ResultIdentity(item);
                Results.SelectedItem = item;
                Query.Focus(FocusState.Programmatic);
            }
            else Run(args.ClickedItem as LauncherResult);
        };
        Results.ContainerContentChanging += (sender, args) =>
        {
            if (!args.InRecycleQueue && args.Item is LauncherResult item) _ = icons.SetIcon(item);
        };
        Results.SelectionChanged += (_, _) =>
        {
            if (rendering) return;
            StopPreview();
            preferredResult = Results.SelectedItem is LauncherResult item ? ResultIdentity(item) : null;
            UpdateActions();
        };
        Open.Click += (_, _) => Run(Results.SelectedItem as LauncherResult);
        BackToSearch.Click += (_, _) => LeaveTool();
        DragHandle.PointerPressed += StartDrag;
        DragHandle.PointerMoved += Drag;
        DragHandle.PointerReleased += (_, args) => { Drag(); EndDrag(); DragHandle.ReleasePointerCapture(args.Pointer); };
        DragHandle.PointerCanceled += (_, _) => EndDrag();
        DragHandle.PointerCaptureLost += (_, _) => EndDrag();
        Activated += (_, args) =>
        {
            if (!ExitOnHide && args.WindowActivationState == WindowActivationState.Deactivated && visible && !dragging &&
                !confirmingRemoval && !(menuRequested && !menuLoaded && PreviousAppHasFocus())) Hide();
        };
        Closed += (_, _) =>
        {
            visible = rehearsing = false;
            closed = true;
            search?.Cancel();
            DisposeSearchFeatures();
            alignment.Dispose();
        };
    }

    internal void WarmUp()
    {
        appCatalog ??= Task.Run(LauncherSearch.LoadApps);
        WarmSearchFeatures();
        if (rehearsed) return;
        rehearsed = true;
        _ = Rehearse(appCatalog);
    }

    /// <summary>
    /// Runs through a search once, unseen. Otherwise the first letter typed after signing in waits for the result rows, the
    /// calculator and the file index to load from disk.
    /// </summary>
    private async Task Rehearse(Task<LauncherResult[]> catalog)
    {
        var providers = Task.Run(async () =>
        {
            await LauncherCalculator.Calculate("=1+1", CancellationToken.None);
            LauncherSearch.Indexed("midna", CancellationToken.None);
        });
        try
        {
            var rows = (await catalog).OrderByDescending(usage.Score).Take(8).ToArray();
            if (visible || closed) return;
            rehearsing = true;
            WindowFrame.SetAttribute(hwnd, Cloak, 1);
            AppWindow.Show(false);
            Render(rows, keepSelection: false, "");
            await Task.Delay(400);
            EndRehearsal();
            await providers;
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            EndRehearsal();
        }
    }

    private void EndRehearsal()
    {
        if (!rehearsing) return;
        rehearsing = false;
        ShowWindow(hwnd, 0);
        WindowFrame.SetAttribute(hwnd, Cloak, 0);
    }

    internal void Toggle(DesktopAlignment.Point pointer, nint foreground = 0, int ownerProcess = 0)
    {
        if (visible) { Hide(); return; }
        EndRehearsal();
        UpdateToolNavigation(null);
        Query.Text = "";
        browsing = false;
        scope = LauncherScope.All;
        ScopeName.Text = "All";
        requestedRows = 0;
        preferredResult = null;
        ResultBody.Visibility = Visibility.Collapsed;
        appCatalog ??= Task.Run(LauncherSearch.LoadApps);
        var (screen, work, dpi, device) = DesktopAlignment.DisplayAt(pointer);
        int width = Math.Min(work.Width, Pixels(WidthDip, dpi));
        int height = Math.Min(work.Height, Pixels(BarHeightDip, dpi));
        var position = placement.Read(device, work, width, height) ?? new(screen.CenterX - width / 2, screen.CenterY - height / 2);
        visible = true;
        var target = new RectInt32(Math.Clamp(position.X, work.Left, work.Right - width),
            Math.Clamp(position.Y, work.Top, work.Bottom - height), width, height);
        if (!WindowBounds().Equals(target)) AppWindow.MoveAndResize(target);
        Activate();
        if (GetForegroundWindow() != hwnd && !SetForegroundWindow(hwnd))
        {
            uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), 0);
            uint current = GetCurrentThreadId();
            if (foregroundThread != 0 && foregroundThread != current && AttachThreadInput(current, foregroundThread, true))
            {
                try { SetForegroundWindow(hwnd); }
                finally { AttachThreadInput(current, foregroundThread, false); }
            }
        }
        Query.Focus(FocusState.Programmatic);
        BeginSearchSession(foreground, ownerProcess);
    }

    internal void ShowFromCursor()
    {
        GetCursorPos(out var pointer);
        Toggle(pointer);
    }

    private void Hide()
    {
        StopPreview();
        SetClipboardLayout(false);
        SendToShell?.Invoke(new(searchSession, "search-end"));
        visible = false;
        ShowWindow(hwnd, 0);
        EndDrag();
        search?.Cancel();
        if (ExitOnHide) Close();
    }

    private void SetScope(LauncherScope value)
    {
        UpdateToolNavigation(null);
        preferredResult = null;
        scope = value;
        ScopeName.Text = value.ToString();
        browsing = value != LauncherScope.All;
        Refresh();
    }

    private async void Refresh()
    {
        search?.Cancel();
        if (!visible) return;
        using var request = new CancellationTokenSource();
        search = request;
        try { await Search(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        {
            if (!request.IsCancellationRequested) SetActivity("Some search locations couldn’t be opened.");
        }
        finally { if (search == request) search = null; }
    }

    private async Task Search(CancellationToken token)
    {
        string query = ResolveAlias(Query.Text.Trim());
        if (await SearchSpecial(query, token)) return;
        string[] words = LauncherSearch.Words(query);
        var selectedScope = scope;
        if (query.Length == 0 && !browsing && selectedScope == LauncherScope.All)
        {
            ResizeSurface(0);
            return;
        }
        bool apps = selectedScope is LauncherScope.All or LauncherScope.Apps;
        bool commands = selectedScope is LauncherScope.All or LauncherScope.Commands;
        bool files = selectedScope is LauncherScope.All or LauncherScope.Files;
        var immediate = new List<LauncherResult>();
        var indexed = new List<LauncherResult>();
        var scanned = new List<LauncherResult>();
        LauncherResult[] appResults = [];
        bool fileSearch = files && query.Length >= 2;
        if (selectedScope == LauncherScope.All && query.StartsWith('?'))
        {
            string terms = query[1..].Trim();
            if (terms.Length > 0)
                immediate.Add(new("Search the web for “" + terms + "”", "Open in your browser",
                    "https://www.google.com/search?q=" + Uri.EscapeDataString(terms), LauncherKind.Web));
            Render(immediate, keepSelection: false, terms.Length > 0 ? "" : "Type a web search after ?");
            SetActivity("Web search");
            return;
        }
        var calculation = commands && query.Length > 0 ? await LauncherCalculator.Calculate(query, token) : null;
        token.ThrowIfCancellationRequested();
        if (calculation is not null)
        {
            Render([calculation], keepSelection: false, "");
            SetActivity("Calculator");
            return;
        }
        if (files && LauncherSearch.QualifiedPath(query) is { } path)
        {
            SetActivity("Checking path…");
            Render([], keepSelection: true, "", pending: true);
            var result = await Task.Run(() => LauncherSearch.DirectPath(path), token);
            token.ThrowIfCancellationRequested();
            if (result is not null)
            {
                Render([result], keepSelection: false, "");
                SetActivity("File or folder");
                return;
            }
        }
        if (query.Length == 0)
        {
            immediate.AddRange(recent.Where(item => selectedScope switch
            {
                LauncherScope.Apps => item.Kind == LauncherKind.App,
                LauncherScope.Files => item.IsFile,
                LauncherScope.Commands => item.Kind == LauncherKind.Command,
                _ => true
            }));
            if (commands) immediate.AddRange(LauncherSearch.Commands.Take(selectedScope == LauncherScope.All ? 4 : int.MaxValue));
            // Connected capture sources and Parsec computers are listed with the apps.
            if (selectedScope == LauncherScope.Apps)
                immediate.AddRange(searchContext.Where(item => item.Kind == LauncherKind.Stream && !immediate.Contains(item)));
        }
        else
        {
            if (commands) immediate.AddRange(CommandResults(query, words));
            if (selectedScope is LauncherScope.All or LauncherScope.Apps)
                immediate.AddRange(searchContext.Where(item => (selectedScope == LauncherScope.All || item.Kind == LauncherKind.Stream) &&
                        MatchScore(item, query, words) > 0)
                    .OrderByDescending(item => MatchScore(item, query, words)).Take(16));
        }
        if (commands && query.Length == 0 && selectedScope == LauncherScope.Commands)
            immediate.AddRange(CommandResults(query, words).Except(LauncherSearch.Commands));

        string emptyText = query.Length == 0 ? "Type a file or folder name to search this PC." :
            files && !fileSearch ? "Enter at least two characters for files and folders." : "No matches";
        bool published = false;
        bool providersFinished = false;
        Task? publication = null;
        void Show(bool pending)
        {
            var matches = immediate.Concat(appResults)
                .OrderByDescending(item => MatchScore(item, query, words));
            var fileResults = indexed.Concat(scanned)
                .DistinctBy(ResultIdentity)
                .OrderByDescending(item => MatchScore(item, query, words));
            var results = matches.Concat(fileResults.Take(LauncherSearch.FileLimit)).DistinctBy(ResultIdentity);
            if (published)
            {
                // Keep rows already offered to the pointer and keyboard in their original slots.
                var visible = displayedResults.Select(ResultIdentity).ToHashSet();
                var additions = results.Where(item => !visible.Contains(ResultIdentity(item))).ToArray();
                int remainingFiles = LauncherSearch.FileLimit - displayedResults.Count(item => item.IsFile);
                results = displayedResults.Concat(additions.Where(item => !item.IsFile))
                    .Concat(additions.Where(item => item.IsFile).Take(remainingFiles));
            }
            Render(results, keepSelection: true, emptyText, pending);
            if (Results.SelectedItem is LauncherResult selected) preferredResult = ResultIdentity(selected);
            published = true;
        }

        async Task PublishBatch()
        {
            await Task.Delay(65);
            if (!providersFinished && !token.IsCancellationRequested) Show(pending: true);
        }

        void QueuePublication()
        {
            if (publication is not { IsCompleted: false }) publication = PublishBatch();
        }
        SetActivity(fileSearch ? "Searching this PC…" : apps ? "Finding apps…" : "");
        if (!apps || appCatalog is not { IsCompletedSuccessfully: true }) Show(pending: true);
        token.ThrowIfCancellationRequested();

        async Task FindApps()
        {
            if (!apps) return;
            appCatalog ??= Task.Run(LauncherSearch.LoadApps);
            var installed = await appCatalog.WaitAsync(token);
            if (query.Length != 0 || selectedScope != LauncherScope.All || immediate.Count == 0)
                appResults = installed
                    .Select(item => (Item: item, Score: MatchScore(item, query, words)))
                    .Where(match => match.Score > 0)
                    .OrderByDescending(match => match.Score).Take(query.Length == 0 ? 10 : 16)
                    .Select(match => match.Item).ToArray();
            token.ThrowIfCancellationRequested();
            // Everything but the files is in memory, so show it with the keystroke and let the files follow.
            if (fileSearch && !published) Show(pending: true);
            else QueuePublication();
        }

        async Task FindFiles()
        {
            if (!fileSearch) return;
            await Task.Delay(160, token);
            var everything = await Task.Run(() => LauncherEverything.Search(query, token), token);
            indexed = everything ?? await Task.Run(() => LauncherSearch.Indexed(query, token), token);
            token.ThrowIfCancellationRequested();
            QueuePublication();
            if (everything is not null || selectedScope != LauncherScope.Files || indexed.Count >= LauncherSearch.FileLimit) return;

            var found = new HashSet<string>(indexed.Select(item => item.Target), StringComparer.OrdinalIgnoreCase);
            await scanSlot.WaitAsync(token);
            try
            {
                scanned = await Task.Run(() =>
                {
                    var results = new List<LauncherResult>();
                    using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                    budget.CancelAfter(1500);
                    try { LauncherSearch.Scan(query, budget.Token, item =>
                    {
                        if (!found.Add(item.Target)) return false;
                        results.Add(item);
                        return true;
                    }); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    return results;
                }, token);
            }
            finally { scanSlot.Release(); }
        }

        await Task.WhenAll(FindApps(), FindFiles());
        token.ThrowIfCancellationRequested();
        providersFinished = true;
        token.ThrowIfCancellationRequested();
        SetActivity(query.Length > 0 ? "" : selectedScope == LauncherScope.All ? "Type ? to search the web" : "");
        Show(pending: false);
    }

    private void Render(IEnumerable<LauncherResult> results, bool keepSelection, string emptyText, bool pending = false)
    {
        if (!keepSelection) preferredResult = null;
        var items = results.ToArray();
        int previousIndex = Results.SelectedIndex;
        int index = preferredResult is null ? -1 : Array.FindIndex(items, item => ResultIdentity(item) == preferredResult);
        if (index < 0 && !pending) preferredResult = null;
        int selectedIndex = items.Length == 0 ? -1 : Math.Max(index, 0);
        rendering = true;
        try
        {
            for (int row = 0; row < items.Length; row++)
                if (row >= displayedResults.Count) displayedResults.Add(items[row]);
                else if (!SameRow(displayedResults[row], items[row])) displayedResults[row] = items[row];
            while (displayedResults.Count > items.Length) displayedResults.RemoveAt(displayedResults.Count - 1);
            if (Results.SelectedIndex != selectedIndex) Results.SelectedIndex = selectedIndex;
        }
        finally { rendering = false; }
        if (previewHeld && ResultIdentity(Results.SelectedItem as LauncherResult) != ResultIdentity(previewItem)) StopPreview();
        if (selectedIndex >= 0 && previousIndex >= 0 && previousIndex != selectedIndex && (index >= 0 || !pending))
            Results.ScrollIntoView(displayedResults[selectedIndex]);
        UpdateActions();
        Empty.Text = emptyText;
        Empty.Visibility = items.Length == 0 && (activity.Length == 0 || !activity.EndsWith('…'))
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
        int rows = clipboardLayout ? 7 : 6;
        if (rows != requestedRows) ResizeSurface(rows);
    }

    private static bool SameRow(LauncherResult left, LauncherResult right) => ReferenceEquals(left, right) ||
        (left.Kind, left.Target, left.Name, left.Detail, left.Argument, left.Number, left.CustomGlyph, left.ClipboardFormat) ==
        (right.Kind, right.Target, right.Name, right.Detail, right.Argument, right.Number, right.CustomGlyph, right.ClipboardFormat);

    private static int Pixels(int dip, int dpi) => (int)Math.Round(dip * dpi / 96.0);

    private RectInt32 WindowBounds()
    {
        var point = AppWindow.Position;
        var size = AppWindow.Size;
        return new(point.X, point.Y, size.Width, size.Height);
    }

    private void ResizeSurface(int rows)
    {
        requestedRows = rows;
        if (dragging) return;
        bool hasResults = rows > 0;
        var visibility = hasResults ? Visibility.Visible : Visibility.Collapsed;
        var current = WindowBounds();
        var (_, work, dpi, _) = DesktopAlignment.DisplayAt(new(current.X + current.Width / 2, current.Y + current.Height / 2));
        int width = Math.Min(work.Width, Pixels(clipboardLayout ? ClipboardWidthDip : WidthDip, dpi));
        int height = Math.Min(work.Height, Pixels(BarHeightDip + (rows > 0 ? FooterHeightDip + rows * RowHeightDip : 0), dpi));
        ResultBody.Visibility = visibility;
        int x = Math.Clamp(current.X + (current.Width - width) / 2, work.Left, work.Right - width);
        var target = new RectInt32(x, Math.Clamp(current.Y, work.Top, work.Bottom - height), width, height);
        if (!current.Equals(target)) AppWindow.MoveAndResize(target);
    }

    private void SetActivity(string value)
    {
        activity = value;
        bool busy = value.EndsWith('…');
        Busy.IsActive = busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = Results.Items.Count == 0 && !busy ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        int count = Results.Items.Count;
        string total = count == 1 ? "1 result" : $"{count} results";
        // The preview shortcut now sits beside the selected row, so the footer keeps the count.
        Status.Text = activity.Length > 0 ? activity : total;
    }

    private void UpdateActions()
    {
        var item = Results.SelectedItem as LauncherResult;
        bool selected = item is not null;
        Open.IsEnabled = Actions.IsEnabled = selected;
        Open.Content = (item is null ? "Open" : PrimaryAction(item)) + (item?.OpensTool == true ? "  Tab" : "  ↵");
        UpdateClipboardPreview(item);
        UpdateStatus();
        if (ReferenceEquals(actionItem, item)) return;
        actionItem?.SetHint("");
        item?.SetHint(SelectedHint(item));
        actionItem = item;
        // The window is sized to its rows, so let the menu leave its bounds instead of failing to open above the footer.
        var menu = new MenuFlyout { ShouldConstrainToRootBounds = false, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        // Actions opens over the results; closing it leaves the query, caret, and selected result as they were.
        menu.Closed += (_, _) => { if (visible) Query.Focus(FocusState.Programmatic); };
        if (item is not null)
        {
            Add(PrimaryAction(item), () => Run(item), item.OpensTool ? "Tab" : "Enter");
            AddSearchActions(item, (name, action) => Add(name, action));
            if (item.IsFile || item.Kind == LauncherKind.App && Path.IsPathFullyQualified(item.Target))
            {
                if (item.IsFile) Add("Show in File Explorer", () => Reveal(item), "Ctrl+Enter");
                else Add("Show in File Explorer", () => Reveal(item));
                Add("Copy Path", () => Copy(item.Target), "Ctrl+Shift+C");
                Add("Properties", () => LaunchShellAction(item.Target, "properties"));
            }
            if (item.Kind == LauncherKind.App)
            {
                if (Path.GetExtension(item.Target).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                    Path.IsPathFullyQualified(item.Target)) Add("Run as administrator…", () => LaunchShellAction(item.Target, "runas"));
                if (!Path.IsPathFullyQualified(item.Target)) Add("Copy app link", () => Copy(item.Target));
                Add("Uninstall…", () => _ = Uninstall(item));
            }
            if (item.Kind == LauncherKind.Web) Add("Copy link", () => Copy(item.Target));
            if (item.Kind != LauncherKind.Calculation) Add("Copy name", () => Copy(item.Name));
        }
        Actions.Flyout = menu;
        void Add(string name, Action action, string? shortcut = null)
        {
            var entry = new MenuFlyoutItem { Text = name };
            if (shortcut is not null) entry.KeyboardAcceleratorTextOverride = shortcut;
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    private static string SelectedHint(LauncherResult item) => item switch
    {
        { OpensTool: true } => "Tab",
        { Kind: LauncherKind.File or LauncherKind.Window } => "Hold Space to preview",
        _ => PrimaryAction(item) + "  ↵"
    };

    private void OnKey(object sender, KeyRoutedEventArgs args)
    {
        if (confirmingRemoval) return;
        if (args.Key is not (VirtualKey.Space or VirtualKey.Escape) && previewHeld && previewTypeSpace)
            FinishPreviewKey();
        bool control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        switch (args.Key)
        {
            case VirtualKey.Escape:
                if (previewHeld) StopPreview();
                else if (!LeaveTool()) Hide();
                break;
            case VirtualKey.Space when !control && !shift && HandlePreviewKey(args.KeyStatus.WasKeyDown):
                break;
            case VirtualKey.Tab when previewHeld && previewItem?.Kind == LauncherKind.File:
                SendToShell?.Invoke(new(searchSession, "search-preview-source"));
                break;
            case VirtualKey.Tab when !control && !shift && !args.KeyStatus.WasKeyDown &&
                Query.FocusState != FocusState.Unfocused && requestedRows > 0 && Results.SelectedItem is LauncherResult { OpensTool: true } tool:
                OpenTool(tool);
                break;
            case VirtualKey.Down when requestedRows == 0:
                browsing = true;
                Refresh();
                break;
            case VirtualKey.K when control && Actions.IsEnabled && requestedRows > 0:
                Actions.Flyout?.ShowAt(Actions);
                break;
            case VirtualKey.Down or VirtualKey.Up when Query.FocusState != FocusState.Unfocused:
                if (Results.Items.Count > 0)
                {
                    Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (args.Key == VirtualKey.Down ? 1 : -1), 0, Results.Items.Count - 1);
                    Results.ScrollIntoView(Results.SelectedItem);
                    if (Results.SelectedItem is LauncherResult { Kind: LauncherKind.File or LauncherKind.Window }) previewArmed = true;
                }
                break;
            case VirtualKey.Enter when requestedRows > 0 && control && Results.SelectedItem is LauncherResult { IsFile: true } item:
                Reveal(item);
                break;
            case VirtualKey.Enter when requestedRows > 0 && Query.FocusState != FocusState.Unfocused:
                if (Results.SelectedItem is not LauncherResult { OpensTool: true }) Run(Results.SelectedItem as LauncherResult);
                break;
            case VirtualKey.C when control && shift && Results.SelectedItem is LauncherResult file &&
                (file.IsFile || file.Kind == LauncherKind.App && Path.IsPathFullyQualified(file.Target)):
                Copy(file.Target);
                break;
            case VirtualKey.F5:
                appCatalog = null;
                LoadSearchFeatures();
                Refresh();
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    private void LaunchShellAction(string target, string verb)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Verb = verb });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
        {
            SetActivity("Windows couldn’t complete this action.");
        }
    }

    private async Task Uninstall(LauncherResult item)
    {
        const string appsFolder = @"shell:AppsFolder\";
        int separator = item.Target.IndexOf('!');
        if (!item.Target.StartsWith(appsFolder, StringComparison.OrdinalIgnoreCase) || separator <= appsFolder.Length)
        {
            LaunchShellAction("ms-settings:appsfeatures", "open");
            return;
        }
        try
        {
            var manager = new PackageManager();
            var packages = manager.FindPackagesForUser("", item.Target[appsFolder.Length..separator])
                .Where(package => !package.IsFramework && !package.IsResourcePackage && !package.IsBundle &&
                    package.SignatureKind != PackageSignatureKind.System)
                .ToArray();
            if (packages.Length != 1)
            {
                LaunchShellAction("ms-settings:appsfeatures", "open");
                return;
            }
            confirmingRemoval = true;
            search?.Cancel();
            SetActivity("");
            ResizeSurface(6);
            var dialog = new ContentDialog
            {
                XamlRoot = Layout.XamlRoot, Title = $"Uninstall {item.Name}?",
                Content = "Windows will remove this app from your account and may remove its local data.",
                PrimaryButtonText = "Uninstall", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var result = await manager.RemovePackageAsync(packages[0].Id.FullName);
            if (result.ExtendedErrorCode is { HResult: not 0 })
            {
                SetActivity($"Windows couldn’t uninstall {item.Name}.");
                return;
            }
            recent.RemoveAll(result => result.Target.Equals(item.Target, StringComparison.OrdinalIgnoreCase));
            appCatalog = null;
            Refresh();
            SetActivity($"{item.Name} was uninstalled.");
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetActivity($"Windows couldn’t uninstall {item.Name}.");
        }
        finally
        {
            confirmingRemoval = false;
            if (visible) ResizeSurface(6);
        }
    }

    private void Run(LauncherResult? item)
    {
        if (item is null) return;
        if (RunSearchFeature(item)) return;
        if (item.Kind == LauncherKind.Calculation)
        {
            Copy(item.Target);
            return;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(item.Target) { UseShellExecute = true });
            usage.Record(item);
            if (item.Kind != LauncherKind.Web)
            {
                recent.RemoveAll(entry => entry.Target.Equals(item.Target, StringComparison.OrdinalIgnoreCase));
                recent.Insert(0, item);
                if (recent.Count > 12) recent.RemoveAt(12);
            }
            Hide();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
        {
            SetActivity("Windows couldn’t open " + item.Name + ".");
        }
    }

    private void Reveal(LauncherResult item)
    {
        try
        {
            var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            {
                UseShellExecute = true, Arguments = "/select,\"" + item.Target + "\""
            };
            using var process = Process.Start(explorer);
            Hide();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            SetActivity("File Explorer couldn’t open this location.");
        }
    }

    private void Copy(string value)
    {
        try
        {
            var data = new DataPackage();
            data.SetText(value);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            SetActivity("Copied to clipboard");
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            SetActivity("The clipboard is unavailable.");
        }
    }

    private void StartDrag(object sender, PointerRoutedEventArgs args)
    {
        if (!args.GetCurrentPoint(DragHandle).Properties.IsLeftButtonPressed || !GetCursorPos(out grab)) return;
        var position = AppWindow.Position;
        origin = new(position.X, position.Y);
        moved = false;
        dragging = DragHandle.CapturePointer(args.Pointer);
    }

    private void Drag(object sender, PointerRoutedEventArgs args) => Drag();

    private void Drag()
    {
        if (!dragging || !GetCursorPos(out var pointer)) return;
        int dx = pointer.X - grab.X, dy = pointer.Y - grab.Y;
        if (!moved && Math.Max(Math.Abs(dx), Math.Abs(dy)) < 3) return;
        moved = true;
        int left = origin.X + dx, top = origin.Y + dy;
        var size = AppWindow.Size;
        var result = alignment.Snap(pointer, new(left, top, left + size.Width, top + size.Height));
        AppWindow.Move(new PointInt32(result.X, result.Y));
    }

    private void EndDrag()
    {
        if (!dragging) return;
        dragging = false;
        alignment.Dispose();
        if (moved)
        {
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            var display = DesktopAlignment.DisplayAt(new(position.X + size.Width / 2, position.Y + size.Height / 2));
            int baseWidth = Math.Min(display.Work.Width, Pixels(WidthDip, display.Dpi));
            int baseHeight = Math.Min(display.Work.Height, Pixels(BarHeightDip, display.Dpi));
            placement.Save(display.Device, display.Work, baseWidth, baseHeight,
                new(position.X + (size.Width - baseWidth) / 2, position.Y));
        }
        if (visible) ResizeSurface(requestedRows);
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, nint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint first, uint second, bool attach);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out DesktopAlignment.Point point);
}
