using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Midna;

internal abstract class Overlay : Window
{
    protected Overlay(string title, bool transparent)
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = transparent;
        Background = transparent ? Brushes.Transparent : Theme.Surface;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = Theme.UiFont;
        SourceInitialized += (_, _) => Native.MakeToolWindow(Native.Handle(this));
    }

    internal void Place(Native.Rect area)
    {
        if (Native.Handle(this) == 0) new WindowInteropHelper(this).EnsureHandle();
        if (!Native.GetWindowRect(Native.Handle(this), out var current) || current != area) Native.Place(Native.Handle(this), area);
    }
}

internal sealed class MenuBar : Overlay
{
    internal const int HeightDip = 34;
    internal const int CompactHeightDip = 28;
    internal const string BarForeground = "Midna.MenuBarForeground";
    private const string BarSelection = "Midna.MenuBarSelection";
    private readonly StackPanel menus = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel tray = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel hiddenTray = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer trayViewport;
    private readonly ScrollViewer hiddenTrayViewport;
    private readonly ClockPill clock = new();
    private readonly TextBlock batteryText = BarLabel("", 12, true);
    private readonly MenuBarIcon batteryGlyph;
    private readonly MenuBarIcon networkGlyph = BarSymbol("\uE774", 15);
    private readonly DesktopApps apps;
    private readonly Preferences preferences;
    private readonly Action save;
    private readonly Grid root;
    private readonly DockPanel left = new() { LastChildFill = true, ClipToBounds = true };
    private readonly StackPanel right = new() { Orientation = Orientation.Horizontal };
    private bool contrastPending, closed;
    private readonly Button start;
    private readonly Button center;
    private readonly SolidColorBrush privacyFill = new(Color.FromArgb(1, 0, 0, 0));
    private DesktopPrivacy privacy;
    private bool privacyDark;
    private string networkDescription = "";
    private readonly Button time;
    private readonly Button battery;
    private readonly Button overflow;
    private readonly Button search;
    private readonly Button capture;
    private CaptureSource[] liveCaptures = [];
    internal event Action<CaptureSource>? CaptureSelected;
    private readonly Action<MenuBar, Guid?> openRupee;
    private readonly Grid rupeeControl = new();
    private readonly StackPanel rupeeDots = new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    private (Guid Id, ErrandStatus Status, bool Selected)[] shownRupeeDots = [];
    private int startIcon = -1;
    private readonly Button rupee;
    private readonly Path rupeeGlyph;
    private readonly TranslateTransform rupeeShine = new(-1, 0);
    private readonly ScaleTransform rupeePulse = new(1, 1);
    private readonly Action exit;
    private readonly Action<string?> openSettings;
    private readonly Action restart;
    private readonly Func<IReadOnlyList<MenuEntry>> parsecMenu;
    private readonly Func<IReadOnlyList<DesktopWindow>> windowSnapshot;
    private readonly Func<bool> restartPending;
    private readonly Dictionary<Button, Action> menuOpeners = new();
    private readonly List<AppTab> appTabs = [];
    private (DesktopWindow? App, IReadOnlyList<MenuEntry> Items)? pendingApp;
    private Button? hoverTab;
    private long hoverSince;

    private sealed class AppTab(Button button, string title, bool appName)
    {
        internal Button Button { get; } = button;
        internal string Title { get; } = title;
        internal bool IsAppName { get; } = appName;
        internal DesktopWindow? App { get; set; }
        internal MenuEntry? Entry { get; set; }
    }
    private ContextMenu? activeMenu;
    private Button? activeAnchor;
    private Native.Point lastMenuPointer;
    private int menuRequest;
    private Cursor? previousMenuCursor;
    private bool cursorOverMenuTab;
    private Action? stopWatchingLoad;
    private CancellationTokenSource? menuLoad;
    private readonly DispatcherTimer menuPointer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly NotificationFeed? notifications;
    private BarPanel? panel;
    private BarPanelKind panelKind;
    private bool trayExpanded;
    private bool trayDragging;
    private readonly DispatcherTimer trayIdle = new() { Interval = TimeSpan.FromSeconds(5) };
    private IReadOnlyList<TrayIcon> availableTrayIcons = [];
    private string traySignature = "", hiddenTraySignature = "";

    internal Native.Display Display { get; set; }
    private int ControlRowHeight => (preferences.CompactMenuBar ? CompactHeightDip : HeightDip) - 4;

