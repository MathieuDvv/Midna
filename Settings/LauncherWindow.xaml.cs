using System;
using System.Collections.Generic;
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
    private const int WidthDip = 620, BarHeightDip = 60, RowHeightDip = 50, FooterHeightDip = 53;
    private readonly nint hwnd;
    private readonly DesktopAlignment alignment = new();
    private readonly Dictionary<DesktopAlignment.Rect, DesktopAlignment.Point> positions = [];
    private readonly List<LauncherResult> recent = [];
    private readonly LauncherIcons icons = new();
    private readonly SemaphoreSlim scanSlot = new(1, 1);
    private Task<LauncherResult[]>? appCatalog;
    private CancellationTokenSource? search;
    private LauncherScope scope;
    private DesktopAlignment.Point grab, origin;
    private int requestedRows;
    private LauncherResult? actionItem;
    private bool confirmingRemoval;
    private bool visible, dragging, moved, rendering, userSelectedResult, browsing;
    private string activity = "";
    internal bool ExitOnHide { get; init; }

    public LauncherWindow()
    {
        InitializeComponent();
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
        Query.TextChanged += (_, _) => { browsing = false; Refresh(); };
        Layout.Loaded += (_, _) => { if (visible) Query.Focus(FocusState.Programmatic); };
        Layout.PreviewKeyDown += OnKey;
        Results.ItemClick += (_, args) => Run((LauncherResult)args.ClickedItem);
        Results.ContainerContentChanging += (sender, args) =>
        {
            if (!args.InRecycleQueue && args.Item is LauncherResult item) _ = icons.SetIcon(item);
        };
        Results.SelectionChanged += (_, _) =>
        {
            if (rendering) return;
            userSelectedResult = true;
            UpdateActions();
        };
        Open.Click += (_, _) => Run(Results.SelectedItem as LauncherResult);
        DragHandle.PointerPressed += StartDrag;
        DragHandle.PointerMoved += Drag;
        DragHandle.PointerReleased += (_, args) => { Drag(); EndDrag(); DragHandle.ReleasePointerCapture(args.Pointer); };
        DragHandle.PointerCanceled += (_, _) => EndDrag();
        DragHandle.PointerCaptureLost += (_, _) => EndDrag();
        Activated += (_, args) =>
        {
            if (!ExitOnHide && args.WindowActivationState == WindowActivationState.Deactivated && visible && !dragging && !confirmingRemoval) Hide();
        };
        Closed += (_, _) =>
        {
            visible = false;
            search?.Cancel();
            alignment.Dispose();
        };
    }

    internal void WarmUp()
    {
        appCatalog ??= Task.Run(LauncherSearch.LoadApps);
        Layout.Measure(new Windows.Foundation.Size(WidthDip, BarHeightDip));
    }

    internal void Toggle(DesktopAlignment.Point pointer)
    {
        if (visible) { Hide(); return; }
        Query.Text = "";
        browsing = false;
        scope = LauncherScope.All;
        ScopeName.Text = "All";
        requestedRows = 0;
        ResultBody.Visibility = Visibility.Collapsed;
        appCatalog ??= Task.Run(LauncherSearch.LoadApps);
        var (screen, work, dpi) = DesktopAlignment.DisplayAt(pointer);
        int width = Math.Min(work.Width, Pixels(WidthDip, dpi));
        int height = Math.Min(work.Height, Pixels(BarHeightDip, dpi));
        var position = positions.GetValueOrDefault(screen, new(screen.CenterX - width / 2, screen.CenterY - height / 2));
        visible = true;
        var target = new RectInt32(Math.Clamp(position.X, work.Left, work.Right - width),
            Math.Clamp(position.Y, work.Top, work.Bottom - height), width, height);
        if (!WindowBounds().Equals(target)) AppWindow.MoveAndResize(target);
        Activate();
        if (GetForegroundWindow() != hwnd && !SetForegroundWindow(hwnd))
        {
            uint foreground = GetWindowThreadProcessId(GetForegroundWindow(), 0);
            uint current = GetCurrentThreadId();
            if (foreground != 0 && foreground != current && AttachThreadInput(current, foreground, true))
            {
                try { SetForegroundWindow(hwnd); }
                finally { AttachThreadInput(current, foreground, false); }
            }
        }
        Query.Focus(FocusState.Programmatic);
    }

    internal void ShowFromCursor()
    {
        GetCursorPos(out var pointer);
        Toggle(pointer);
    }

    private void Hide()
    {
        visible = false;
        ShowWindow(hwnd, 0);
        EndDrag();
        search?.Cancel();
        if (ExitOnHide) Close();
    }

    private void SetScope(LauncherScope value)
    {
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
        string query = Query.Text.Trim();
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
        var calculation = commands ? LauncherSearch.Calculate(query) : null;
        if (calculation is not null)
        {
            Render([calculation], keepSelection: false, "");
            SetActivity("Calculator");
            return;
        }
        if (files && LauncherSearch.QualifiedPath(query) is { } path)
        {
            SetActivity("Checking path…");
            Render([], keepSelection: false, "", pending: true);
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
        }
        else if (commands)
            immediate.AddRange(LauncherSearch.Commands.Where(item => LauncherSearch.Rank(item.Name, query, words) < 3));

        string emptyText = query.Length == 0 ? "Type a file or folder name to search this PC." :
            files && !fileSearch ? "Enter at least two characters for files and folders." : "No matches";
        bool pending = true;
        void Show(bool keep = true)
        {
            var matches = immediate.Concat(appResults)
                .OrderBy(item => LauncherSearch.Rank(item.Name, query, words));
            var fileResults = indexed.Concat(scanned)
                .OrderBy(item => LauncherSearch.Rank(item.Name, query, words))
                .Take(LauncherSearch.FileLimit);
            Render(matches.Concat(fileResults).DistinctBy(item => item.Target, StringComparer.OrdinalIgnoreCase), keep, emptyText, pending);
        }
        SetActivity(fileSearch ? "Searching this PC…" : apps ? "Finding apps…" : "");
        Show(keep: false);
        token.ThrowIfCancellationRequested();

        async Task FindApps()
        {
            if (!apps) return;
            appCatalog ??= Task.Run(LauncherSearch.LoadApps);
            var installed = await appCatalog.WaitAsync(token);
            if (query.Length == 0 && selectedScope == LauncherScope.All && immediate.Count > 0) return;
            appResults = await Task.Run(() => installed
                .Select(item => (Item: item, Rank: LauncherSearch.Rank(item.Name, query, words)))
                .Where(match => match.Rank < 3).OrderBy(match => match.Rank).Take(query.Length == 0 ? 10 : 16)
                .Select(match => match.Item).ToArray(), token);
            token.ThrowIfCancellationRequested();
            Show();
        }

        async Task FindFiles()
        {
            if (!fileSearch) return;
            await Task.Delay(160, token);
            indexed = await Task.Run(() => LauncherSearch.Indexed(query, token), token);
            token.ThrowIfCancellationRequested();
            Show();

            var found = new HashSet<string>(indexed.Select(item => item.Target), StringComparer.OrdinalIgnoreCase);
            await scanSlot.WaitAsync(token);
            try
            {
                await Task.Run(() =>
                {
                    var batch = new List<LauncherResult>();
                    long lastPublish = 0;
                    void Publish()
                    {
                        if (batch.Count == 0 || token.IsCancellationRequested) return;
                        var items = batch.ToArray();
                        batch.Clear();
                        lastPublish = Stopwatch.GetTimestamp();
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (token.IsCancellationRequested) return;
                            scanned.AddRange(items);
                            Show();
                        });
                    }
                    LauncherSearch.Scan(query, token, item =>
                    {
                        if (!found.Add(item.Target)) return false;
                        batch.Add(item);
                        if (batch.Count >= 6 || lastPublish == 0 || Stopwatch.GetElapsedTime(lastPublish).TotalMilliseconds >= 65)
                            Publish();
                        return true;
                    });
                    Publish();
                }, token);
            }
            finally { scanSlot.Release(); }
        }

        await Task.WhenAll(FindApps(), FindFiles());
        token.ThrowIfCancellationRequested();
        pending = false;
        SetActivity(query.Length > 0 ? "" : selectedScope == LauncherScope.All ? "Type ? to search the web" : "");
        ResizeSurface(Math.Clamp(Results.Items.Count, 1, 6));
    }

    private void Render(IEnumerable<LauncherResult> results, bool keepSelection, string emptyText, bool pending = false)
    {
        if (!keepSelection) userSelectedResult = false;
        var selected = userSelectedResult ? Results.SelectedItem as LauncherResult : null;
        var items = results.ToArray();
        bool sameItems = Results.ItemsSource is LauncherResult[] previous && previous.SequenceEqual(items, ReferenceEqualityComparer.Instance);
        if (!sameItems || !keepSelection && Results.SelectedIndex > 0)
        {
            int index = selected is null ? -1 : Array.FindIndex(items, item => item.Target == selected.Target);
            rendering = true;
            try
            {
                if (!sameItems) Results.ItemsSource = items;
                Results.SelectedIndex = items.Length == 0 ? -1 : Math.Max(index, 0);
            }
            finally { rendering = false; }
            if (keepSelection && index > 0) Results.ScrollIntoView(items[index]);
            UpdateActions();
        }
        Empty.Text = emptyText;
        Empty.Visibility = items.Length == 0 && (activity.Length == 0 || !activity.EndsWith('…'))
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
        int rows = Math.Clamp(items.Length, 1, 6);
        ResizeSurface(pending ? Math.Max(rows, requestedRows) : rows);
    }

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
        var (_, work, dpi) = DesktopAlignment.DisplayAt(new(current.X + current.Width / 2, current.Y + current.Height / 2));
        int height = Math.Min(work.Height, Pixels(BarHeightDip + (rows > 0 ? FooterHeightDip + rows * RowHeightDip : 0), dpi));
        ResultBody.Visibility = visibility;
        var target = new RectInt32(current.X, Math.Clamp(current.Y, work.Top, work.Bottom - height), current.Width, height);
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
        Status.Text = activity.Length > 0 ? activity : total;
    }

    private void UpdateActions()
    {
        var item = Results.SelectedItem as LauncherResult;
        bool selected = item is not null;
        Open.IsEnabled = Actions.IsEnabled = selected;
        Open.Content = item?.Kind == LauncherKind.Calculation ? "Copy  ↵" : "Open  ↵";
        if (ReferenceEquals(actionItem, item)) return;
        actionItem = item;
        var menu = new MenuFlyout();
        if (item is not null)
        {
            Add(item.Kind == LauncherKind.Calculation ? "Copy Result" : "Open", () => Run(item));
            if (item.IsFile || item.Kind == LauncherKind.App && Path.IsPathFullyQualified(item.Target))
            {
                Add("Show in File Explorer", () => Reveal(item));
                Add("Copy Path   Ctrl+Shift+C", () => Copy(item.Target));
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
        void Add(string name, Action action)
        {
            var entry = new MenuFlyoutItem { Text = name };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    private void OnKey(object sender, KeyRoutedEventArgs args)
    {
        if (confirmingRemoval) return;
        bool control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        switch (args.Key)
        {
            case VirtualKey.Escape:
                Hide();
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
                }
                break;
            case VirtualKey.Enter when requestedRows > 0 && control && Results.SelectedItem is LauncherResult { IsFile: true } item:
                Reveal(item);
                break;
            case VirtualKey.Enter when requestedRows > 0 && Query.FocusState != FocusState.Unfocused:
                Run(Results.SelectedItem as LauncherResult);
                break;
            case VirtualKey.C when control && shift && Results.SelectedItem is LauncherResult file &&
                (file.IsFile || file.Kind == LauncherKind.App && Path.IsPathFullyQualified(file.Target)):
                Copy(file.Target);
                break;
            case VirtualKey.F5:
                appCatalog = null;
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
            if (visible) ResizeSurface(Math.Clamp(Results.Items.Count, 1, 6));
        }
    }

    private void Run(LauncherResult? item)
    {
        if (item is null) return;
        if (item.Kind == LauncherKind.Calculation)
        {
            Copy(item.Target);
            return;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(item.Target) { UseShellExecute = true });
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
            var point = new DesktopAlignment.Point(position.X, position.Y);
            var display = DesktopAlignment.DisplayAt(new(position.X + size.Width / 2, position.Y + size.Height / 2));
            positions[display.Bounds] = point;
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
