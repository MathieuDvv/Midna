using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Midna;

/// <summary>A glass widget the user placed on the desktop. X and Y are its top-left corner in screen pixels.</summary>
internal sealed class DesktopWidgetPlacement
{
    public string Id { get; set; } = "";
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool? Acrylic { get; set; }
    public WidgetOptions? Options { get; set; }

    internal bool UsesAcrylic(WidgetKind kind) =>
        Options?.Appearance?.Surface switch
        {
            "acrylic" => true,
            "solid" or "gradient" or "dynamic" or "clear" => false,
            _ => Acrylic ?? (kind.Design is null && !WidgetCatalog.IsImage(kind) && kind != WidgetCatalog.Clock && kind != WidgetCatalog.Calendar)
        };
}

/// <summary>Keeps the user's desktop widgets in their own windows, at the bottom of the window stack above the wallpaper.</summary>
internal sealed class DesktopWidgets : IDisposable
{
    private readonly Preferences preferences;
    private readonly Action save;
    private readonly Action<string?> openSettings;
    private readonly bool useAcrylic;
    private readonly Dictionary<string, DesktopWidgetWindow> shown = new(StringComparer.OrdinalIgnoreCase);

    internal DesktopWidgets(Preferences preferences, Action save, Action<string?> openSettings, bool useAcrylic)
    {
        this.preferences = preferences;
        this.save = save;
        this.openSettings = openSettings;
        this.useAcrylic = useAcrylic;
    }

    /// <summary>
    /// Shows the widgets in the settings and closes the ones that were removed. With <paramref name="single"/> it opens
    /// at most one and returns true while there are more, so opening several never blocks the shell for long.
    /// </summary>
    internal bool Sync(bool single = false)
    {
        var wanted = preferences.DesktopWidgets.Select(placement => (Placement: placement, Kind: WidgetCatalog.FindDesktop(placement.Id)))
            .Where(item => item.Kind is not null).ToArray();
        var byId = wanted.ToDictionary(item => item.Placement.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, window) in shown.ToArray())
        {
            if (byId.TryGetValue(id, out var item) && item.Kind is { } kind &&
                kind == window.Widget.Kind && (useAcrylic && item.Placement.UsesAcrylic(kind)) == window.Widget.UsesBackdrop &&
                (item.Placement.Options ?? WidgetOptions.Default) == window.Options) continue;
            window.Remove();
            shown.Remove(id);
        }
        for (int index = 0; index < wanted.Length; index++)
        {
            var (placement, catalogKind) = wanted[index];
            bool opened = false;
            if (!shown.TryGetValue(placement.Id, out var window))
            {
                opened = true;
                var kind = catalogKind!;
                bool acrylic = useAcrylic && placement.UsesAcrylic(kind);
                var options = placement.Options ?? WidgetOptions.Default;
                var widget = kind.Design is not null
                    ? new LiveDesktopWidget(kind, acrylic, options)
                    : WidgetCatalog.IsImage(kind) ? new DesktopImageWidget(kind, acrylic, options)
                    : GlassWidget.Create(kind.Id, desktop: true, acrylic: acrylic, options: options);
                if (widget is null) continue;
                widget.View.ApplyWidgetAppearance(options.Appearance ?? WidgetAppearance.Default);
                window = new DesktopWidgetWindow(widget, options, Moved, Remove, () => openSettings("widgets"),
                    useAcrylic ? () => Change(kind.Id, entry => entry.Acrylic = !acrylic) : null,
                    updated => Change(kind.Id, entry => entry.Options = updated),
                    current => shown.Values.Where(peer => peer != current && peer.IsVisible).Select(peer => peer.VisibleBounds));
                shown[placement.Id] = window;
                window.Show();
                window.SendToBottom();
            }
            window.MoveTo(Position(placement, index));
            if (single && opened) return true;
        }
        return false;
    }

    private Native.Point Position(DesktopWidgetPlacement placement, int index)
    {
        var displays = Native.Displays();
        if (placement.X is int x && placement.Y is int y && displays.Any(display => Contains(display.Bounds, x + 40, y + 40)))
            return new Native.Point(x, y);
        // Unplaced widgets stack down the left of the primary display, under the menu bar.
        var primary = displays.FirstOrDefault(display => display.IsPrimary) ?? displays.FirstOrDefault();
        if (primary is null) return new Native.Point(0, 0);
        var work = Native.WorkArea(primary);
        int left = work.Left + primary.Pixels(24), top = primary.Bounds.Top + primary.Pixels(MenuBar.HeightDip + 24);
        int rows = Math.Max(1, (work.Bottom - top + primary.Pixels(18)) / primary.Pixels(GlassWidget.HeightDip + 18));
        return new Native.Point(left + index / rows * primary.Pixels(GlassWidget.WidthDip + 18),
            top + index % rows * primary.Pixels(GlassWidget.HeightDip + 18));
    }

    private static bool Contains(Native.Rect area, int x, int y) => x >= area.Left && x < area.Right && y >= area.Top && y < area.Bottom;

    private void Moved(DesktopWidgetWindow window, Native.Point corner)
    {
        if (preferences.DesktopWidgets.FirstOrDefault(item => item.Id.Equals(window.Widget.Kind.Id, StringComparison.OrdinalIgnoreCase)) is not { } placement) return;
        placement.X = corner.X;
        placement.Y = corner.Y;
        save();
    }

    private void Remove(DesktopWidgetWindow window)
    {
        preferences.DesktopWidgets.RemoveAll(item => item.Id.Equals(window.Widget.Kind.Id, StringComparison.OrdinalIgnoreCase));
        save();
    }

    private void Change(string id, Action<DesktopWidgetPlacement> change)
    {
        if (preferences.DesktopWidgets.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { } placement) return;
        change(placement);
        save();
    }

    internal void Update(DateTime now)
    {
        foreach (var window in shown.Values) window.Widget.Update(now);
        RepairDesktopLayer();
    }

    internal void RepairDesktopLayer()
    {
        if (shown.Count == 0) return;
        var (behindDesktop, insertAfter) = ReadDesktopLayer();
        foreach (var window in shown.Values)
        {
            bool restored = window.KeepOnDesktop(behindDesktop, insertAfter);
            window.RefreshBackdrop(restored);
        }
    }

    private (HashSet<nint> Behind, nint InsertAfter) ReadDesktopLayer()
    {
        var behind = new HashSet<nint>();
        var shell = Native.GetShellWindow();
        nint above = Native.NotTopmost;
        bool crossedDesktop = false;
        Native.EnumWindows((window, _) =>
        {
            if (crossedDesktop) behind.Add(window);
            else if (Native.IsWindowVisible(window))
            {
                if (window == shell || Native.Class(window) == "WorkerW" && Native.FindWindowEx(window, 0, "SHELLDLL_DefView", null) != 0)
                    crossedDesktop = true;
                else if ((Native.WindowStyle(window) & Native.TopmostStyle) == 0) above = window;
            }
            return true;
        }, 0);
        return (behind, crossedDesktop ? above : 1);
    }

    /// <summary>Re-reads every widget's position, after the displays changed.</summary>
    internal void Refresh()
    {
        foreach (var window in shown.Values) window.Widget.View.Follow();
        Sync();
    }

    public void Dispose()
    {
        foreach (var window in shown.Values) window.Remove();
        shown.Clear();
    }
}