    internal MenuBar(Native.Display display, DesktopApps apps, Preferences preferences, Action save, Action exit,
        Action<string?> openSettings, Action restart, Action<MenuBar, Guid?> openRupee,
        Func<IReadOnlyList<MenuEntry>> parsecMenu,
        Func<IReadOnlyList<DesktopWindow>> windowSnapshot, Func<bool> restartPending, NotificationFeed? notifications) : base("Midna menu bar", true)
    {
        Display = display;
        this.apps = apps;
        this.preferences = preferences;
        this.save = save;
        this.exit = exit;
        this.openSettings = openSettings;
        this.restart = restart;
        this.parsecMenu = parsecMenu;
        this.windowSnapshot = windowSnapshot;
        this.restartPending = restartPending;
        this.notifications = notifications;
        this.openRupee = openRupee;
        menuPointer.Tick += (_, _) =>
        {
            if (menuLoad is not null && (Native.GetAsyncKeyState(0x1B) & 0x8000) != 0) CloseBarMenu();
            else if (Native.GetCursorPos(out var point)) FollowMenuPointer(point);
        };
        root = new Grid { Margin = new Thickness(5, 0, 5, 0), Height = ControlRowHeight,
            VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        SetBarPalette(left, Brushes.White);
        SetBarPalette(right, Brushes.White);
        start = BarButton("", "Midna menu");
        UpdateStartIcon();
        start.Padding = new Thickness(11, 0, 11, 0);
        start.Margin = new Thickness(0, 2, 4, 2);
        Theme.Tip(start, "Midna menu", PlacementMode.Bottom, 8);
        start.Click += (_, _) => ToggleLauncher();
        left.Children.Add(start);
        left.Children.Add(menus);
        root.Children.Add(left);

        hiddenTrayViewport = TrayViewport(hiddenTray);
        trayViewport = TrayViewport(tray);
        overflow = IconButton("\uE76B", "Show hidden tray icons", 12);
        overflow.Focusable = true;
        overflow.Click += (_, _) =>
        {
            trayExpanded = !trayExpanded;
            UpdateTray(availableTrayIcons);
            ResetTrayIdle();
        };
        overflow.PreviewMouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            ShowTrayEditor(overflow);
        };
        trayIdle.Tick += (_, _) =>
        {
            if (trayDragging || activeAnchor == overflow || activeAnchor?.Tag is TrayIcon ||
                (Native.GetAsyncKeyState(1) & 0x8000) != 0) return;
            trayIdle.Stop();
            trayExpanded = false;
            UpdateTray(availableTrayIcons);
        };
        foreach (var item in new FrameworkElement[] { overflow, trayViewport, hiddenTrayViewport })
            item.PreviewMouseMove += (_, _) => ResetTrayIdle();
        Closed += (_, _) => trayIdle.Stop();
        right.Children.Add(hiddenTrayViewport);
        right.Children.Add(overflow);
        right.Children.Add(trayViewport);
        UpdateTray([]);

        batteryGlyph = BarSymbol("\uE83F", 15);
        batteryText.Margin = new Thickness(0, 0, 6, 0);
        var batteryRow = new StackPanel { Orientation = Orientation.Horizontal };
        batteryRow.Children.Add(batteryText);
        batteryRow.Children.Add(batteryGlyph);
        battery = BarButton(batteryRow, "Battery");
        battery.Click += (_, _) => DesktopApps.Launch("ms-settings:batterysaver");
        battery.Visibility = Visibility.Collapsed;
        right.Children.Add(battery);

        capture = IconButton("\uE7FC", "Capture sources", 15);
        capture.Visibility = Visibility.Collapsed;
        capture.Click += (_, _) => OpenCaptureShortcut();
        right.Children.Add(capture);

        search = IconButton("\uE721", "Search", 15);
        search.Click += (_, _) => SystemActions.Search();
        right.Children.Add(search);

        const double rupeeSize = 17;
        var gem = new Grid
        {
            Width = rupeeSize, Height = rupeeSize, RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = rupeePulse
        };
        rupeeGlyph = Icons.Brand(BrandGlyphs.Rupee, rupeeSize, Brushes.White);
        rupeeGlyph.Effect = Theme.TextShadow();
        gem.Children.Add(rupeeGlyph);
        var sheen = new LinearGradientBrush
        {
            StartPoint = new Point(0, .78), EndPoint = new Point(1, .22), RelativeTransform = rupeeShine,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 255, 255, 255), .24),
                new GradientStop(Colors.White, .5),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), .76)
            }
        };
        gem.Children.Add(Icons.Brand(BrandGlyphs.Rupee, rupeeSize, sheen));
        rupee = BarButton(gem, "Rupee");
        rupee.Padding = new Thickness(9, 0, 9, 0);
        Theme.Tip(rupee, "Rupee", PlacementMode.Bottom, 8);
        rupee.Click += (_, _) => openRupee(this, null);
        rupeeControl.Children.Add(rupee);
        rupeeControl.Children.Add(rupeeDots);
        right.Children.Add(rupeeControl);
        UpdateFeatureButtons();

        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(networkGlyph);
        var volume = BarSymbol("\uE767", 15);
        volume.Margin = new Thickness(8, 0, 0, 0);
        controls.Children.Add(volume);
        center = BarButton(controls, "Control Center");
        center.Background = privacyFill;
        Theme.Tip(center, "Control Center", PlacementMode.Bottom, 8);
        UpdateNetwork(DesktopNetwork.Offline);
        center.Click += (_, _) => TogglePanel(BarPanelKind.ControlCenter);
        center.PreviewMouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            OpenControlMenu();
        };
        right.Children.Add(center);
        time = BarButton(clock, "Clock and notifications");
        time.Padding = new Thickness(0);
        time.Margin = new Thickness(5, 2, 1, 2);
        time.VerticalContentAlignment = VerticalAlignment.Stretch;
        time.Click += (_, _) => TogglePanel(BarPanelKind.Notifications);
        if (notifications is not null) notifications.Changed += ShowUnread;
        right.Children.Add(time);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;
        left.SizeChanged += (_, _) => RefreshContrast();
        right.SizeChanged += (_, _) => RefreshContrast();
        LocationChanged += (_, _) => RefreshContrast();
        IsVisibleChanged += (_, _) => RefreshContrast();
        Wallpaper.Changed += RefreshContrast;
        Closed += (_, _) =>
        {
            closed = true;
            Wallpaper.Changed -= RefreshContrast;
            if (notifications is not null) notifications.Changed -= ShowUnread;
            panel?.Close();
            CloseBarMenu(applyPending: false);
        };
        UpdateApp(null, []);
        UpdateTime();
    }

    internal bool LauncherOpen => activeAnchor == start && activeMenu?.IsOpen == true;

    internal void AlignWithWindows(double left, double right)
    {
        bool widthChanged = root.Margin.Left != left || root.Margin.Right != right;
        root.Margin = new Thickness(left, 0, right, 0);
        root.Height = ControlRowHeight;
        if (widthChanged)
        {
            UpdateTray(availableTrayIcons);
            RefreshContrast();
        }
    }

    internal void RefreshContrast()
    {
        if (closed || !IsVisible || contrastPending) return;
        contrastPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            contrastPending = false;
            if (closed || !IsVisible) return;
            Brush? forced = preferences.MenuBarTextColor switch
            {
                1 => Brushes.White,
                2 => Brushes.Black,
                _ => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : null
            };
            if (forced is not null)
            {
                SetBarPalette(left, forced);
                SetBarPalette(right, forced);
                return;
            }

            if (PopupDismissal.ElementBounds(left) is { } leftBounds &&
                PopupDismissal.ElementBounds(menus.Children.OfType<Button>().LastOrDefault() ?? start) is { } last)
                Apply(left, leftBounds with { Right = Math.Min(leftBounds.Right, last.Right) });
            if (PopupDismissal.ElementBounds(right) is { } rightBounds) Apply(right, rightBounds);
        }));

        void Apply(FrameworkElement area, Native.Rect bounds)
        {
            var display = Display.Bounds;
            bounds = new Native.Rect(Math.Max(bounds.Left, display.Left), Math.Max(bounds.Top, display.Top),
                Math.Min(bounds.Right, display.Right), Math.Min(bounds.Bottom, display.Bottom));
            if (bounds.Width > 0 && bounds.Height > 0)
                SetBarPalette(area, Wallpaper.PreferBlackText(bounds, display) ? Brushes.Black : Brushes.White);
        }
    }

    private static void SetBarPalette(FrameworkElement region, Brush foreground)
    {
        if (ReferenceEquals(region.Resources[BarForeground], foreground)) return;
        region.Resources[BarForeground] = foreground;
        Color color = foreground is SolidColorBrush solid ? solid.Color : Colors.White;
        // The pill that covers the clock takes the bar's color, and its text the opposite one.
        region.Resources[ClockPill.Fill] = foreground;
        region.Resources[ClockPill.Ink] = Theme.Brush(color.R + color.G + color.B > 382 ? "#16181D" : "#FFFFFF");
        region.Resources[BarSelection] = Theme.Brush(Color.FromArgb(57, color.R, color.G, color.B).ToString());
    }

    /// <summary>Opens Midna's Control Center or notifications under its button, or closes it.</summary>
    internal void TogglePanel(BarPanelKind kind)
    {
        if (!IsVisible) return;
        var open = panel is { IsOpen: true } or { JustLostFocus: true } ? panelKind : (BarPanelKind?)null;
        panel?.Dismiss(restoreFocus: open == kind);
        if (open == kind) return;
        CloseBarMenu();
        BarPanel next = kind == BarPanelKind.ControlCenter ? new ControlCenter(preferences, save) : new NotificationsPanel(notifications);
        (panel, panelKind) = (next, kind);
        var button = kind == BarPanelKind.ControlCenter ? center : time;
        if (button.ToolTip is ToolTip tip) tip.IsOpen = false;
        next.Present(FlyoutAnchor.Under(button, Display));
    }

    internal void ShowFeedback(FeedbackNote note) => clock.Show(note);

    private void ShowUnread() => clock.Unread = notifications?.Unread == true;

    internal void ToggleLauncher()
    {
        if (!IsVisible) return;
        if (activeAnchor == start) { CloseBarMenu(); return; }
        long timing = ResponsivenessTrace.Log.Begin();
        int request = BeginMenu(start);
        var menu = Theme.Menu(start, true, toggleAnchor: true);
        Theme.Add(menu, new MenuEntry("About this PC", () => DesktopApps.Launch("ms-settings:about"), Glyph: "\uE7F8"));
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("System Settings…", () => DesktopApps.Launch("ms-settings:"), Glyph: "\uE713", Shortcut: "Win+I"));
        Theme.Add(menu, new MenuEntry("Microsoft Store", () => DesktopApps.Launch("ms-windows-store:"), Glyph: "\uE719"));
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Recent Items", Loader: new MenuLoader(_ => SystemActions.RecentItems()), Glyph: "\uE81C"));
        Theme.Add(menu, new MenuEntry("Edit tray items…", () => Dispatcher.BeginInvoke(() => ShowTrayEditor(overflow)), Glyph: "\uE115"));
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Files", () => DesktopApps.Launch("explorer.exe"), Glyph: "\uE8B7", Shortcut: "Win+E"));
        if (preferences.SearchEnabled)
            Theme.Add(menu, new MenuEntry("Search", SystemActions.Search, Glyph: "\uE721", Shortcut: SystemActions.SearchShortcut));
        if (preferences.RupeeEnabled)
            Theme.Add(menu, new MenuEntry("Rupee", () => Dispatcher.BeginInvoke(() => openRupee(this, null)), Glyph: "\uE734"));
        Theme.Add(menu, new MenuEntry("Task View", () => Native.WindowsShortcut(0x09), Glyph: "\uE7C4", Shortcut: "Win+Tab"));
        Theme.Add(menu, new MenuEntry("Windows Start", async () => await ShellFlyouts.OpenStart(FlyoutAnchor.Under(start, Display, center: false)), Glyph: "\uE8A7"));
        Theme.Add(menu, MenuEntry.Separator);
        var windows = windowSnapshot();
        Theme.Add(menu, new MenuEntry("Force Quit", Loader: new MenuLoader(_ => SystemActions.ForceQuit(apps, windows)), Glyph: "\uE7BA"));
        Theme.Add(menu, new MenuEntry("Task Manager", () => DesktopApps.Launch("taskmgr.exe"), Glyph: "\uE9D9", Shortcut: "Ctrl+Shift+Esc"));
        var overlayShortcut = OverlayShortcutChoice.Resolve(preferences.PerformanceOverlayHotkey);
        Theme.Add(menu, new MenuEntry("Performance Overlay", () =>
        {
            preferences.PerformanceOverlay = !preferences.PerformanceOverlay;
            save();
        }, Glyph: preferences.PerformanceOverlay ? "\uE73E" : "\uE9D2", Shortcut: overlayShortcut.Key == 0 ? null : overlayShortcut.Name));
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Sleep", SystemActions.Sleep, Glyph: "\uE708"));
        Theme.Add(menu, new MenuEntry("Restart…", SystemActions.Restart, Glyph: "\uE777"));
        Theme.Add(menu, new MenuEntry("Shut Down…", SystemActions.ShutDown, Glyph: "\uE7E8"));
        if (restartPending())
        {
            Theme.Add(menu, new MenuEntry("Update and Restart", () => UpdatePower.Confirm(true), Glyph: "\uE777"));
            Theme.Add(menu, new MenuEntry("Update and Shut Down", () => UpdatePower.Confirm(false), Glyph: "\uE7E8"));
        }
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Lock Screen", SystemActions.Lock, Glyph: "\uE72E", Shortcut: SystemActions.LockScreen is null || SystemActions.OwnsWinL ? "Win+L" : null));
        Theme.Add(menu, new MenuEntry("Sign Out…", SystemActions.SignOut, Glyph: "\uF3B1"));
        Theme.Add(menu, MenuEntry.Separator);
        foreach (var entry in MidnaMenu()) Theme.Add(menu, entry);
        menu.Opened += (_, _) => menu.Focus();
        ResponsivenessTrace.Log.OnMenuRender(menu, "Start menu", timing);
        PresentMenu(request, menu);
    }

    internal void HideForFullscreen()
    {
        CloseBarMenu();
        panel?.Close();
        trayExpanded = false;
        ResetTrayIdle();
        UpdateTray(availableTrayIcons);
        Hide();
    }

    private int BeginMenu(Button button)
    {
        CloseBarMenu(applyPending: false);
        activeAnchor = button;
        button.SetResourceReference(Button.BackgroundProperty, BarSelection);
        if (button.ToolTip is ToolTip tip) tip.IsOpen = false;
        Native.GetCursorPos(out lastMenuPointer);
        menuPointer.Start();
        return menuRequest;
    }

    private void PresentMenu(int request, ContextMenu menu)
    {
        if (request != menuRequest) return;
        stopWatchingLoad?.Invoke();
        stopWatchingLoad = null;
        activeMenu = menu;
        menu.Closed += (_, _) => { if (activeMenu == menu) CloseBarMenu(); };
        menu.IsOpen = true;
    }

    private void CloseBarMenu() => CloseBarMenu(applyPending: true);

    private void CloseBarMenu(bool applyPending)
    {
        menuRequest++;
        menuPointer.Stop();
        hoverTab = null;
        menuLoad?.Cancel();
        menuLoad = null;
        SetMenuCursor(false);
        stopWatchingLoad?.Invoke();
        stopWatchingLoad = null;
        if (activeAnchor is { } anchor) anchor.Background = Theme.Brush("#01000000");
        activeAnchor = null;
        var menu = activeMenu;
        activeMenu = null;
        if (menu is not null) menu.IsOpen = false;
        if (applyPending && pendingApp is { } pending)
        {
            pendingApp = null;
            UpdateApp(pending.App, pending.Items);
        }
    }

    private void FollowMenuPointer(Native.Point point)
    {
        // WPF captures the pointer while a context menu is open, so the bar cannot rely on MouseEnter.
        if (activeAnchor is null) return;
        bool moved = point != lastMenuPointer;
        if (!moved && hoverTab is null) return;
        lastMenuPointer = point;
        foreach (var (button, open) in menuOpeners)
        {
            if (PopupDismissal.ElementBounds(button) is not { } bounds) continue;
            if (point.X < bounds.Left || point.X >= bounds.Right || point.Y < bounds.Top || point.Y >= bounds.Bottom) continue;
            if (button == activeAnchor) hoverTab = null;
            else if (hoverTab != button)
            {
                hoverTab = button;
                hoverSince = Environment.TickCount64;
            }
            else if (Environment.TickCount64 - hoverSince >= 150) open();
            if (activeAnchor is not null)
            {
                SetMenuCursor(true);
                Native.ShowArrowCursor();
            }
            return;
        }
        hoverTab = null;
        SetMenuCursor(false);
    }

    private void SetMenuCursor(bool overTab)
    {
        if (cursorOverMenuTab == overTab) return;
        cursorOverMenuTab = overTab;
        if (overTab)
        {
            previousMenuCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Arrow;
        }
        else if (Mouse.OverrideCursor == Cursors.Arrow)
        {
            Mouse.OverrideCursor = previousMenuCursor;
            previousMenuCursor = null;
        }
        Mouse.UpdateCursor();
    }

    private void ShowTrayEditor(Button anchor)
    {
        int request = BeginMenu(anchor);
        var menu = Theme.Menu(anchor, true, toggleAnchor: true);
        Theme.Add(menu, new MenuEntry("Compact menu bar", ToggleCompactMenuBar,
            Glyph: preferences.CompactMenuBar ? "\uE73E" : ""));
        Theme.Add(menu, new MenuEntry("Hide new tray icons by default", ToggleHideNewTrayItems,
            Glyph: preferences.HideNewTrayItems ? "" : ""));
        Theme.Add(menu, new MenuEntry("Hide all tray icons", HideAllTrayIcons, Glyph: ""));
        Theme.Add(menu, MenuEntry.Separator);
        foreach (var icon in availableTrayIcons.DistinctBy(icon => icon.Identity, StringComparer.OrdinalIgnoreCase))
        {
            bool visible = !TrayItemHidden(icon);
            Theme.Add(menu, new MenuEntry(icon.Name, () => MoveTrayIcon(icon, visible), Glyph: visible ? "\uE73E" : "", Image: visible ? null : icon.Image));
        }
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Windows tray overflow…", async () => await Tray.OpenOverflow(FlyoutAnchor.Under(overflow, Display)), Glyph: "\uE712"));
        PresentMenu(request, menu);
    }

    private void MoveTrayIcon(TrayIcon icon, bool hide)
    {
        if (!SetTrayHidden(icon, hide)) return;
        UpdateTray(availableTrayIcons);
        ResetTrayIdle();
        save();
    }

    private bool SetTrayHidden(TrayIcon icon, bool hide)
    {
        if (TrayItemHidden(icon) == hide) return false;
        preferences.HiddenTrayItems.RemoveAll(Matches);
        preferences.VisibleTrayItems.RemoveAll(Matches);
        (hide ? preferences.HiddenTrayItems : preferences.VisibleTrayItems).Add(icon.Identity);
        return true;

        bool Matches(string value) => value.Equals(icon.Identity, StringComparison.OrdinalIgnoreCase) || value.Equals(icon.Name, StringComparison.OrdinalIgnoreCase);
    }

    private void ResetTrayIdle()
    {
        trayIdle.Stop();
        if (trayExpanded && !trayDragging) trayIdle.Start();
    }

    private void AttachTrayDrag(Button button)
    {
        PointerDrag.Attach(button, () => (FrameworkElement)button.Content, () =>
        {
            CloseBarMenu();
            if (!trayExpanded)
            {
                trayExpanded = true;
                UpdateTray(availableTrayIcons);
                UpdateLayout();
            }
            trayDragging = true;
            trayIdle.Stop();
        }, point => MoveTrayPlaceholder(button, point), (point, commit) =>
        {
            traySignature = TraySignature(tray);
            hiddenTraySignature = TraySignature(hiddenTray);
            trayDragging = false;
            if (commit && TrayDropArea(point) && button.Tag is TrayIcon item)
            {
                SetTrayHidden(item, button.Parent == hiddenTray);
                var order = hiddenTray.Children.OfType<Button>().Concat(tray.Children.OfType<Button>())
                    .Select(child => ((TrayIcon)child.Tag).Identity).ToArray();
                preferences.TrayOrder = order.Concat(preferences.TrayOrder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                save();
            }
            UpdateTray(availableTrayIcons);
            ResetTrayIdle();
        });
    }

    private static string TraySignature(StackPanel segment) =>
        string.Join('\u001f', segment.Children.OfType<Button>().Select(button => ((TrayIcon)button.Tag).Identity));

    private bool TrayDropArea(Native.Point point)
    {
        if (PopupDismissal.ElementBounds(overflow) is not { } arrow) return false;
        var hidden = PopupDismissal.ElementBounds(hiddenTrayViewport);
        var visible = PopupDismissal.ElementBounds(trayViewport);
        return point.Y >= arrow.Top - 6 && point.Y <= arrow.Bottom + 6 &&
            point.X >= (hidden?.Left ?? arrow.Left) - 36 && point.X <= (visible?.Right ?? arrow.Right) + 20;
    }

    private void MoveTrayPlaceholder(Button button, Native.Point point)
    {
        if (!TrayDropArea(point) || button.Parent is not StackPanel source ||
            PopupDismissal.ElementBounds(overflow) is not { } arrow) return;
        var target = point.X < (arrow.Left + arrow.Right) / 2 ? hiddenTray : tray;
        var viewport = target == hiddenTray ? hiddenTrayViewport : trayViewport;
        if (PopupDismissal.ElementBounds(viewport) is { } bounds && viewport.ScrollableWidth > 0)
        {
            if (point.X < bounds.Left + 12) viewport.LineLeft();
            else if (point.X > bounds.Right - 12) viewport.LineRight();
        }
        int index = target.Children.OfType<Button>().Where(peer => peer != button).TakeWhile(peer =>
        {
            var slot = LayoutInformation.GetLayoutSlot(peer);
            return point.X >= target.PointToScreen(new Point(slot.Left + slot.Width / 2, 0)).X;
        }).Count();
        if (source == target && target.Children.IndexOf(button) == index) return;
        var positions = hiddenTray.Children.OfType<Button>().Concat(tray.Children.OfType<Button>())
            .Where(peer => peer != button).ToDictionary(peer => peer, peer => peer.PointToScreen(new Point()).X);
        source.Children.Remove(button);
        target.Children.Insert(index, button);
        SizeTray(tray.Children.Count, hiddenTray.Children.Count);
        UpdateLayout();
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        foreach (var (peer, previous) in positions)
        {
            if (peer.RenderTransform is not TranslateTransform shift)
                peer.RenderTransform = shift = new TranslateTransform();
            double layoutX = peer.PointToScreen(new Point()).X - shift.X * dpi;
            double delta = (previous - layoutX) / dpi;
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = delta;
            PointerDrag.Animate(shift, 0);
        }
    }

    internal void UpdateTime()
    {
        var now = DateTime.Now;
        clock.Time = now.ToString("ddd d MMM", CultureInfo.CurrentCulture) + "   " + now.ToString("t", CultureInfo.CurrentCulture);
        time.ToolTip = now.ToString("D", CultureInfo.CurrentCulture);
        UpdateBattery();
    }

    internal void UpdateNetwork(DesktopNetwork network)
    {
        var (glyph, description) = network switch
        {
            DesktopNetwork.Ethernet => ("\uE839", "Ethernet"),
            DesktopNetwork.Wifi => ("\uE701", "Wi-Fi"),
            DesktopNetwork.Cellular => ("\uEC05", "Cellular"),
            DesktopNetwork.Other => ("\uEDA3", "Connected"),
            _ => ("\uE774", "No internet")
        };
        networkGlyph.Glyph = glyph;
        networkDescription = description;
        UpdateControlCenterLabel();
    }

    internal void UpdatePrivacy(DesktopPrivacy value)
    {
        bool dark = Theme.IsDark;
        if (privacy == value && privacyDark == dark) return;
        privacy = value;
        privacyDark = dark;
        bool active = value.ScreenSharing || value.Camera || value.Microphone;
        Color target = value switch
        {
            { ScreenSharing: true } => Icons.Color(dark ? "#DB34F2" : "#CB30E0"),
            { Camera: true } => Icons.Color(dark ? "#30D158" : "#34C759"),
            { Microphone: true } => Icons.Color(dark ? "#FF9230" : "#FF8D28"),
            _ => Color.FromArgb(1, 0, 0, 0) // Keep the visually transparent pill hit-testable.
        };
        if (active) center.Resources[BarForeground] = Brushes.White;
        Color from = privacyFill.Color;
        privacyFill.Color = target;
        if (Motion.Enabled && from != target)
        {
            // Fade the alpha while keeping the active hue through entry and exit.
            var animation = new ColorAnimation(
                from.A <= 1 ? Color.FromArgb(1, target.R, target.G, target.B) : from,
                target.A <= 1 ? Color.FromArgb(1, from.R, from.G, from.B) : target,
                TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            if (!active) animation.Completed += (_, _) =>
            {
                if (privacy == default) center.Resources.Remove(BarForeground);
            };
            privacyFill.BeginAnimation(SolidColorBrush.ColorProperty, animation);
        }
        else
        {
            privacyFill.BeginAnimation(SolidColorBrush.ColorProperty, null);
            if (!active) center.Resources.Remove(BarForeground);
        }
        UpdateControlCenterLabel();
    }

    private void UpdateControlCenterLabel()
    {
        string label = $"Control Center · {networkDescription}";
        if (privacy.ScreenSharingApps is { } sharing) label += ActivityLabel("Screen sharing", sharing);
        if (privacy.CameraApps is { } camera) label += ActivityLabel("Camera in use", camera);
        if (privacy.MicrophoneApps is { } microphone) label += ActivityLabel("Microphone in use", microphone);
        AutomationProperties.SetName(center, label);
        if (center.ToolTip is ToolTip tip) tip.Content = label;

        static string ActivityLabel(string activity, string apps) =>
            apps.Length > 0 ? $" · {activity} by {apps}" : $" · {activity}";
    }

    private void UpdateBattery()
    {
        var status = System.Windows.Forms.SystemInformation.PowerStatus;
        if (status.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) ||
            status.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown || status.BatteryLifePercent > 1)
        {
            battery.Visibility = Visibility.Collapsed;
            return;
        }
        int percent = (int)Math.Round(status.BatteryLifePercent * 100);
        bool charging = status.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        batteryText.Text = percent.ToString(CultureInfo.CurrentCulture) + "%";
        // Segoe Fluent battery glyphs run from empty (E850) to nine tenths (E859), then full (E83F); charging adds 0xA.
        int level = Math.Clamp(percent / 10, 0, 10);
        batteryGlyph.Glyph = charging ? ((char)(level >= 10 ? 0xE83E : 0xE85A + level)).ToString() : ((char)(level >= 10 ? 0xE83F : 0xE850 + level)).ToString();
        battery.ToolTip = charging ? $"Battery {percent}% · charging" : $"Battery {percent}%";
        battery.Visibility = Visibility.Visible;
    }

    internal void UpdateApp(DesktopWindow? app, IReadOnlyList<MenuEntry> items)
    {
        if (activeAnchor is not null)
        {
            pendingApp = (app, items);
            return;
        }

        bool isMidna = AppMenus.IsMidnaSettings(app);
        string appName = isMidna ? "Midna" : app?.Name ?? "Desktop";
        if (app is null) items = DesktopMenus();
        else if (isMidna)
            items =
            [
                new("View", Children:
                [
                    new("Compact menu bar", ToggleCompactMenuBar, Glyph: preferences.CompactMenuBar ? "\uE73E" : ""),
                    new("Edit tray items…", () => Dispatcher.BeginInvoke(() => ShowTrayEditor(overflow)), Glyph: "\uE115")
                ]),
                new("Window", Children: AppMenus.WindowMenu(app))
            ];
        var oldTabs = appTabs.ToList();
        appTabs.Clear();
        menuOpeners.Clear();
        menuOpeners.Add(start, ToggleLauncher);
        AddTab(appName, null);
        foreach (var entry in items.Where(item => item.Enabled && item.Label.Length != 0).Take(10))
            AddTab(MenuAppearance.Capitalize(entry.Label), entry);

        foreach (var tab in oldTabs) menus.Children.Remove(tab.Button);
        for (int index = 0; index < appTabs.Count; index++)
        {
            var button = appTabs[index].Button;
            if (index < menus.Children.Count && menus.Children[index] == button) continue;
            menus.Children.Remove(button);
            menus.Children.Insert(index, button);
        }
        RefreshContrast();

        void AddTab(string title, MenuEntry? entry)
        {
            bool isAppName = entry is null;
            var tab = oldTabs.FirstOrDefault(tab => tab.IsAppName == isAppName && tab.Title == title);
            if (tab is null)
            {
                var label = BarLabel(title, 13, isAppName);
                var button = BarButton(label, title);
                if (isAppName)
                {
                    label.MaxWidth = 170;
                    button.Padding = new Thickness(10, 0, 10, 0);
                    button.Margin = new Thickness(0, 2, 2, 2);
                }
                tab = new AppTab(button, title, isAppName);
                button.Click += (_, _) => OpenAppTab(tab, clicked: true);
            }
            else oldTabs.Remove(tab);
            tab.App = app;
            tab.Entry = entry;
            appTabs.Add(tab);
            if (entry is null || entry.Loader is not null || entry.Children is { Count: > 0 })
                menuOpeners.Add(tab.Button, () => OpenAppTab(tab, clicked: false));
        }
    }

    private async void OpenAppTab(AppTab tab, bool clicked)
    {
        var button = tab.Button;
        if (activeAnchor == button) { CloseBarMenu(); return; }
        var entry = tab.Entry;
        if (entry is not null && entry.Loader is null && entry.Children is not { Count: > 0 })
        {
            CloseBarMenu();
            entry.Action?.Invoke();
            return;
        }

        long timing = ResponsivenessTrace.Log.Begin();
        int request = BeginMenu(button);
        var children = entry is null ? AppMenu(tab.App) : entry.Children ?? entry.Loader?.Cached;
        if (children is null && entry?.Loader is { } loader)
        {
            using var cancellation = new CancellationTokenSource();
            menuLoad = cancellation;
            stopWatchingLoad = PopupDismissal.Watch(() => null, () => PopupDismissal.ElementBounds(button), CloseBarMenu);
            try { children = await Task.Run(() => loader.Load(cancellation.Token)); }
            catch (Exception error) when (AppMenus.Unavailable(error))
            {
                if (request == menuRequest) CloseBarMenu();
                return;
            }
            finally { if (menuLoad == cancellation) menuLoad = null; }
        }
        if (!IsVisible || request != menuRequest) return;
        if (children is not { Count: > 0 })
        {
            if (!clicked) { CloseBarMenu(); return; }
            children = [new MenuEntry("No commands available", Enabled: false, Glyph: "")];
        }
        var menu = Theme.Menu(button, true, toggleAnchor: true);
        foreach (var child in children) Theme.Add(menu, child);
        ResponsivenessTrace.Log.OnMenuRender(menu, "App menu", timing);
        PresentMenu(request, menu);
    }

    /// <summary>The bold application menu: the counterpart of the app name menu on macOS.</summary>
    private IReadOnlyList<MenuEntry> AppMenu(DesktopWindow? app)
    {
        if (AppMenus.IsMidnaSettings(app)) return MidnaMenu();
        if (app?.AppKey is ParsecApp.Key or StreamViewer.Key) return parsecMenu();
        if (app is null)
            return
            [
                new("Show Desktop", () => Native.WindowsShortcut(0x44), Glyph: "\uE8FC", Shortcut: "Win+D"),
                new("Personalize…", () => DesktopApps.Launch("ms-settings:personalization-background"), Glyph: "\uE771"),
                new("Display Settings…", () => DesktopApps.Launch("ms-settings:display"), Glyph: "\uE7F4"),
                MenuEntry.Separator,
                new("Empty Recycle Bin…", () => RecycleBin.Empty(this), Glyph: "\uE74D")
            ];
        var snapshot = windowSnapshot();
        var windows = snapshot.Where(window => window.AppKey == app.AppKey).ToArray();
        var others = snapshot.Where(window => window.AppKey != app.AppKey).ToArray();
        var entries = new List<MenuEntry>();
        if (app.Executable is { } path)
            entries.Add(new MenuEntry($"Show {app.Name} in Files", () => DesktopApps.Launch("explorer.exe", $"/select,\"{path}\""), Glyph: "\uE8B7"));
        entries.Add(new MenuEntry("New Window", () => DesktopApps.Launch(app.ShellLink ?? app.Executable ?? app.AppKey), Glyph: "\uE78B"));
        entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry($"Hide {app.Name}", () => { foreach (var window in windows.Where(window => window.IsSameWindow())) Native.PostMessage(window.Handle, Native.WmSysCommand, 0xF020, 0); }, Glyph: "\uE921"));
        entries.Add(new MenuEntry("Hide Others", () => { foreach (var window in others.Where(window => window.IsSameWindow())) Native.PostMessage(window.Handle, Native.WmSysCommand, 0xF020, 0); },
            Enabled: others.Length > 0, Glyph: "\uE8BB"));
        entries.Add(new MenuEntry("Show All", () => { foreach (var window in windowSnapshot().Where(window => Native.IsIconic(window.Handle))) Native.ShowWindowAsync(window.Handle, 9); },
            Glyph: "\uE8A9"));
        entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry($"Quit {app.Name}", () => { foreach (var window in windows.Where(window => window.IsSameWindow())) Native.PostMessage(window.Handle, Native.WmClose, 0, 0); },
            Glyph: "\uE711", Shortcut: "Alt+F4"));
        return entries;
    }

    private IReadOnlyList<MenuEntry> MidnaMenu() =>
    [
        new("Midna Settings…", () => openSettings(null), Glyph: "\uE771"),
        new("Widget settings…", () => openSettings("widgets"), Glyph: "\uE8A1"),
        MenuEntry.Separator,
        new("Reload Midna", restart, Glyph: "\uE72C"),
        new("Quit Midna", exit, Glyph: "\uE711")
    ];

    private void ToggleCompactMenuBar()
    {
        preferences.CompactMenuBar = !preferences.CompactMenuBar;
        save();
    }

    private static IReadOnlyList<MenuEntry> DesktopMenus()
    {
        static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        var home = Folder(Environment.SpecialFolder.UserProfile);
        return
        [
            new("File", Children:
            [
                new("New Files Window", () => DesktopApps.Launch("explorer.exe"), Glyph: "\uE8B7", Shortcut: "Win+E"),
                new("Run…", () => Native.WindowsShortcut(0x52), Glyph: "\uE7C5", Shortcut: "Win+R")
            ]),
            new("View", Children:
            [
                new("Task View", () => Native.WindowsShortcut(0x09), Glyph: "\uE7C4", Shortcut: "Win+Tab"),
                new("Show Desktop", () => Native.WindowsShortcut(0x44), Glyph: "\uE8FC", Shortcut: "Win+D"),
                new("Widgets", () => Native.WindowsShortcut(0x57), Glyph: "\uE8A1", Shortcut: "Win+W")
            ]),
            new("Go", Children:
            [
                new("Home", () => DesktopApps.Launch(home), Glyph: "\uE80F"),
                new("Desktop", () => DesktopApps.Launch(Folder(Environment.SpecialFolder.DesktopDirectory)), Glyph: "\uE7F4"),
                new("Documents", () => DesktopApps.Launch(Folder(Environment.SpecialFolder.MyDocuments)), Glyph: "\uE8A5"),
                new("Downloads", () => DesktopApps.Launch(System.IO.Path.Combine(home, "Downloads")), Glyph: "\uE896"),
                new("Pictures", () => DesktopApps.Launch(Folder(Environment.SpecialFolder.MyPictures)), Glyph: "\uE91B"),
                new("Music", () => DesktopApps.Launch(Folder(Environment.SpecialFolder.MyMusic)), Glyph: "\uE8D6"),
                MenuEntry.Separator,
                new("This PC", () => DesktopApps.Launch("shell:MyComputerFolder"), Glyph: "\uE7F8"),
                new("Recycle Bin", RecycleBin.Open, Glyph: "\uE74D")
            ]),
            new("Window", Children:
            [
                new("Minimize All", () => Native.WindowsShortcut(0x4D), Glyph: "\uE921", Shortcut: "Win+M"),
                new("Snap Layouts", () => Native.WindowsShortcut(0x5A), Glyph: "\uF57E", Shortcut: "Win+Z")
            ]),
            new("Help", Children:
            [
                new("Get Help", () => DesktopApps.Launch("ms-contact-support:"), Glyph: "\uE897"),
                new("Tips", () => DesktopApps.Launch("ms-get-started:"), Glyph: "\uE82F")
            ])
        ];
    }

    internal void UpdateTray(IReadOnlyList<TrayIcon> icons)
    {
        availableTrayIcons = icons;
        if (trayDragging) return;
        var ranks = preferences.TrayOrder.Select((id, index) => (id, index))
            .ToDictionary(entry => entry.id, entry => entry.index, StringComparer.OrdinalIgnoreCase);
        var ordered = icons.OrderBy(icon => ranks.GetValueOrDefault(icon.Identity, int.MaxValue)).ToArray();
        var visible = ordered.Where(icon => !TrayItemHidden(icon)).ToArray();
        var revealed = trayExpanded ? ordered.Where(TrayItemHidden).ToArray() : Array.Empty<TrayIcon>();

        SizeTray(visible.Length, revealed.Length);
        ((MenuBarIcon)overflow.Content).Glyph = trayExpanded ? "\uE76C" : "\uE76B";
        string action = trayExpanded ? "Hide tray icons on the left" : "Reveal tray icons on the left";
        AutomationProperties.SetName(overflow, action);
        if (overflow.ToolTip is ToolTip tip) tip.Content = action;
        UpdateTraySegment(tray, visible, ref traySignature);
        UpdateTraySegment(hiddenTray, revealed, ref hiddenTraySignature);
    }

    private void SizeTray(int visible, int revealed)
    {
        // Either segment can scroll horizontally on narrow screens.
        double width = Math.Max(58, Display.Dips(Display.Bounds.Width) - root.Margin.Left - root.Margin.Right - 425);
        double hiddenWidth = revealed == 0 ? 0 : Math.Min(revealed * 30, Math.Max(width / 2, width - visible * 30));
        hiddenTrayViewport.MaxWidth = hiddenWidth;
        trayViewport.MaxWidth = width - hiddenWidth;
        hiddenTrayViewport.Visibility = revealed > 0 ? Visibility.Visible : Visibility.Collapsed;
        trayViewport.Visibility = visible > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTraySegment(StackPanel segment, IReadOnlyList<TrayIcon> icons, ref string previousSignature)
    {
        var signature = string.Join('\u001f', icons.Select(icon => icon.Identity));
        if (signature == previousSignature)
        {
            for (int index = 0; index < segment.Children.Count; index++)
            {
                var button = (Button)segment.Children[index];
                var icon = icons[index];
                button.Tag = icon;
                AutomationProperties.SetName(button, icon.Name);
                if (button.ToolTip is ToolTip tip) tip.Content = icon.Name;
                if (button.Content is Rectangle image && icon.MonochromeMask is { } mask) image.OpacityMask = mask;
                else if ((button.Content is Rectangle) != (icon.MonochromeMask is not null)) button.Content = TrayImage(icon);
            }
            return;
        }
        previousSignature = signature;
        segment.Children.Clear();
        foreach (var icon in icons)
        {
            var button = BarButton(TrayImage(icon), icon.Name);
            button.Tag = icon;
            button.Focusable = true;
            button.Width = 28;
            button.Padding = new Thickness(0);
            Theme.Tip(button, icon.Name, PlacementMode.Bottom, 8);
            button.ToolTipOpening += (_, args) => { if (activeAnchor == button) args.Handled = true; };
            button.Click += (_, _) => { ShellFlyouts.HoldTaskbar(); ((TrayIcon)button.Tag).Activate(); };
            button.PreviewMouseRightButtonUp += async (_, args) =>
            {
                args.Handled = true;
                int request = BeginMenu(button);
                using var cancellation = new CancellationTokenSource();
                menuLoad = cancellation;
                try
                {
                    var item = (TrayIcon)button.Tag;
                    bool parsec = ParsecApp.IsExecutable(item.Executable);
                    var entries = parsec ? parsecMenu() : await Tray.ReadContextMenu(item, FlyoutAnchor.Under(button, Display), cancellation.Token);
                    if (request != menuRequest || !button.IsVisible) return;
                    var menu = Theme.Menu(button, below: true, toggleAnchor: true);
                    if (parsec || entries.Count == 0)
                        Theme.Add(menu, new MenuEntry("Open " + item.Name.Split('\n')[0], item.Activate, Glyph: "\uE8A7"));
                    foreach (var entry in entries) Theme.Add(menu, entry);
                    PresentMenu(request, menu);
                }
                catch (Exception error) when (error is OperationCanceledException || AppMenus.Unavailable(error))
                {
                    if (request == menuRequest) CloseBarMenu();
                }
                finally { if (menuLoad == cancellation) menuLoad = null; }
                ResetTrayIdle();
            };
            AttachTrayDrag(button);
            segment.Children.Add(button);
        }
    }

    private bool TrayItemHidden(TrayIcon icon) => preferences.HiddenTrayItems.Contains(icon.Identity, StringComparer.OrdinalIgnoreCase) ||
        preferences.HiddenTrayItems.Contains(icon.Name, StringComparer.OrdinalIgnoreCase) ||
        (icon.InitiallyHidden || preferences.HideNewTrayItems) && !preferences.VisibleTrayItems.Contains(icon.Identity, StringComparer.OrdinalIgnoreCase);

    private void HideAllTrayIcons()
    {
        bool changed = false;
        foreach (var icon in availableTrayIcons.DistinctBy(icon => icon.Identity, StringComparer.OrdinalIgnoreCase))
            changed |= SetTrayHidden(icon, true);
        if (!changed) return;
        UpdateTray(availableTrayIcons);
        ResetTrayIdle();
        save();
    }

    private void ToggleHideNewTrayItems()
    {
        preferences.HideNewTrayItems = !preferences.HideNewTrayItems;
        UpdateTray(availableTrayIcons);
        save();
    }

    private static ScrollViewer TrayViewport(StackPanel icons)
    {
        var viewer = new ScrollViewer { Content = icons, Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        viewer.PreviewMouseWheel += (_, args) =>
        {
            if (viewer.ScrollableWidth <= 0) return;
            viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset - args.Delta / 3d);
            args.Handled = true;
        };
        return viewer;
    }

    private static FrameworkElement TrayImage(TrayIcon icon)
    {
        if (icon.MonochromeMask is not { } mask) return BarSymbol("\uECAA", 14);
        var image = new Rectangle { Width = 16, Height = 16, OpacityMask = mask };
        image.SetResourceReference(Shape.FillProperty, BarForeground);
        return image;
    }

    private static TextBlock BarLabel(string text, int size, bool bold = false)
    {
        var label = Theme.Label(text, size, bold);
        // Center the visible characters with the icons while keeping a shared text baseline.
        label.RenderTransform = new TranslateTransform(0, 1);
        return WithBarForeground(label);
    }

    private static MenuBarIcon BarSymbol(string glyph, int size)
    {
        var icon = new MenuBarIcon(glyph, size);
        icon.SetResourceReference(MenuBarIcon.ForegroundProperty, BarForeground);
        return icon;
    }

    private static TextBlock WithBarForeground(TextBlock text)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, BarForeground);
        return text;
    }

    private static Button BarButton(object content, string description)
    {
        var button = Theme.Button(content, description, ButtonLook.MenuBar);
        button.SetResourceReference(Button.ForegroundProperty, BarForeground);
        return button;
    }

    private static Button IconButton(string glyph, string description, int size)
    {
        var button = BarButton(BarSymbol(glyph, size), description);
        button.Padding = new Thickness(9, 0, 9, 0);
        Theme.Tip(button, description, PlacementMode.Bottom, 8);
        return button;
    }

    internal FrameworkElement RupeeAnchor => rupeeControl;

    internal void UpdateCaptureShortcut(CaptureSource[] sources)
    {
        if (liveCaptures.SequenceEqual(sources)) return;
        liveCaptures = sources;
        if (activeAnchor == capture) CloseBarMenu();
        capture.Visibility = sources.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        string title = sources.Length == 1 ? "Open " + sources[0].Name : "Capture sources";
        AutomationProperties.SetName(capture, title);
        if (capture.ToolTip is ToolTip tip) tip.Content = title;
    }

    private void OpenCaptureShortcut()
    {
        if (liveCaptures.Length == 1)
        {
            CaptureSelected?.Invoke(liveCaptures[0]);
            return;
        }
        if (liveCaptures.Length == 0) return;
        int request = BeginMenu(capture);
        var menu = Theme.Menu(capture, below: true, toggleAnchor: true);
        foreach (var source in liveCaptures)
            Theme.Add(menu, new MenuEntry(source.Name, () => CaptureSelected?.Invoke(source), Glyph: "\uE7FC"));
        PresentMenu(request, menu);
    }

    internal void UpdateFeatureButtons()
    {
        search.Visibility = preferences.SearchEnabled && preferences.SearchInMenuBar ? Visibility.Visible : Visibility.Collapsed;
        rupeeControl.Visibility = preferences.RupeeEnabled && preferences.RupeeInMenuBar ? Visibility.Visible : Visibility.Collapsed;
        UpdateStartIcon();
    }

    private void UpdateStartIcon()
    {
        int choice = Math.Clamp(preferences.MenuBarStartIcon, 0, BrandGlyphs.MenuLabels.Length - 1);
        if (choice == startIcon) return;
        startIcon = choice;
        if (choice == 3)
        {
            start.Content = BarSymbol("\uE7E8", 15);
            return;
        }
        var logo = choice switch
        {
            1 => Icons.Brand(BrandGlyphs.MidnaFilled, 15, Brushes.White),
            2 => Icons.Brand(BrandGlyphs.Rupee, 17, Brushes.White),
            4 => Icons.Brand(BrandGlyphs.AppleFilled, 15, Brushes.White),
            _ => Icons.Brand(BrandGlyphs.Windows, 15, Brushes.White)
        };
        logo.SetResourceReference(Path.FillProperty, BarForeground);
        start.Content = logo;
    }

    internal void UpdateRupeeDots(ErrandRun[] pending, Guid? selected)
    {
        int first = Math.Clamp(Array.FindIndex(pending, run => run.Id == selected) - 3, 0, Math.Max(0, pending.Length - 8));
        var slots = pending.Length < 2 ? [] : pending.Skip(first).Take(8)
            .Select(run => (run.Id, run.Status, run.Id == selected)).ToArray();
        if (shownRupeeDots.SequenceEqual(slots)) return;
        shownRupeeDots = slots;
        rupeeDots.Children.Clear();
        ((FrameworkElement)rupee.Content).Margin = slots.Length == 0 ? new Thickness(0) : new Thickness(0, -4, 0, 0);
        foreach (var run in pending.Skip(first).Take(slots.Length))
        {
            bool active = run.Id == selected;
            var dot = new Ellipse { Width = active ? 4 : 3, Height = active ? 4 : 3,
                Fill = RupeeWindow.StatusBrush(run.Status, active ? Brushes.White : Theme.Brush("#B7FFFFFF")) };
            var button = Theme.Button(dot, run.Prompt, ButtonLook.MenuBar);
            button.Width = 6;
            button.Height = 7;
            button.Margin = new Thickness(0);
            button.Padding = new Thickness(0);
            button.ToolTip = run.Prompt;
            button.Click += (_, _) => openRupee(this, run.Id);
            rupeeDots.Children.Add(button);
        }
    }

    private void OpenControlMenu()
    {
        if (activeAnchor == center) { CloseBarMenu(); return; }
        int request = BeginMenu(center);
        var menu = Theme.Menu(center, below: true, toggleAnchor: true);
        void Link(string label, string page, string glyph) => Theme.Add(menu,
            new MenuEntry(label, () => DesktopApps.Launch("ms-settings:" + page), Glyph: glyph));
        Link("Volume mixer", "apps-volume", "\uE9E9");
        Link("Sound settings", "sound", "\uE767");
        Link("Audio output", "sound-defaultoutputproperties", "\uE7F5");
        Link("Sound devices", "sound-devices", "\uE7F4");
        Theme.Add(menu, MenuEntry.Separator);
        Link("Network & internet", "network-status", "\uE968");
        Link("Wi-Fi settings", "network-wifi", "\uE701");
        Link("Manage known networks", "network-wifisettings", "\uE8B7");
        Link("Ethernet settings", "network-ethernet", "\uE839");
        Link("Mobile hotspot", "network-mobilehotspot", "\uE88A");
        Link("Advanced network settings", "network-advancedsettings", "\uE713");
        PresentMenu(request, menu);
    }

    internal void UpdateRupee(ErrandStatus? status)
    {
        rupeeGlyph.Fill = RupeeWindow.StatusBrush(status, Brushes.White);
        AutomationProperties.SetName(rupee, status switch
        {
            ErrandStatus.Running => "Rupee, working",
            ErrandStatus.Done => "Rupee, errand complete",
            ErrandStatus.Failed => "Rupee, errand failed",
            _ => "Rupee"
        });
    }

    internal void ShineRupee()
    {
        if (!Motion.Enabled) return;
        var sweep = new DoubleAnimation(-1.25, 1.25, TimeSpan.FromMilliseconds(550)) { FillBehavior = FillBehavior.Stop };
        rupeeShine.BeginAnimation(TranslateTransform.XProperty, sweep);
        var pulse = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(135))));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(380)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        rupeePulse.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        rupeePulse.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }
}

