using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Midna;

internal sealed class FloatingDock : Overlay
{
    private const string DockWidgetFormat = "Midna.Dock.Widget";
    /// <summary>Height of the visible plate.</summary>
    internal const int HeightDip = 66;
    /// <summary>Transparent room above the plate so magnified icons are never cut off.</summary>
    internal const int OverflowDip = 40;
    /// <summary>Transparent room on each side so the plate can widen while icons magnify.</summary>
    internal const int SideDip = 120;
    internal const int WindowHeightDip = HeightDip + OverflowDip;
    internal const int EdgeGapDip = 10;
    internal const int ReservedDip = HeightDip + EdgeGapDip * 2;
    private const double PlateRadius = 19;
    private const double Gap = 10;
    private const double SlotWidth = Icons.DockIconSize + Gap;
    private const double Magnify = 1.55;
    private const double Spread = 62;

    private readonly DesktopApps apps;
    private readonly Preferences preferences;
    private readonly Action save;
    private readonly Action<string?> openSettings;
    private readonly ParsecWindows parsecWindows;
    private readonly Func<string, bool> isExcluded;
    private readonly StackPanel row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 0) };
    private readonly Grid appsLayer = new();
    private readonly Grid strip = new();
    private readonly DockPanel overflow = new() { Visibility = Visibility.Collapsed };
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly MediaWidget media;
    private readonly OnbunWidget onbun;
    private readonly Dictionary<string, IDockWidget> widgets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WidgetChrome> widgetChrome = new(StringComparer.OrdinalIgnoreCase);
    private readonly Border plate;
    private readonly DockMaterial material;
    private readonly DockPanel end = new() { LastChildFill = true };
    private readonly Grid surface = new();
    private readonly Canvas dragLayer = new() { IsHitTestVisible = false };
    private readonly DockItem recycle;
    private readonly DesktopPeek desktopPeek;
    private readonly Button desktopEdge;
    private Native.Rect? desktopHoverBounds;
    private readonly FrameMotion motion = new();
    private readonly List<(Button Anchor, string Name, Func<DesktopWindow[]> Windows)> previewTargets = [];
    private readonly DockWindowPreviews windowPreviews;
    private readonly DownloadsStack downloads;
    private readonly Button downloadsButton;
    private WidgetPanel? groupPanel;
    private Button? groupAnchor;
    private (Button Anchor, string Name, Func<DesktopWindow[]> Windows)? pendingPreview, activePreview;
    private Native.Point? previewPointer;
    private long previewSince;
    private readonly Dictionary<string, DockItem> appItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DockItem> items = [];
    private readonly List<(DockGroup Group, DockItem Item)> groupItems = [];
    private TimeSpan? lastFrame;
    private DockItem? raised;
    private BitmapCache? restingIcon;
    private long nextRecycleCheck;
    private bool recycleBusy;
    private bool? recycleFull;
    private bool dragging;
    private bool reordered;
    private object? dropped;
    private FrameworkElement? dragSource;
    private Image? draggedImage;
    private Point dragOffset;
    private Native.Rect motionTo;
    private double motionSpeed;
    private bool gliding;
    private Action? motionFinished;
    private Dictionary<string, DesktopWindow[]> windowGroups = new(StringComparer.OrdinalIgnoreCase);
    private DesktopWindow[] minimizedParsec = [];
    private readonly Dictionary<nint, (Button Button, Rectangle Screen, FrameworkElement Fallback)> parsecWidgets = [];
    private string layoutKey = "";
    private string? foregroundKey;
    private int openPopups;
    private bool rendering;
    private double? pointer;

    private sealed class DockItem
    {
        internal required Button Button { get; init; }
        internal required FrameworkElement Icon { get; init; }
        internal string? OrderId { get; set; }
        internal ScaleTransform Zoom { get; } = new(1, 1);
        internal TranslateTransform Bounce { get; } = new();
        internal Border? Indicator { get; init; }
        internal ToolTip? Tip { get; set; }
        internal double Scale = 1, Target = 1;
    }

    internal FloatingDock(DesktopApps apps, Preferences preferences, Action save, Action<string?> openSettings,
        Func<string, bool> isExcluded, string settingsFile, ParsecWindows parsecWindows) : base("Midna dock", true)
    {
        this.apps = apps;
        desktopPeek = new DesktopPeek(() => apps.Windows().Where(window => !isExcluded(window.AppKey)).ToArray());
        this.preferences = preferences;
        this.save = save;
        this.openSettings = openSettings;
        this.parsecWindows = parsecWindows;
        this.isExcluded = isExcluded;
        windowPreviews = new DockWindowPreviews(apps);
        downloads = new DownloadsStack(preferences);
        media = new MediaWidget(Dispatcher, MediaSource);
        onbun = new OnbunWidget(Dispatcher);
        foreach (var widget in new IDockWidget[]
        {
            media, onbun, new ClockWidget(), new CalendarWidget(), new FocusWidget(),
            SystemWidget.Monitor(), SystemWidget.Battery(), SystemWidget.Network(), SystemWidget.Storage(),
            new DockImageWidget(WidgetCatalog.Photo), new DockImageWidget(WidgetCatalog.Slideshow)
        })
        {
            RegisterWidget(widget);
        }

        appsLayer.Children.Add(row);
        strip.Children.Add(appsLayer);
        strip.Children.Add(overflow);
        var previous = ScrollButton("\uE76B", "Scroll dock left", -1);
        var next = ScrollButton("\uE76C", "Scroll dock right", 1);
        DockPanel.SetDock(next, System.Windows.Controls.Dock.Right);
        overflow.Children.Add(previous);
        overflow.Children.Add(next);
        overflow.Children.Add(scroll);
        scroll.ScrollChanged += (_, _) =>
        {
            previous.IsEnabled = scroll.HorizontalOffset > .5;
            next.IsEnabled = scroll.HorizontalOffset < scroll.ScrollableWidth - .5;
        };
        overflow.PreviewMouseWheel += (_, args) =>
        {
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - args.Delta);
            args.Handled = true;
        };

        desktopEdge = Theme.Button(new Border(), "Show Desktop", ButtonLook.Rounded);
        desktopEdge.Width = 18;
        desktopEdge.Padding = new Thickness(0);
        desktopEdge.Margin = new Thickness(2, 3, 0, 3);
        desktopEdge.Background = Theme.Brush("#01000000");
        desktopEdge.Click += (_, _) => desktopPeek.Toggle();
        desktopEdge.PreviewMouseLeftButtonDown += (_, args) =>
        {
            // The no-activation dock cannot rely on retaining WPF's click capture across a resize.
            args.Handled = true;
            desktopPeek.Toggle();
        };
        desktopEdge.MouseEnter += (_, _) =>
        {
            if (PopupDismissal.ElementBounds(desktopEdge) is { } bounds) BeginDesktopHover(bounds);
        };
        DockPanel.SetDock(desktopEdge, System.Windows.Controls.Dock.Right);
        end.Children.Add(desktopEdge);

        recycle = CreateItem(Icons.Trash(false), "Recycle Bin", indicator: false);
        recycle.Button.AllowDrop = true;
        recycle.Button.Click += (_, _) => RecycleBin.Open();
        recycle.Button.PreviewMouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            var menu = Theme.Menu(recycle.Button, false);
            Theme.Add(menu, new MenuEntry("Open", RecycleBin.Open, Glyph: "\uE838"));
            Theme.Add(menu, new MenuEntry("Empty Recycle Bin", () => { RecycleBin.Empty(this); nextRecycleCheck = 0; }, Enabled: recycleFull != false, Glyph: "\uE74D"));
            OpenMenu(menu);
        };
        recycle.Button.DragOver += (_, args) =>
        {
            bool canDrop = args.Data.GetDataPresent(DataFormats.FileDrop);
            args.Effects = canDrop ? DragDropEffects.Move : DragDropEffects.None;
            args.Handled = true;
            ClearReorder();
            recycle.Target = canDrop ? Magnify : 1;
            StartRendering();
        };
        recycle.Button.DragLeave += (_, _) => { recycle.Target = 1; StartRendering(); };
        recycle.Button.Drop += (_, args) =>
        {
            recycle.Target = 1;
            StartRendering();
            if (args.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                args.Effects = DragDropEffects.Move;
                // Complete the OLE drag before opening the shell confirmation.
                Dispatcher.BeginInvoke(() => { RecycleBin.MoveFiles(this, files); nextRecycleCheck = 0; });
            }
            args.Handled = true;
        };
        DockPanel.SetDock(recycle.Button, System.Windows.Controls.Dock.Right);
        end.Children.Add(recycle.Button);
        var downloadsItem = CreateItem(Icons.Downloads(), "Downloads", indicator: false);
        downloadsButton = downloadsItem.Button;
        downloadsButton.Visibility = preferences.ShowDownloadsStack ? Visibility.Visible : Visibility.Collapsed;
        downloadsButton.Click += (_, _) => { groupPanel?.Close(false); DismissWindowPreviews(); downloads.Toggle(downloadsButton); };
        DockPanel.SetDock(downloadsButton, System.Windows.Controls.Dock.Right);
        end.Children.Add(downloadsButton);
        var binDivider = Separator();
        DockPanel.SetDock(binDivider, System.Windows.Controls.Dock.Right);
        end.Children.Add(binDivider);
        end.Children.Add(strip);

        plate = new Border
        {
            CornerRadius = new CornerRadius(PlateRadius),
            Padding = new Thickness(6, 0, 6, 0), Height = HeightDip, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Background = Theme.Brush("#01000000")
        };
        material = new DockMaterial(this, plate, settingsFile, RefreshAcrylic, enabled: !preferences.LowMemoryMode);
        plate.LayoutUpdated += (_, _) => material.Sync();
        LocationChanged += (_, _) => material.Sync();
        IsVisibleChanged += (_, _) => material.Sync();
        // Children live outside the Border so its rounded clip never trims a magnified icon.
        end.Margin = new Thickness(7, 1, 7, 1);
        end.Height = HeightDip;
        end.HorizontalAlignment = HorizontalAlignment.Center;
        end.VerticalAlignment = VerticalAlignment.Bottom;
        surface.Children.Add(plate);
        surface.Children.Add(end);
        surface.Children.Add(dragLayer);
        end.SizeChanged += (_, args) => { if (args.WidthChanged) ResizePlate(); };
        Content = surface;
        Background = Brushes.Transparent;
        AllowDrop = true;
        DragOver += AppDragOver;
        DragLeave += (_, args) =>
        {
            var point = args.GetPosition(this);
            if (point.X < 0 || point.X >= ActualWidth || point.Y < 0 || point.Y >= ActualHeight) ClearReorder();
        };
        Drop += AppDrop;
        MouseMove += (_, args) => { if (!desktopEdge.IsMouseOver) Track(args.GetPosition(this).X); };
        MouseLeave += (_, _) => Track(null);
        DpiChanged += (_, _) => CacheRestingIcons();
        SourceInitialized += (_, _) =>
        {
            CacheRestingIcons();
            if (HwndSource.FromHwnd(Native.Handle(this)) is not HwndSource source) return;
            source.AddHook(RefreshBackdrop);
            RefreshAcrylic();
        };
        MouseRightButtonUp += (_, args) =>
        {
            if (args.Handled) return;
            var menu = Theme.Menu(plate, false);
            menu.Placement = PlacementMode.MousePoint;
            Theme.Add(menu, new MenuEntry("New group…", () => NewGroup(null), Glyph: "\uE80A"));
            Theme.Add(menu, MenuEntry.Separator);
            Theme.Add(menu, new MenuEntry("Widgets", Children: WidgetEntries(), Glyph: "\uF246"));
            Theme.Add(menu, MenuEntry.Separator);
            Theme.Add(menu, Toggle("Magnification", preferences.Magnification, value => preferences.Magnification = value));
            Theme.Add(menu, Toggle("Automatically hide the dock", preferences.AutoHideDock, value => preferences.AutoHideDock = value));
            Theme.Add(menu, MenuEntry.Separator);
            Theme.Add(menu, new MenuEntry("Midna settings…", () => this.openSettings(null), Glyph: "\uE713"));
            OpenMenu(menu);
        };
        Closed += (_, _) =>
        {
            StopEffects();
            windowPreviews.Close();
            downloads.Close();
            material.Dispose();
        };
    }

    private Button ScrollButton(string glyph, string name, int direction)
    {
        var button = Theme.Button(Theme.Symbol(glyph, 11, Brushes.White), name, ButtonLook.Pill);
        button.Background = Theme.Brush("#22FFFFFF");
        button.Width = 21;
        button.Height = 38;
        button.Padding = new Thickness(0);
        button.Click += (_, _) => scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + direction * scroll.ViewportWidth * .75);
        Theme.Tip(button, name);
        return button;
    }

    private void ResizePlate()
    {
        double from = plate.ActualWidth, width = end.ActualWidth + 14;
        plate.BeginAnimation(WidthProperty, null);
        plate.Width = width;
        // The glass stretches along with the icons it carries; any other change follows its content exactly.
        if (gliding && from > 0)
            plate.BeginAnimation(WidthProperty, new DoubleAnimation(from, width, TimeSpan.FromMilliseconds(GlideMilliseconds))
            { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
    }

    internal bool PopupOpen => openPopups > 0 || dragging || windowPreviews.IsVisible || downloads.IsVisible;

    /// <summary>Names and draws the app behind a media session from its AppUserModelID (an exe name or a packaged app ID).</summary>
    private (string? Name, ImageSource? Icon) MediaSource(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return (null, null);
        string key = System.IO.Path.GetFileNameWithoutExtension(id.Split('!')[0]).ToLowerInvariant();
        foreach (var (appKey, members) in windowGroups)
        {
            var window = members.FirstOrDefault();
            if (window is null) continue;
            bool matches = appKey.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                (window.ShellLink?.EndsWith(id, StringComparison.OrdinalIgnoreCase) ?? false);
            if (matches) return (window.Name, apps.Icon(window.ShellLink) ?? apps.Icon(window.Executable));
        }
        if (id.Contains('!'))
        {
            string family = id.Split('!')[0].Split('_')[0];
            string name = DesktopApps.ShellName("shell:AppsFolder\\" + id) ?? (family.Contains('.') ? family[(family.LastIndexOf('.') + 1)..] : family);
            return (name, apps.Icon("shell:AppsFolder\\" + id));
        }
        // Hidden players have no dock window; read the running process for its product name and icon.
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(key))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path) return (DesktopApps.FriendlyName(key, path), apps.Icon(path));
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return (DesktopApps.FriendlyName(key, null), null);
    }
    internal bool SlidingOut { get; private set; }

    #region Widgets

    private void RegisterWidget(IDockWidget widget)
    {
        widgets[widget.Kind.Id] = widget;
        var chrome = new WidgetChrome(12) { Margin = widget.View.Margin, VerticalAlignment = VerticalAlignment.Center };
        widget.View.Margin = new Thickness(0);
        chrome.SetContent(widget.View);
        widgetChrome[widget.Kind.Id] = chrome;
        AttachWidgetMotion(widget, chrome);
        widget.PopupChanged += open => openPopups += open ? 1 : -1;
        widget.AvailabilityChanged += () => layoutKey = "";
        chrome.MouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            WidgetMenu(widget);
        };
    }

    private void SyncLiveWidgets()
    {
        foreach (var widget in widgets.Values.Where(widget => widget.Kind.Design is not null &&
            (Placement(widget.Kind.Id) is null || widget.Kind != WidgetCatalog.Find(widget.Kind.Id))).ToArray())
        {
            widgets.Remove(widget.Kind.Id);
            widgetChrome.Remove(widget.Kind.Id);
            layoutKey = "";
        }
        foreach (var placement in preferences.Widgets)
        {
            if (!widgets.ContainsKey(placement.Id) && WidgetCatalog.Find(placement.Id) is { Design: not null } kind)
                RegisterWidget(new LiveDockWidget(kind));
        }
    }

    /// <summary>One entry per widget kind: checked when it is in the dock. The gallery in settings shows them all.</summary>
    private IReadOnlyList<MenuEntry> WidgetEntries()
    {
        var entries = WidgetCatalog.All.Select(kind => Toggle(kind.Name, Placement(kind.Id) is not null, value => SetWidget(kind.Id, value))).ToList();
        entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Widget gallery…", () => openSettings("widgets"), Glyph: "\uF0E2"));
        return entries;
    }

    private WidgetPlacement? Placement(string id) => preferences.Widgets.FirstOrDefault(widget => widget.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private void SetWidget(string id, bool placed)
    {
        preferences.Widgets.RemoveAll(widget => widget.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (placed) preferences.Widgets.Add(new WidgetPlacement { Id = id });
    }

    private void WidgetMenu(IDockWidget widget)
    {
        if (Placement(widget.Kind.Id) is not { } placement) return;
        int index = preferences.Widgets.IndexOf(placement);
        var menu = Theme.Menu(widget.View, false);
        menu.Placement = PlacementMode.MousePoint;
        Theme.Add(menu, Toggle("Compact", placement.Compact, value => placement.Compact = value));
        if (WidgetCustomizationMenu.Entry(widget.Kind, placement.Options ?? WidgetOptions.Default, false,
            options => { placement.Options = options; save(); }) is { } customize) Theme.Add(menu, customize);
        if (widget is OnbunWidget island) Theme.Add(menu, new MenuEntry("Onbun Settings…", island.OpenSettings, Glyph: WidgetCatalog.Onbun.Glyph));
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Move left", () => MoveWidget(placement, -1), Enabled: index > 0, Glyph: "\uE76B"));
        Theme.Add(menu, new MenuEntry("Move right", () => MoveWidget(placement, 1), Enabled: index < preferences.Widgets.Count - 1, Glyph: "\uE76C"));
        Theme.Add(menu, new MenuEntry("Remove from dock", () => { SetWidget(widget.Kind.Id, false); layoutKey = ""; save(); }, Glyph: "\uE711"));
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Widget Settings…", () => openSettings("widgets"), Glyph: "\uE713"));
        OpenMenu(menu);
    }

    private void MoveWidget(WidgetPlacement placement, int offset)
    {
        int index = preferences.Widgets.IndexOf(placement);
        int target = Math.Clamp(index + offset, 0, preferences.Widgets.Count - 1);
        if (index < 0 || target == index) return;
        preferences.Widgets.RemoveAt(index);
        preferences.Widgets.Insert(target, placement);
        layoutKey = "";
        save();
    }

    /// <summary>Puts Onbun's own floating island back, for when Midna quits.</summary>
    internal void RestoreWidgets() => onbun.RestoreIsland();

    #endregion

    private MenuEntry Toggle(string label, bool value, Action<bool> set) =>
        new(label, () => { set(!value); layoutKey = ""; save(); }, Glyph: value ? "\uE73E" : "");

    internal int DesiredWidth(Native.Display display)
    {
        // Measure the resting layout; magnification grows into the transparent side margins.
        end.Measure(new Size(double.PositiveInfinity, HeightDip));
        row.Measure(new Size(double.PositiveInfinity, HeightDip));
        double chrome = end.DesiredSize.Width - strip.DesiredSize.Width + 14;
        double resting = row.DesiredSize.Width;
        double limit = Math.Max(96, display.Dips(display.Bounds.Width) - chrome - 24);
        bool needsScroll = resting > limit;
        bool scrolling = overflow.Visibility == Visibility.Visible;
        if (scrolling != needsScroll && !PopupOpen)
        {
            if (needsScroll)
            {
                strip.Children.Remove(appsLayer);
                scroll.Content = appsLayer;
                overflow.Visibility = Visibility.Visible;
                Track(pointer);
            }
            else
            {
                scroll.Content = null;
                overflow.Visibility = Visibility.Collapsed;
                strip.Children.Add(appsLayer);
            }
            scrolling = needsScroll;
        }
        if (scrolling) overflow.Width = limit;
        return Math.Clamp(display.Pixels((scrolling ? limit : resting) + chrome + SideDip * 2), Math.Min(display.Pixels(240), display.Bounds.Width), display.Bounds.Width);
    }

    internal bool PointerOverPlate(Native.Point pointer, Native.Display display) => PopupDismissal.ElementBounds(plate) is { } bounds &&
        pointer.X >= bounds.Left - display.Pixels(8) && pointer.X < bounds.Right + display.Pixels(8) &&
        pointer.Y >= bounds.Top - display.Pixels(10) && pointer.Y < bounds.Bottom + display.Pixels(EdgeGapDip);

    #region Window motion

    private const double SlideOutMilliseconds = 170, SpringMilliseconds = 420;
    private const int GlideMilliseconds = 240;

    internal void Reveal(Native.Rect area, int slide)
    {
        SlidingOut = false;
        if (!IsVisible)
        {
            var initial = Motion.Enabled ? area.Offset(0, slide) : area;
            Place(initial);
            Show();
            Place(initial);
            RefreshAcrylic();
        }
        AnimateTo(area, null);
    }

    internal void Dismiss(int slide, Action finished)
    {
        if (!IsVisible || SlidingOut) return;
        SlidingOut = true;
        DismissPreviews();
        Track(null);
        if (!Native.GetWindowRect(Native.Handle(this), out var current)) { Complete(); return; }
        AnimateTo(current.Offset(0, slide), Complete);
        void Complete()
        {
            Hide();
            SlidingOut = false;
            finished();
        }
    }

    internal void StopEffects()
    {
        desktopPeek.Finish();
        DismissPreviews();
        motion.Stop();
        motionFinished = null;
        if (rendering) { CompositionTarget.Rendering -= Render; rendering = false; }
    }

    private void AnimateTo(Native.Rect destination, Action? finished)
    {
        if (motion.Running && motionTo == destination && motionFinished == finished) return;
        double speed = motion.Running ? motionSpeed : 0;
        motion.Stop();
        motionFinished = finished;
        motionTo = destination;
        bool placed = Native.GetWindowRect(Native.Handle(this), out var from);
        // The plate is centred in a wider transparent window, so width changes animate inside WPF instead.
        if (!Motion.Enabled || !placed || from.Top == destination.Top)
        {
            CompleteMotion();
            return;
        }
        double distance = from.Top - destination.Top;
        Func<double, double> path = SlidingOut ? SlideOut(distance, speed) : Spring(distance, speed);
        double last = 0;
        motion.Start(SlidingOut ? SlideOutMilliseconds : SpringMilliseconds, elapsed =>
        {
            double offset = path(elapsed);
            if (elapsed > last) motionSpeed = (offset - path(last)) / (elapsed - last);
            last = elapsed;
            Native.MoveWithoutRestacking(Native.Handle(this), motionTo.Offset(0, (int)Math.Round(offset)));
        }, CompleteMotion);
    }

    /// <summary>
    /// Settles from <paramref name="distance"/> to zero with a slight overshoot. It starts at the current speed in
    /// pixels per millisecond, so turning around halfway through a slide never jerks.
    /// </summary>
    private static Func<double, double> Spring(double distance, double speed)
    {
        const double damping = .76, frequency = .021;
        double decay = damping * frequency, swing = frequency * Math.Sqrt(1 - damping * damping);
        double sine = (speed + decay * distance) / swing;
        return elapsed => Math.Exp(-decay * elapsed) * (distance * Math.Cos(swing * elapsed) + sine * Math.Sin(swing * elapsed));
    }

    /// <summary>Accelerates from the current speed until the dock has left the screen.</summary>
    private static Func<double, double> SlideOut(double distance, double speed)
    {
        double start = distance == 0 ? 0 : Math.Clamp(-speed * SlideOutMilliseconds / distance, -2, 3);
        return elapsed =>
        {
            double t = elapsed / SlideOutMilliseconds;
            return distance * (1 - t * t * t - start * t * (1 - t) * (1 - t));
        };
    }

    private void CompleteMotion()
    {
        motion.Stop();
        motionSpeed = 0;
        Native.MoveWithoutRestacking(Native.Handle(this), motionTo);
        var complete = motionFinished;
        motionFinished = null;
        complete?.Invoke();
    }

    private nint RefreshBackdrop(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message is 0x001A or 0x031E or 0x031A or 0x0320)
        {
            material.Sync();
            RefreshAcrylic();
        }
        return 0;
    }

    /// <summary>Redraws the glass after the Acrylic transparency setting changed.</summary>
    internal void RefreshAcrylic()
    {
        plate.Background = material.Active ? Theme.ShellAcrylicOverlay : Theme.GlassTint();
        plate.BorderThickness = SystemParameters.HighContrast ? new Thickness(1) : new Thickness(0);
        plate.BorderBrush = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : null;
    }

    /// <summary>How much of the focus timer has passed, or null while it is not in use.</summary>
    internal double? FocusTimer => (widgets.GetValueOrDefault(WidgetCatalog.Focus.Id) as FocusWidget)?.Passed;

    internal void SetAcrylicOpacity(int value) => material.SetOpacity(value);

    internal void StartFocusTimer(int minutes)
    {
        string id = WidgetCatalog.Focus.Id;
        if (widgets.GetValueOrDefault(id) is not FocusWidget timer) return;
        if (Placement(id) is null)
        {
            SetWidget(id, true);
            save();
        }
        timer.Start(minutes);
    }

    #endregion

    #region Magnification

    private void Track(double? x)
    {
        pointer = x;
        bool enabled = preferences.Magnification && SystemParameters.ClientAreaAnimation && !dragging && openPopups == 0 && desktopHoverBounds is null;
        if (!enabled || overflow.Visibility == Visibility.Visible || x is not double position)
        {
            foreach (var item in items) item.Target = 1;
            StartRendering();
            return;
        }
        foreach (var item in items)
        {
            if (!item.Button.IsVisible) continue;
            // Aim for where the icon will rest, even while it glides to a new place.
            double center = item.Button.TranslatePoint(new Point(SlotWidth / 2, 0), this).X - (ShiftOf(item.Button)?.X ?? 0);
            double distance = center - position;
            double grow = (Magnify - 1) * Math.Exp(-distance * distance / (2 * Spread * Spread));
            item.Target = grow < .004 ? 1 : 1 + grow;
        }
        StartRendering();
    }

    /// <summary>
    /// Keeps a picture of each resting icon at the display's exact scale. Otherwise every frame of a scrolling title elsewhere
    /// in the dock would blur the shadow of every icon again.
    /// </summary>
    private void CacheRestingIcons()
    {
        var previous = restingIcon;
        restingIcon = RestingIcon();
        foreach (var item in items)
            if (item.Icon.CacheMode == previous) item.Icon.CacheMode = restingIcon;
    }

    private BitmapCache RestingIcon()
    {
        var cache = new BitmapCache(VisualTreeHelper.GetDpi(this).PixelsPerDip) { SnapsToDevicePixels = true };
        cache.Freeze();
        return cache;
    }

    private void StartRendering()
    {
        if (rendering) return;
        rendering = true;
        lastFrame = null;
        CompositionTarget.Rendering += Render;
    }

    private void Render(object? sender, EventArgs args)
    {
        var now = ((RenderingEventArgs)args).RenderingTime;
        if (lastFrame == now) return;
        double elapsed = lastFrame is { } previous ? Math.Clamp((now - previous).TotalSeconds, 0, .05) : 1 / 120d;
        lastFrame = now;
        double blend = 1 - Math.Exp(-elapsed * 20);
        bool settled = true;
        foreach (var item in items)
        {
            double next = item.Scale + (item.Target - item.Scale) * blend;
            if (Math.Abs(item.Target - next) < .002) next = item.Target;
            else settled = false;
            if (next == item.Scale) continue;
            item.Scale = next;
            item.Zoom.ScaleX = item.Zoom.ScaleY = item.Scale;
            // While it changes size, scale a picture of the icon and its shadow instead of drawing the shadow again for every frame.
            if (item.Icon.CacheMode is null || item.Icon.CacheMode == restingIcon)
                item.Icon.CacheMode = new BitmapCache(Magnify * VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
        // The icon under the pointer covers its neighbours rather than sliding under the next one.
        var largest = items.Where(item => item.Scale > 1).MaxBy(item => item.Scale);
        if (largest != raised)
        {
            if (raised is not null) Panel.SetZIndex(raised.Button, 0);
            if (largest is not null) Panel.SetZIndex(largest.Button, 1);
            raised = largest;
        }
        if (!settled) return;
        // Icons that stay enlarged are drawn from their full-quality source again.
        foreach (var item in items) item.Icon.CacheMode = item.Scale == 1 ? restingIcon : null;
        CompositionTarget.Rendering -= Render;
        rendering = false;
    }

    #endregion

    #region Items

    internal bool UpdateApps(IReadOnlyList<DesktopWindow> windows, DesktopWindow? foreground)
    {
        downloadsButton.Visibility = preferences.ShowDownloadsStack ? Visibility.Visible : Visibility.Collapsed;
        if (!preferences.ShowDownloadsStack) downloads.Dismiss();
        windowGroups = windows.Where(window => !isExcluded(window.AppKey)).GroupBy(window => window.AppKey)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        // Minimized Parsec streams and capture card viewers wait in the dock as live thumbnails.
        minimizedParsec = (windowGroups.GetValueOrDefault(ParsecApp.Key) ?? [])
            .Concat(windowGroups.GetValueOrDefault(StreamViewer.Key) ?? [])
            .Where(window => Native.IsIconic(window.Handle)).ToArray();
        if (activePreview is { } target) windowPreviews.UpdateWindows(target.Windows());
        foregroundKey = foreground?.AppKey;
        // Apps in a group live in the group: neither their pin nor their running windows get a separate dock item.
        var grouped = preferences.Groups.SelectMany(group => group.Apps).Select(app => app.AppKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pins = preferences.Pins.Where(pin => !isExcluded(pin.AppKey) && !grouped.Contains(pin.AppKey))
            .DistinctBy(pin => pin.AppKey, StringComparer.OrdinalIgnoreCase).ToArray();
        var unpinned = windowGroups.Where(pair => !grouped.Contains(pair.Key) && !pins.Any(pin => pin.AppKey.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(pair => pair.Value.Min(window => window.Handle.ToInt64()))
            .ToArray();
        // Widgets in the order the user placed them; ones with nothing to show (no media playing) stay out of the dock.
        onbun.HideIsland = preferences.HideOnbunIsland;
        SyncLiveWidgets();
        foreach (var widget in widgets.Values)
        {
            var placement = Placement(widget.Kind.Id);
            widget.Placed = placement is not null;
            if (placement is not null)
            {
                var options = placement.Options ?? WidgetOptions.Default;
                widget.Configure(options);
                widget.Compact = placement.Compact;
                var chrome = widgetChrome[widget.Kind.Id];
                if (widget is DockImageWidget)
                {
                    chrome.Width = widget.Compact ? Icons.DockIconSize : DockImageWidget.FullWidth;
                    chrome.Height = widget.Compact ? Icons.DockIconSize : DockImageWidget.FullHeight;
                }
                chrome.Apply(options.Appearance ?? WidgetAppearance.Default);
            }
        }
        var shownWidgets = preferences.Widgets.Select(placement => widgets.GetValueOrDefault(placement.Id))
            .OfType<IDockWidget>().Where(widget => widget.Available).ToArray();
        var key = string.Join('|', pins.Select(pin => pin.AppKey + "=" + pin.Target)) + ":" + string.Join('|', unpinned.Select(pair => pair.Key)) + ":" +
            string.Join('|', preferences.Groups.Select(group => group.Id + group.Name + string.Join(',', group.Apps.Select(app => app.AppKey)))) + ":" +
            string.Join(',', shownWidgets.Select(widget => widget.Kind.Id + widget.Compact + (Placement(widget.Kind.Id)?.Options?.Alternate == true))) + preferences.Magnification + ":" +
            string.Join('|', preferences.DockOrder) + ":" + string.Join(',', minimizedParsec.Select(window => window.Handle)) + ":" +
            string.Join('|', (windowGroups.GetValueOrDefault(StreamViewer.Key) ?? []).Select(window => window.Name));
        var changed = layoutKey != key && !PopupOpen;
        Dictionary<object, double>? before = null;
        if (changed)
        {
            bool glide = Motion.Enabled && IsVisible && !SlidingOut && row.Children.Count > 0 && overflow.Visibility != Visibility.Visible;
            if (glide) before = Places();
            var scales = items.Where(item => item.OrderId is not null).DistinctBy(item => item.OrderId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(item => item.OrderId!, item => item.Scale, StringComparer.OrdinalIgnoreCase);
            layoutKey = key;
            row.Children.Clear();
            appItems.Clear();
            groupItems.Clear();
            previewTargets.Clear();
            pendingPreview = null;
            items.RemoveAll(item => item != recycle && item.Button != downloadsButton);
            var ranks = preferences.DockOrder.Select((id, index) => (id, index))
                .ToDictionary(entry => entry.id, entry => entry.index, StringComparer.OrdinalIgnoreCase);
            var entries = pins.Select(pin => (Id: AppOrderId(pin.AppKey), Key: pin.AppKey, Name: pin.Name, Pin: (PinnedApp?)pin, Group: (DockGroup?)null))
                .Concat(unpinned.Select(pair => (Id: AppOrderId(pair.Key), Key: pair.Key, Name: pair.Value[0].Name, Pin: (PinnedApp?)null, Group: (DockGroup?)null)))
                .Concat(preferences.Groups.Select(group => (Id: GroupOrderId(group.Id), Key: "", Name: group.Name, Pin: (PinnedApp?)null, Group: (DockGroup?)group)));
            foreach (var entry in entries.OrderBy(entry => ranks.GetValueOrDefault(entry.Id, int.MaxValue)))
            {
                if (entry.Group is { } group) AddGroup(group);
                else AddApp(entry.Key, entry.Name, entry.Pin);
            }
            parsecWidgets.Clear();
            if (shownWidgets.Length > 0 || minimizedParsec.Length > 0)
            {
                var divider = Separator();
                divider.Tag = "divider";
                row.Children.Add(divider);
            }
            foreach (var window in minimizedParsec) AddParsecRestore(window);
            foreach (var widget in shownWidgets) row.Children.Add(Detach(widgetChrome[widget.Kind.Id]));
            foreach (var item in items)
            {
                if (item.OrderId is null) continue;
                // Rebuilt icons keep the size they had under the pointer; new ones grow into their place.
                item.Scale = scales.TryGetValue(item.OrderId, out double scale) ? scale : glide ? .55 : 1;
                item.Zoom.ScaleX = item.Zoom.ScaleY = item.Scale;
            }
            if (pointer is double x) Track(x);
            else StartRendering();
        }
        foreach (var (handle, widget) in parsecWidgets)
        {
            widget.Button.IsEnabled = minimizedParsec.Any(window => window.Handle == handle);
            if (parsecWindows.Preview(handle) is not { } preview ||
                widget.Screen.Fill is ImageBrush existing && existing.ImageSource == preview) continue;
            widget.Screen.Fill = new ImageBrush(preview) { Stretch = Stretch.Uniform };
            widget.Fallback.Visibility = Visibility.Collapsed;
        }

        foreach (var (appKey, item) in appItems)
        {
            bool running = windowGroups.TryGetValue(appKey, out var members);
            bool active = running && appKey == foregroundKey;
            SetIndicator(item, running, active);
            if (item.Tip is { } tip && item.Button.Tag is string name)
            {
                ToolTipService.SetIsEnabled(item.Button, !running);
                tip.Content = running && members!.Length > 1 ? $"{name}  ·  {members.Length} windows" : name;
            }
        }
        foreach (var (group, item) in groupItems)
        {
            bool running = group.Apps.Any(app => windowGroups.ContainsKey(app.AppKey));
            ToolTipService.SetIsEnabled(item.Button, !running);
            SetIndicator(item, running,
                group.Apps.Any(app => app.AppKey.Equals(foregroundKey, StringComparison.OrdinalIgnoreCase)));
        }
        foreach (var widget in widgets.Values) widget.Update(DateTime.Now);
        CheckRecycleBin();
        if (before is not null) Glide(before);
        if (changed) dropped = null;
        return changed;
    }

    /// <summary>Everything that keeps its identity when the row is rebuilt.</summary>
    private IEnumerable<(object Key, FrameworkElement View)> Movables()
    {
        foreach (var view in end.Children.OfType<FrameworkElement>())
            if (view != strip) yield return (view, view);
        foreach (var view in row.Children.OfType<FrameworkElement>())
        {
            object key = view;
            if (items.Find(item => item.Button == view)?.OrderId is { } id) key = id.ToLowerInvariant();
            else if (view.Tag is "divider") key = "divider";
            else
                foreach (var (handle, widget) in parsecWidgets)
                    if (widget.Button == view) key = handle;
            yield return (key, view);
        }
    }

    /// <summary>Where each item sits now, measured from the middle of the dock: resizing the window never moves that point.</summary>
    private Dictionary<object, double> Places()
    {
        var places = new Dictionary<object, double>();
        double middle = surface.ActualWidth / 2;
        foreach (var (key, view) in Movables())
            if (view.IsVisible) places[key] = view.TranslatePoint(default, surface).X - middle;
        return places;
    }

    /// <summary>Lets items slide from their previous places after apps or widgets come and go.</summary>
    private void Glide(Dictionary<object, double> before)
    {
        foreach (var (_, view) in Movables())
            if (ShiftOf(view) is { } shift) { shift.BeginAnimation(TranslateTransform.XProperty, null); shift.X = 0; }
        gliding = true;
        try { UpdateLayout(); }
        finally { gliding = false; }
        double middle = surface.ActualWidth / 2;
        foreach (var (key, view) in Movables().ToArray())
        {
            // An item the user just dropped is already where they put it.
            if (!view.IsVisible || key.Equals(dropped)) continue;
            if (!before.TryGetValue(key, out double place))
            {
                view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
                continue;
            }
            // The zoom of a hovered widget moves its corner a little; that is not a new place.
            double offset = place - (view.TranslatePoint(default, surface).X - middle);
            if (Math.Abs(offset) < .75) continue;
            EnsureShift(view).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(GlideMilliseconds))
            { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
        }
    }

    private static FrameworkElement Detach(FrameworkElement view)
    {
        if (view.Parent is Panel parent) parent.Children.Remove(view);
        return view;
    }

    private static void SetIndicator(DockItem item, bool running, bool active)
    {
        if (item.Indicator is not { } indicator) return;
        // Open apps get a white pill; the focused one stretches longer and brighter.
        double width = active ? 22 : 12;
        double opacity = running ? 1 : 0;
        indicator.Background = active ? Brushes.White : Theme.Brush("#B3FFFFFF");
        if (indicator.Tag is null)
        {
            indicator.Width = width;
            indicator.Opacity = opacity;
            indicator.Tag = opacity;
            return;
        }
        // Compare with the value it is heading for: an update during the stretch must not start it over.
        if ((double)indicator.GetAnimationBaseValue(WidthProperty) != width)
        {
            var previous = indicator.Width;
            indicator.Width = width;
            if (Motion.Enabled)
                indicator.BeginAnimation(WidthProperty, new DoubleAnimation(previous, width, TimeSpan.FromMilliseconds(220))
                { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
        }
        if (indicator.Opacity != opacity && indicator.Tag as double? != opacity)
        {
            indicator.Tag = opacity;
            indicator.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(Motion.Enabled ? 200 : 0)));
        }
    }

    private static Border Separator() => new()
    {
        Width = 1, Height = 38, Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, Background = Theme.Brush("#40FFFFFF")
    };

    private DockItem CreateItem(FrameworkElement icon, string name, bool indicator = true)
    {
        icon.Width = icon.Height = Icons.DockIconSize;
        icon.Effect ??= Icons.IconShadow();
        var host = new Grid { Width = Icons.DockIconSize, Height = Icons.DockIconSize, IsHitTestVisible = false };
        host.Children.Add(icon);
        // A zero-size anchor at the bottom centre: the icon may grow past the slot and the plate without layout clipping.
        var anchor = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 13) };
        Canvas.SetLeft(host, -Icons.DockIconSize / 2);
        Canvas.SetTop(host, -Icons.DockIconSize);
        anchor.Children.Add(host);
        var content = new Grid { Background = Brushes.Transparent };
        content.Children.Add(anchor);
        Border? pill = null;
        if (indicator)
        {
            pill = new Border
            {
                Width = 6, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 4),
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
                Background = Brushes.White, Opacity = 0
            };
            content.Children.Add(pill);
        }
        var button = Theme.Button(content, name, ButtonLook.Plain);
        button.Width = SlotWidth;
        button.Padding = new Thickness(0);
        button.VerticalContentAlignment = VerticalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Tag = name;
        var item = new DockItem { Button = button, Icon = host, Indicator = pill };
        var transforms = new TransformGroup();
        transforms.Children.Add(item.Zoom);
        transforms.Children.Add(item.Bounce);
        host.RenderTransform = transforms;
        host.RenderTransformOrigin = new Point(.5, 1);
        button.ClipToBounds = false;
        item.Tip = Theme.Tip(button, name, PlacementMode.Top, 6);
        item.Tip.PlacementTarget = host;
        host.CacheMode = restingIcon ??= RestingIcon();
        items.Add(item);
        return item;
    }

    private FrameworkElement IconFor(string key, PinnedApp? pin, DesktopWindow? window)
    {
        if (key.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return Icons.Files();
        if (key.Equals(StreamViewer.Key, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(window?.Name ?? pin?.Name, "Switch 2", StringComparison.OrdinalIgnoreCase)) return Icons.Switch2();
        var source = apps.Icon(window?.ShellLink) ?? apps.Icon(DesktopApps.PinnedExecutable(pin)) ?? apps.Icon(window?.Executable);
        if (source is not null) return new Image { Source = source, Stretch = Stretch.Uniform };
        return Icons.Tile(pin?.Color ?? "#587596", pin?.Glyph ?? "\uECAA");
    }

    private void AddParsecRestore(DesktopWindow window)
    {
        var fallback = IconFor(window.AppKey, null, window);
        fallback.Width = fallback.Height = 24;
        var screen = new Rectangle { RadiusX = 6, RadiusY = 6, Fill = Theme.Brush("#121418"), Stroke = Theme.PopupStroke, StrokeThickness = 1 };
        var content = new Grid { Width = 84, Height = 48 };
        content.Children.Add(screen);
        content.Children.Add(fallback);
        var button = Theme.Button(content, window.AppKey == ParsecApp.Key ? "Restore Parsec" : "Restore " + window.Title, ButtonLook.Rounded);
        button.Padding = new Thickness(2);
        button.Margin = new Thickness(2, 0, 4, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.ToolTip = window.Title;
        button.Click += (_, _) =>
        {
            DismissWindowPreviews();
            Native.Activate(window.Handle);
        };
        parsecWidgets.Add(window.Handle, (button, screen, fallback));
        row.Children.Add(button);
    }

    private void AddApp(string key, string name, PinnedApp? pin)
    {
        windowGroups.TryGetValue(key, out var members);
        var window = members?.FirstOrDefault();
        var item = CreateItem(IconFor(key, pin, window), name);
        item.OrderId = AppOrderId(key);
        var button = item.Button;
        var preview = AttachWindowPreview(button, name, () => windowGroups.GetValueOrDefault(key) ?? []);
        AttachIconDrag(item, key);
        button.Click += (_, _) =>
        {
            windowGroups.TryGetValue(key, out var current);
            if (current?.Length == 1)
            {
                DismissWindowPreviews();
                var target = current[0].Handle;
                // Clicking the focused app minimizes it, as on the Windows taskbar.
                if (Native.GetForegroundWindow() == target && !Native.IsIconic(target))
                {
                    if (key is ParsecApp.Key or StreamViewer.Key) parsecWindows.Minimize(target);
                    else Native.PostMessage(target, Native.WmSysCommand, 0xF020, 0);
                }
                else Native.Activate(target);
            }
            else if (current is { Length: > 1 }) ShowWindowPreviews(preview, true);
            else if (pin is not null) { Launch(pin, window?.ShellLink); Hop(item); }
        };
        button.PreviewMouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            ShowAppMenu(button, key, pin, () => ShowWindowPreviews(preview, true));
        };
        appItems[key] = item;
        row.Children.Add(button);
    }

    private (Button Anchor, string Name, Func<DesktopWindow[]> Windows) AttachWindowPreview(
        Button button, string name, Func<DesktopWindow[]> windows)
    {
        var target = (button, name, windows);
        previewTargets.Add(target);
        button.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Up || windows().Length == 0) return;
            ShowWindowPreviews(target, true);
            args.Handled = true;
        };
        return target;
    }

    internal bool NeedsPointerTracking => pendingPreview is not null || desktopHoverBounds is not null ||
        windowPreviews.IsActive || windowPreviews.IsVisible;

    internal void FollowPreviewPointer(Native.Point? cursor, long now)
    {
        if (!IsVisible || cursor is not { } point || dragging || SlidingOut)
        {
            EndDesktopHover();
            pendingPreview = null;
            return;
        }
        var edge = PopupDismissal.ElementBounds(desktopEdge);
        if (desktopHoverBounds is { } original && DockWindowPreviews.Contains(original, point)) return;
        if (edge is { } edgeBounds && DockWindowPreviews.Contains(edgeBounds, point))
        {
            BeginDesktopHover(edgeBounds);
            return;
        }
        EndDesktopHover();
        if (openPopups != 0 || downloads.IsVisible)
        {
            pendingPreview = null;
            return;
        }
        windowPreviews.FollowPointer(point, now);
        if (windowPreviews.HitPanel(point) || windowPreviews.IsActive || (Native.GetAsyncKeyState(1) & 0x8000) != 0)
        {
            pendingPreview = null;
            return;
        }
        if (previewPointer != point || pendingPreview is null)
        {
            previewPointer = point;
            var hovered = default((Button Anchor, string Name, Func<DesktopWindow[]> Windows)?);
            if (PopupDismissal.ElementBounds(plate) is { } area && DockWindowPreviews.Contains(area, point))
            {
                foreach (var target in previewTargets)
                {
                    if (PopupDismissal.ElementBounds(target.Anchor) is not { } bounds ||
                        !DockWindowPreviews.Contains(bounds, point) || target.Windows().Length == 0) continue;
                    hovered = target;
                    break;
                }
            }
            if (hovered?.Anchor != pendingPreview?.Anchor) previewSince = now;
            pendingPreview = hovered;
        }
        if (pendingPreview is not { } preview || now - previewSince < (windowPreviews.IsVisible ? 180 : 400) ||
            windowPreviews.IsVisible && activePreview?.Anchor == preview.Anchor) return;
        ShowWindowPreviews(preview, false);
    }

    private void ShowWindowPreviews((Button Anchor, string Name, Func<DesktopWindow[]> Windows) target, bool keyboard)
    {
        downloads.Dismiss();
        pendingPreview = null;
        activePreview = target;
        windowPreviews.Present(target.Anchor, target.Name, target.Windows(), keyboard);
    }

    private void DismissWindowPreviews()
    {
        pendingPreview = activePreview = null;
        windowPreviews.Dismiss();
    }

    internal void DismissPreviews()
    {
        EndDesktopHover();
        DismissWindowPreviews();
        downloads.Dismiss();
        groupPanel?.Close(false);
    }

    private void EndDesktopHover()
    {
        if (desktopHoverBounds is null) return;
        desktopHoverBounds = null;
        desktopPeek.End();
    }

    private void BeginDesktopHover(Native.Rect bounds)
    {
        if (desktopHoverBounds is not null || dragging || SlidingOut || (Native.GetAsyncKeyState(1) & 0x8000) != 0) return;
        DismissWindowPreviews();
        desktopHoverBounds = bounds;
        desktopPeek.Begin();
    }

    /// <summary>The launch hop: two damped bounces while the app starts.</summary>
    private static void Hop(DockItem item)
    {
        if (!Motion.Enabled) return;
        var hop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        double[] heights = [-15, -8];
        double time = 0;
        foreach (var height in heights)
        {
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(height, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time += 230)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time += 230)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        }
        item.Bounce.BeginAnimation(TranslateTransform.YProperty, hop);
    }

    private void ShowAppMenu(Button anchor, string key, PinnedApp? pin, Action showPreviews)
    {
        var menu = Theme.Menu(anchor, false);
        windowGroups.TryGetValue(key, out var windows);
        foreach (var window in windows ?? []) Theme.Add(menu, new MenuEntry(window.Title, () => Native.Activate(window.Handle),
            Image: apps.Icon(window.ShellLink) ?? apps.Icon(window.Executable)));
        if (windows?.Length > 0)
        {
            Theme.Add(menu, new MenuEntry("Window previews", () => Dispatcher.BeginInvoke(showPreviews), Glyph: "\uE7C4"));
            Theme.Add(menu, MenuEntry.Separator);
        }
        var first = windows?.FirstOrDefault();
        var candidate = pin ?? (first is not null && (first.ShellLink ?? first.Executable) is { } path ? new PinnedApp(first.Name, path, first.AppKey) : null);
        if (key == ParsecApp.Key)
            Theme.Add(menu, new MenuEntry("Parsec window", Children: parsecWindows.Menu(first)));
        if (candidate is not null)
            Theme.Add(menu, new MenuEntry("New window", () => Launch(candidate, first?.ShellLink), Glyph: "\uE78B"));
        if (pin is not null) Theme.Add(menu, new MenuEntry("Remove from dock", () => { preferences.Pins.Remove(pin); save(); }, Glyph: "\uE77A"));
        else if (candidate is not null) Theme.Add(menu, new MenuEntry("Keep in dock", () => { preferences.Pins.Add(candidate); save(); }, Glyph: "\uE718"));
        if (candidate is not null)
        {
            var targets = preferences.Groups.Select(group => new MenuEntry(group.Name, () => AddToGroup(group, candidate), Glyph: "\uE80A")).ToList();
            if (targets.Count > 0) targets.Add(MenuEntry.Separator);
            targets.Add(new MenuEntry("New group…", () => NewGroup(candidate), Glyph: "\uE710"));
            Theme.Add(menu, new MenuEntry("Add to group", Children: targets, Glyph: "\uE80A"));
        }
        if (windows?.Length > 0)
        {
            Theme.Add(menu, MenuEntry.Separator);
            Theme.Add(menu, new MenuEntry(windows.Length > 1 ? "Close all windows" : "Close window",
                () => { foreach (var window in windows) Native.PostMessage(window.Handle, Native.WmClose, 0, 0); }, Glyph: "\uE711"));
        }
        if (menu.Items.Count > 0) OpenMenu(menu);
    }

    private void OpenMenu(ContextMenu menu)
    {
        DismissPreviews();
        openPopups++;
        Track(null);
        menu.Closed += (_, _) => openPopups--;
        menu.IsOpen = true;
    }

    #endregion

    #region Groups

    private void AddGroup(DockGroup group)
    {
        var images = group.Apps.Take(4).Select(app => app.AppKey == "explorer" ? Icons.FilesSource : apps.Icon(DesktopApps.PinnedExecutable(app))).ToArray();
        var item = CreateItem(Icons.Group(images, group.Apps), group.Name);
        item.OrderId = GroupOrderId(group.Id);
        var button = item.Button;
        var preview = AttachWindowPreview(button, group.Name, () => group.Apps
            .SelectMany(app => windowGroups.GetValueOrDefault(app.AppKey) ?? []).DistinctBy(window => window.Handle).ToArray());
        AttachIconDrag(item);
        button.Click += (_, _) => ShowGroup(item, group);
        button.PreviewMouseRightButtonUp += (_, args) =>
        {
            args.Handled = true;
            var menu = Theme.Menu(button, false);
            if (preview.Windows().Length > 0)
                Theme.Add(menu, new MenuEntry("Window previews", () => Dispatcher.BeginInvoke(() => ShowWindowPreviews(preview, true)), Glyph: "\uE7C4"));
            Theme.Add(menu, new MenuEntry("Open all", () => { foreach (var app in group.Apps) Launch(app, null); }, Enabled: group.Apps.Count > 0, Glyph: "\uE8A7"));
            Theme.Add(menu, new MenuEntry("Rename…", () =>
            {
                if (TextPrompt.Ask("Rename group", "Group name", group.Name) is { } name) { group.Name = name; save(); }
            }, Glyph: "\uE8AC"));
            Theme.Add(menu, MenuEntry.Separator);
            Theme.Add(menu, new MenuEntry("Ungroup", () =>
            {
                foreach (var app in group.Apps.Where(app => !IsPinned(app.AppKey))) preferences.Pins.Add(app);
                RemoveGroup(group);
            }, Glyph: "\uE7A7"));
            Theme.Add(menu, new MenuEntry("Remove group", () => RemoveGroup(group), Glyph: "\uE74D"));
            OpenMenu(menu);
        };
        groupItems.Add((group, item));
        row.Children.Add(button);
    }

    private void RemoveGroup(DockGroup group)
    {
        preferences.Groups.Remove(group);
        preferences.DockOrder.Remove(GroupOrderId(group.Id));
        save();
    }

    private PinnedApp? Candidate(string key)
    {
        var pin = preferences.Pins.FirstOrDefault(item => item.AppKey.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (pin is not null) return pin;
        return windowGroups.TryGetValue(key, out var members) && members.FirstOrDefault() is { } app && (app.ShellLink ?? app.Executable) is { } target
            ? new PinnedApp(app.Name, target, key) : null;
    }

    private void AddToGroup(DockGroup group, PinnedApp app)
    {
        if (group.Apps.Any(item => item.AppKey.Equals(app.AppKey, StringComparison.OrdinalIgnoreCase))) return;
        group.Apps.Add(app);
        preferences.Pins.RemoveAll(pin => pin.AppKey.Equals(app.AppKey, StringComparison.OrdinalIgnoreCase));
        preferences.DockOrder.RemoveAll(id => id.Equals(AppOrderId(app.AppKey), StringComparison.OrdinalIgnoreCase));
        save();
    }

    private void NewGroup(PinnedApp? first)
    {
        if (TextPrompt.Ask("New group", "Group name", first is null ? "Apps" : "Group") is not { } name) return;
        var group = new DockGroup { Name = name };
        preferences.Groups.Add(group);
        if (first is not null) AddToGroup(group, first);
        else save();
    }

    private void ShowGroup(DockItem anchor, DockGroup group)
    {
        if (groupAnchor == anchor.Button && groupPanel is { IsOpen: true } visible) { visible.Close(); return; }
        DismissPreviews();
        var title = Theme.Label(group.Name, 13, true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 2, 0, 8);
        var grid = new WrapPanel { MaxWidth = 4 * 84, HorizontalAlignment = HorizontalAlignment.Center };
        var content = new StackPanel { Margin = new Thickness(12, 11, 12, 9) };
        content.Children.Add(title);
        content.Children.Add(grid);
        double width = Math.Max(204, 24 + 84 * Math.Min(4, group.Apps.Count));
        var popup = new WidgetPanel(anchor.Button, content, width, Theme.PopupSurface, drawBorder: false);
        if (group.Apps.Count == 0)
        {
            var hint = Theme.Label("Drag apps onto the group to add them.", 12);
            hint.Foreground = Theme.Muted;
            hint.Margin = new Thickness(8, 4, 8, 10);
            grid.Children.Add(hint);
        }
        foreach (var app in group.Apps)
        {
            windowGroups.TryGetValue(app.AppKey, out var members);
            var icon = IconFor(app.AppKey, app, members?.FirstOrDefault());
            icon.Width = icon.Height = 46;
            icon.Effect = Icons.IconShadow();
            var name = Theme.Label(app.Name, 11.5);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.MaxWidth = 74;
            name.Margin = new Thickness(0, 5, 0, 0);
            var dot = new Border
            {
                Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 3, 0, 0), Background = Theme.Text,
                Opacity = members is { Length: > 0 } ? .8 : 0
            };
            var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 2) };
            stack.Children.Add(icon);
            stack.Children.Add(name);
            stack.Children.Add(dot);
            var tile = Theme.Button(stack, app.Name, ButtonLook.Rounded);
            tile.Width = 82;
            tile.Margin = new Thickness(1);
            tile.Click += (_, _) =>
            {
                popup.Close();
                windowGroups.TryGetValue(app.AppKey, out var current);
                if (current is { Length: > 0 }) Native.Activate(current[0].Handle);
                else { Launch(app, null); Hop(anchor); }
            };
            tile.PreviewMouseRightButtonUp += (_, args) =>
            {
                args.Handled = true;
                var menu = Theme.Menu(tile, false);
                Theme.Add(menu, new MenuEntry("Keep in dock", () =>
                {
                    popup.Close();
                    group.Apps.Remove(app);
                    if (!IsPinned(app.AppKey)) preferences.Pins.Add(app);
                    save();
                }, Glyph: "\uE718"));
                Theme.Add(menu, new MenuEntry("Remove from group", () => { popup.Close(); group.Apps.Remove(app); save(); }, Glyph: "\uE77A"));
                menu.IsOpen = true;
            };
            grid.Children.Add(tile);
        }
        groupPanel = popup;
        groupAnchor = anchor.Button;
        openPopups++;
        Track(null);
        popup.Closed += () =>
        {
            openPopups--;
            if (groupPanel != popup) return;
            groupPanel = null;
            groupAnchor = null;
        };
        popup.Open();
    }

    #endregion

    #region Drag and drop

    private void AttachWidgetMotion(IDockWidget widget, FrameworkElement view)
    {
        var zoom = new ScaleTransform(1, 1);
        var lift = new TranslateTransform();
        var reorderShift = new TranslateTransform();
        view.RenderTransform = new TransformGroup { Children = { zoom, lift, reorderShift } };
        view.RenderTransformOrigin = new Point(.5, .75);

        void Zoom(bool hover)
        {
            bool animate = Motion.Enabled;
            bool raised = hover && animate && !PopupOpen;
            double scale = raised ? 1.09 : 1;
            var duration = TimeSpan.FromMilliseconds(animate ? (raised ? 145 : 185) : 0);
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            var resize = new DoubleAnimation(scale, duration) { EasingFunction = easing };
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, resize);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, resize);
            lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(raised ? -3 : 0, duration) { EasingFunction = easing });
            Panel.SetZIndex(view, raised ? 1 : 0);
        }
        view.MouseEnter += (_, _) => Zoom(true);
        view.MouseLeave += (_, _) => Zoom(false);
        widget.PopupChanged += open => { if (open) Zoom(false); };
        AttachWidgetDrag(view, widget.Kind.Id, () => Zoom(false));
    }

    private static string AppOrderId(string key) => "app:" + key;
    private static string GroupOrderId(string id) => "group:" + id;

    private void AttachIconDrag(DockItem item, string? key = null)
    {
        DockItem? highlighted = null;
        long outsideSince = 0;
        bool Contains(FrameworkElement view, Native.Point point) =>
            PopupDismissal.ElementBounds(view) is { } bounds && DockWindowPreviews.Contains(bounds, point);
        (DockGroup Group, DockItem Item) GroupAt(Native.Point point)
        {
            if (key is null) return default;
            var position = row.PointFromScreen(new Point(point.X, point.Y));
            return groupItems.FirstOrDefault(group =>
            {
                var slot = LayoutInformation.GetLayoutSlot(group.Item.Button);
                return position.X >= slot.Left + slot.Width * .25 && position.X <= slot.Right - slot.Width * .25 &&
                    position.Y >= slot.Top && position.Y < slot.Bottom;
            });
        }

        void Highlight(DockItem? target)
        {
            if (target == highlighted) return;
            if (highlighted is not null) highlighted.Target = 1;
            highlighted = target;
            if (target is not null) target.Target = Magnify;
            StartRendering();
        }

        PointerDrag.Attach(item.Button, () => item.Icon, () =>
        {
            dragging = true;
            reordered = false;
            outsideSince = 0;
            DismissPreviews();
            dragSource = item.Button;
            Track(null);
        }, point =>
        {
            if (AwayFromDock(point))
            {
                if (outsideSince == 0) outsideSince = Environment.TickCount64;
            }
            else outsideSince = 0;
            bool onPlate = Contains(plate, point);
            var target = key is not null && Contains(recycle.Button, point) ? recycle : onPlate ? GroupAt(point).Item : null;
            Highlight(target);
            if (target is not null || !onPlate) { ClearReorder(); return; }
            var screen = new Point(point.X, point.Y);
            if (overflow.Visibility == Visibility.Visible)
            {
                double edge = scroll.PointFromScreen(screen).X;
                if (edge < 22) scroll.LineLeft();
                else if (edge > scroll.ActualWidth - 22) scroll.LineRight();
            }
            PreviewReorder(row.PointFromScreen(screen).X, false);
        }, (point, commit) =>
        {
            Highlight(null);
            dragging = false;
            ClearReorder();
            if (commit && IsVisible)
            {
                if (key is not null && Contains(recycle.Button, point)) Unpin(key);
                else if (Contains(plate, point))
                {
                    if (key is not null && GroupAt(point).Group is { } group && Candidate(key) is { } app) AddToGroup(group, app);
                    else CommitIconOrder(row.PointFromScreen(new Point(point.X, point.Y)).X, item, key);
                }
                else if (key is not null && outsideSince != 0 && Environment.TickCount64 - outsideSince >= 300 && AwayFromDock(point)) Unpin(key);
            }
            dragSource = null;
            if (reordered) { dropped = item.OrderId?.ToLowerInvariant(); layoutKey = ""; save(); }
        });

        bool AwayFromDock(Native.Point point)
        {
            if (!Native.GetWindowRect(Native.Handle(this), out var dock)) return false;
            var dpi = VisualTreeHelper.GetDpi(this);
            int horizontal = (int)Math.Ceiling(72 * dpi.DpiScaleX), vertical = (int)Math.Ceiling(72 * dpi.DpiScaleY);
            return point.X < dock.Left - horizontal || point.X >= dock.Right + horizontal ||
                point.Y < dock.Top - vertical || point.Y >= dock.Bottom + vertical;
        }
    }

    private void AttachWidgetDrag(FrameworkElement element, string key, Action start)
    {
        Point? press = null;
        element.PreviewMouseLeftButtonDown += (_, args) =>
        {
            press = null;
            for (var node = args.OriginalSource as DependencyObject; node is not null && node != element;
                node = node is Visual visual ? VisualTreeHelper.GetParent(visual) : LogicalTreeHelper.GetParent(node))
                if (node is ButtonBase) return; // Playback buttons and widget settings keep their normal click behavior.
            press = args.GetPosition(this);
            if (element is not ButtonBase && Mouse.Captured is null)
                Mouse.Capture(element, CaptureMode.SubTree);
        };
        element.PreviewMouseLeftButtonUp += (_, _) =>
        {
            press = null;
            if (element is not ButtonBase && Mouse.Captured == element) element.ReleaseMouseCapture();
        };
        element.PreviewMouseMove += (_, args) =>
        {
            if (dragging || press is not { } origin || args.LeftButton != MouseButtonState.Pressed) return;
            var here = args.GetPosition(this);
            if (Math.Abs(here.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(here.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            press = null;
            args.Handled = true;
            reordered = false;
            dragging = true;
            DismissPreviews();
            dragSource = element;
            Track(null);
            start();
            Mouse.Capture(null);
            double originalOpacity = element.Opacity;
            try
            {
                StartDragImage(element, origin);
                element.Opacity = .20;
                DragDrop.DoDragDrop(element, new DataObject(DockWidgetFormat, key), DragDropEffects.Move);
            }
            finally
            {
                dragging = false;
                dragSource = null;
                draggedImage = null;
                dragLayer.Children.Clear();
                element.Opacity = originalOpacity;
                ClearReorder();
                if (reordered) { dropped = element; layoutKey = ""; save(); }
            }
        };
        element.GiveFeedback += (_, _) => FollowDragImage();
    }

    private void StartDragImage(FrameworkElement source, Point press)
    {
        if (source.ActualWidth < 1 || source.ActualHeight < 1) return;
        var dpi = VisualTreeHelper.GetDpi(source);
        var image = new RenderTargetBitmap((int)Math.Ceiling(source.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(source.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(source);
        image.Freeze();
        dragOffset = TranslatePoint(press, source);
        draggedImage = new Image { Source = image, Width = source.ActualWidth, Height = source.ActualHeight, Opacity = .95 };
        dragLayer.Children.Add(draggedImage);
        FollowDragImage();
    }

    private void FollowDragImage()
    {
        if (draggedImage is null || !IsVisible || !Native.GetCursorPos(out var pointer)) return;
        var point = dragLayer.PointFromScreen(new Point(pointer.X, pointer.Y));
        Canvas.SetLeft(draggedImage, point.X - dragOffset.X);
        Canvas.SetTop(draggedImage, point.Y - dragOffset.Y - 3);
    }

    private string? ReadDraggedWidget(IDataObject data) =>
        dragging && data.GetDataPresent(DockWidgetFormat) ? data.GetData(DockWidgetFormat) as string : null;

    private FrameworkElement[] ReorderPeers(bool widget) => widget
        ? preferences.Widgets.Select(placement => widgetChrome.GetValueOrDefault(placement.Id))
            .OfType<FrameworkElement>().Where(view => view.Parent == row).ToArray()
        : items.Where(item => item.OrderId is not null).Select(item => (FrameworkElement)item.Button).ToArray();

    private FrameworkElement? ReorderTarget(double x, FrameworkElement[] peers) =>
        peers.FirstOrDefault(view => view != dragSource && x < LayoutInformation.GetLayoutSlot(view).Left + LayoutInformation.GetLayoutSlot(view).Width / 2);

    private void AppDragOver(object sender, DragEventArgs args)
    {
        bool valid = ReadDraggedWidget(args.Data) is not null;
        args.Effects = valid ? DragDropEffects.Move : DragDropEffects.None;
        args.Handled = true;
        if (!valid || dragSource is null) return;
        if (overflow.Visibility == Visibility.Visible)
        {
            double edge = args.GetPosition(scroll).X;
            if (edge < 22) scroll.LineLeft();
            else if (edge > scroll.ActualWidth - 22) scroll.LineRight();
        }
        PreviewReorder(args.GetPosition(row).X, true);
    }

    private void PreviewReorder(double position, bool widget)
    {
        var peers = ReorderPeers(widget);
        var target = ReorderTarget(position, peers);
        int from = row.Children.IndexOf(dragSource);
        if (from < 0) return;
        int to = target is not null ? row.Children.IndexOf(target) : peers.Length > 0 ? row.Children.IndexOf(peers[^1]) + 1 : 0;
        double width = LayoutInformation.GetLayoutSlot(dragSource).Width;
        for (int i = 0; i < row.Children.Count; i++)
        {
            double offset = i >= to && i < from ? width : i > from && i < to ? -width : 0;
            if (row.Children[i] is FrameworkElement view) Shift(view, offset);
        }
    }

    private void ClearReorder()
    {
        foreach (var view in row.Children.OfType<FrameworkElement>()) Shift(view, 0);
    }

    private static TranslateTransform? ShiftOf(FrameworkElement view) => view.RenderTransform is TransformGroup group
        ? group.Children.LastOrDefault() as TranslateTransform : view.RenderTransform as TranslateTransform;

    private static TranslateTransform EnsureShift(FrameworkElement view)
    {
        if (ShiftOf(view) is { } existing) return existing;
        var shift = new TranslateTransform();
        var transforms = new TransformGroup();
        if (view.RenderTransform != Transform.Identity) transforms.Children.Add(view.RenderTransform);
        transforms.Children.Add(shift);
        view.RenderTransform = transforms;
        return shift;
    }

    private static void Shift(FrameworkElement view, double offset)
    {
        if (offset == 0 && ShiftOf(view) is null) return;
        var shift = EnsureShift(view);
        double previous = (double)shift.GetAnimationBaseValue(TranslateTransform.XProperty);
        if (previous == offset) return;
        PointerDrag.Animate(shift, offset);
    }

    private void AppDrop(object sender, DragEventArgs args)
    {
        var widget = ReadDraggedWidget(args.Data);
        if (widget is null) return;
        args.Handled = true;
        args.Effects = CommitWidgetOrder(args.GetPosition(row).X, widget) ? DragDropEffects.Move : DragDropEffects.None;
    }

    private bool CommitWidgetOrder(double position, string widget)
    {
        var target = ReorderTarget(position, ReorderPeers(true));
        var placement = Placement(widget);
        if (placement is null) return false;
        var list = preferences.Widgets;
        int from = list.IndexOf(placement);
        var destination = target is null ? null : list.FirstOrDefault(item => widgetChrome.GetValueOrDefault(item.Id) == target);
        int to = destination is null ? list.Count : list.IndexOf(destination);
        if (from < to) to--;
        if (from == to) return true;
        list.RemoveAt(from);
        list.Insert(to, placement);
        reordered = true;
        return true;
    }

    private void CommitIconOrder(double position, DockItem source, string? key)
    {
        var target = ReorderTarget(position, ReorderPeers(false));
        var icons = items.Where(item => item.OrderId is not null).ToList();
        int previous = icons.IndexOf(source);
        icons.Remove(source);
        int index = target is null ? icons.Count : icons.FindIndex(item => item.Button == target);
        if (key is not null)
        {
            var pin = Candidate(key);
            if (pin is null || previous == index && IsPinned(key)) return;
            var pins = preferences.Pins;
            pins.Remove(pin);
            var next = icons.Skip(index).Select(item => item.OrderId)
                .FirstOrDefault(id => pins.Any(pin => AppOrderId(pin.AppKey).Equals(id, StringComparison.OrdinalIgnoreCase)));
            int pinIndex = next is null ? pins.Count : pins.FindIndex(pin => AppOrderId(pin.AppKey).Equals(next, StringComparison.OrdinalIgnoreCase));
            pins.Insert(pinIndex, pin);
        }
        else if (previous == index) return;
        icons.Insert(index, source);
        preferences.DockOrder = icons.Select(item => item.OrderId!).Concat(preferences.DockOrder)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        reordered = true;
    }

    private bool IsPinned(string key) => preferences.Pins.Any(pin => pin.AppKey.Equals(key, StringComparison.OrdinalIgnoreCase));

    private bool Unpin(string key)
    {
        if (preferences.Pins.RemoveAll(item => item.AppKey.Equals(key, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        preferences.DockOrder.RemoveAll(id => id.Equals(AppOrderId(key), StringComparison.OrdinalIgnoreCase));
        save();
        return true;
    }

    #endregion

    private async void CheckRecycleBin()
    {
        var now = Environment.TickCount64;
        if (recycleBusy || now < nextRecycleCheck) return;
        nextRecycleCheck = now + 6000;
        recycleBusy = true;
        try
        {
            var full = await System.Threading.Tasks.Task.Run(RecycleBin.Full);
            if (Dispatcher.HasShutdownStarted) return;
            if (recycleFull == full) return;
            recycleFull = full;
            var host = (Grid)recycle.Icon;
            host.Children.Clear();
            var icon = Icons.Trash(full);
            icon.Effect = Icons.IconShadow();
            host.Children.Add(icon);
        }
        finally { recycleBusy = false; }
    }

    private static void Launch(PinnedApp pin, string? shellLink)
    {
        if (!DesktopApps.Launch(shellLink ?? pin.Target)) MessageBox.Show($"Windows couldn’t open {pin.Name}.", "Midna", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