/// <summary>One desktop widget. It stays at the bottom of the window stack and snaps to nearby center guides.</summary>
internal sealed class DesktopWidgetWindow : Window
{
    private const double Inset = 18;
    private readonly Action<DesktopWidgetWindow, Native.Point> moved;
    private readonly Func<DesktopWidgetWindow, IEnumerable<DesktopAlignment.Rect>> peers;
    private readonly DesktopAlignment alignment = new();
    private Native.Point grab, origin, corner;
    private bool dragging, dragMoved, closingAllowed;
    private FilePreviewConnection.WidgetMaterial? material;
    private bool positioned;

    internal DesktopWidgetWindow(GlassWidget widget, WidgetOptions options, Action<DesktopWidgetWindow, Native.Point> moved, Action<DesktopWidgetWindow> remove,
        Action edit, Action? changeMaterial, Action<WidgetOptions> customize,
        Func<DesktopWidgetWindow, IEnumerable<DesktopAlignment.Rect>> peers)
    {
        Widget = widget;
        Options = options;
        this.moved = moved;
        this.peers = peers;
        Title = "Midna " + widget.Kind.Name;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = Theme.UiFont;
        Left = -32000;
        var frame = new Grid
        {
            Margin = new Thickness(Inset),
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = .25 }
        };
        frame.Children.Add(widget.View);
        Content = frame;
        var menu = Theme.Menu(widget.View, below: true);
        Theme.Add(menu, new MenuEntry("Edit Widgets…", edit, Glyph: ""));
        if (WidgetCustomizationMenu.Entry(widget.Kind, options, true, customize) is { } entry) Theme.Add(menu, entry);
        if (changeMaterial is not null && options.Appearance?.ReplacesSurface != true)
            Theme.Add(menu, new MenuEntry(widget.UsesBackdrop ? "Use Solid Color" : "Use Acrylic", changeMaterial));
        Theme.Add(menu, MenuEntry.Separator);
        Theme.Add(menu, new MenuEntry("Remove Widget", () => remove(this), Glyph: ""));
        widget.View.ContextMenu = menu;
        widget.View.PreviewMouseLeftButtonDown += StartDrag;
        widget.View.PreviewMouseMove += Drag;
        widget.View.PreviewMouseLeftButtonUp += EndDrag;
        widget.View.LostMouseCapture += (_, _) => FinishDrag();
        SourceInitialized += (_, _) =>
        {
            Native.MakeToolWindow(Native.Handle(this));
            HwndSource.FromHwnd(Native.Handle(this))?.AddHook(KeepInactive);
        };
        SizeChanged += (_, _) => RefreshBackdrop();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => RefreshBackdrop());
        Closing += (_, args) => args.Cancel = !closingAllowed;
    }

    internal GlassWidget Widget { get; }
    internal WidgetOptions Options { get; }
    internal DesktopAlignment.Rect VisibleBounds
    {
        get
        {
            var size = PopupDismissal.ElementBounds(Widget.View);
            return new(corner.X, corner.Y, corner.X + (size?.Width ?? 0), corner.Y + (size?.Height ?? 0));
        }
    }

    internal void MoveTo(Native.Point point)
    {
        if (positioned && point == corner) return;
        corner = point;
        positioned = true;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        int inset = (int)Math.Round(Inset * VisualTreeHelper.GetDpi(this).DpiScaleX);
        Native.SetWindowPos(handle, 0, point.X - inset, point.Y - inset, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x0200);
        Widget.View.Follow();
        RefreshBackdrop();
    }

    internal bool KeepOnDesktop(HashSet<nint> behindDesktop, nint insertAfter)
    {
        var handle = Native.Handle(this);
        if (handle == 0 || Native.IsCloaked(handle)) return false;
        bool hidden = !Native.IsWindowVisible(handle) || Native.IsIconic(handle);
        if (!hidden && !behindDesktop.Contains(handle)) return false;
        if (hidden) Native.ShowWindowAsync(handle, 4); // SW_SHOWNOACTIVATE
        Native.Restack(handle, insertAfter);
        return true;
    }

    internal void RefreshBackdrop(bool restoreDepth = false)
    {
        if (!Widget.UsesBackdrop) return;
        var handle = Native.Handle(this);
        if (SystemParameters.HighContrast)
        {
            material?.Dispose();
            material = null;
            Widget.View.UseLiveBackdrop(false);
            return;
        }
        if (!positioned || handle == 0 || PopupDismissal.ElementBounds(Widget.View) is not { Width: > 0, Height: > 0 } bounds) return;
        if (material is { IsAttached: false }) material = null;
        material ??= FilePreviewConnection.Current?.AttachWidget(handle, Widget.View.UseLiveBackdrop);
        material?.Move(Widget.View.BackdropBounds(bounds), (int)Math.Round(Widget.View.Radius * VisualTreeHelper.GetDpi(this).DpiScaleX), restoreDepth);
    }

    internal void Remove()
    {
        dragging = false;
        alignment.Dispose();
        Widget.Stop();
        material?.Dispose();
        material = null;
        closingAllowed = true;
        Close();
    }

    internal void SendToBottom() => Native.Restack(Native.Handle(this), 1);

    private static nint KeepInactive(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0021) // WM_MOUSEACTIVATE: never take focus from the app the user is in.
        {
            handled = true;
            return 3;
        }
        return 0;
    }

    private void StartDrag(object sender, MouseButtonEventArgs args)
    {
        if (args.OriginalSource is DependencyObject source && FindButton(source)) return;
        if (!Native.GetCursorPos(out grab)) return;
        origin = corner;
        dragMoved = false;
        dragging = Widget.View.CaptureMouse();
    }

    private static bool FindButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is System.Windows.Controls.Primitives.ButtonBase) return true;
            element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private void Drag(object sender, MouseEventArgs args)
    {
        if (!dragging || !Native.GetCursorPos(out var pointer)) return;
        int dx = pointer.X - grab.X, dy = pointer.Y - grab.Y;
        if (!dragMoved && Math.Max(Math.Abs(dx), Math.Abs(dy)) < 3) return;
        dragMoved = true;
        var proposed = VisibleBounds.At(new(origin.X + dx, origin.Y + dy));
        var snapped = alignment.Snap(new(pointer.X, pointer.Y), proposed, peers(this));
        MoveTo(new Native.Point(snapped.X, snapped.Y));
    }

    private void EndDrag(object sender, MouseButtonEventArgs args)
    {
        if (!dragging) return;
        Drag(sender, args);
        FinishDrag();
        Widget.View.ReleaseMouseCapture();
    }

    private void FinishDrag()
    {
        if (!dragging) return;
        dragging = false;
        alignment.Dispose();
        if (dragMoved && corner != origin) moved(this, corner);
    }
}