/// <summary>System commands behind the Midna menu.</summary>
internal static class SystemActions
{
    internal static IReadOnlyList<MenuEntry> RecentItems()
    {
        try
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            if (string.IsNullOrEmpty(folder)) return [new MenuEntry("No recent items", Enabled: false, Glyph: "")];
            var entries = new System.IO.DirectoryInfo(folder).EnumerateFiles("*.lnk")
                .OrderByDescending(file => file.LastWriteTimeUtc).Take(12)
                .Select(file => new MenuEntry(System.IO.Path.GetFileNameWithoutExtension(file.Name), () => DesktopApps.Launch(file.FullName),
                    Glyph: System.IO.Path.HasExtension(System.IO.Path.GetFileNameWithoutExtension(file.Name)) ? "\uE8A5" : "\uE8B7"))
                .ToList();
            if (entries.Count == 0) return [new MenuEntry("No recent items", Enabled: false, Glyph: "")];
            entries.Add(MenuEntry.Separator);
            entries.Add(new MenuEntry("Show All in Files", () => DesktopApps.Launch(folder), Glyph: "\uE8B7"));
            return entries;
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [new MenuEntry("No recent items", Enabled: false, Glyph: "")];
        }
    }

    internal static IReadOnlyList<MenuEntry> ForceQuit(DesktopApps apps, IReadOnlyList<DesktopWindow> windows)
    {
        var entries = windows.GroupBy(window => window.AppKey).OrderBy(group => group.First().Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new MenuEntry(group.First().Name, () => Kill(group.First()), Image: apps.Icon(group.First().ShellLink) ?? apps.Icon(group.First().Executable)))
            .ToList();
        return entries.Count > 0 ? entries : [new MenuEntry("No apps are open", Enabled: false, Glyph: "")];
    }

    private static void Kill(DesktopWindow window)
    {
        if (MessageBox.Show($"Force {window.Name} to quit? Unsaved changes will be lost.", "Force Quit", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        if (!window.IsSameWindow()) return;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)window.OwnerProcess);
            process.Kill();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            MessageBox.Show($"Windows couldn’t force {window.Name} to quit.", "Force Quit", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    internal static string? SearchShortcut { get; set; }

    internal static void Search()
    {
        if (FilePreviewConnection.Current is { LauncherEnabled: false }) return;
        if (!TryMidnaSearch()) WindowsSearch();
    }

    internal static bool TryMidnaSearch()
    {
        Native.GetCursorPos(out var pointer);
        return FilePreviewConnection.Current?.ToggleLauncher(pointer.X, pointer.Y) == true;
    }

    internal static void WindowsSearch() => Native.WindowsShortcut(0x53);

    internal static void Sleep() => SetSuspendState(false, false, false);

    /// <summary>Set by the shell to show Midna's own lock screen; Windows' lock screen otherwise.</summary>
    internal static Action? LockScreen { get; set; }

    /// <summary>True while Win+L opens the Midna lock screen.</summary>
    internal static bool OwnsWinL { get; set; }

    internal static void Lock()
    {
        if (LockScreen is { } show) show();
        else LockWorkStation();
    }

    internal static void Restart() => Confirm("Are you sure you want to restart your computer now?", "Restart", "/r /t 0");

    internal static void ShutDown() => Confirm("Are you sure you want to shut down your computer now?", "Shut Down", "/s /t 0");

    internal static void SignOut()
    {
        if (MessageBox.Show("Are you sure you want to sign out? Open apps will be closed.", "Sign Out", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            ExitWindowsEx(0, 0);
    }

    private static void Confirm(string question, string title, string arguments)
    {
        if (MessageBox.Show(question, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        DesktopApps.Launch("shutdown.exe", arguments);
    }

    [System.Runtime.InteropServices.DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool LockWorkStation();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint flags, uint reason);
}
