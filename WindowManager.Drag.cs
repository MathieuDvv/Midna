using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Midna;

/// <summary>Dragging: a preview shows exactly where the window will land, and dropping it rearranges the display.</summary>
internal sealed partial class WindowManager
{
    /// <summary>Where a drop puts the window: beside another window, in its place, at a display edge or on an empty display.</summary>
    private readonly record struct Drop(Place Place, nint Target, Side? Side, bool Edge);

    private sealed class Drag(Managed managed, Native.Point origin, Native.Rect visible, Native.Rect outer, bool carried)
    {
        internal Managed Managed { get; } = managed;
        internal Native.Point Origin { get; } = origin;
        internal Native.Rect Visible { get; } = visible;
        internal Native.Rect Outer { get; } = outer;
        /// <summary>Midna moves the window itself, for a Windows key drag from anywhere inside it.</summary>
        internal bool Carried { get; } = carried;
        internal bool Moving, Resizing, Ended, Cancelled;
        internal Drop? Drop;
        internal Native.Rect Preview, Displaced;
    }

    private Drag? drag;
    private DropPreview? landing, displaced;

    /// <summary>Starts a drag from anywhere in a window; false leaves the click to the app.</summary>
    internal bool TryCarry(nint window)
    {
        if (stopped || paused || !Carriable(window)) return false;
        Post(() => BeginDrag(window, byKeyboardModifier: true));
        return true;
    }

    // Read on the input thread, so it only looks at a snapshot and quick window facts.
    private bool Carriable(nint window) => tiledNow.Contains(window) ||
        WindowSnapping.Movable(window) && (Native.WindowStyle(window) & Native.ToolWindow) == 0;

    internal void EndCarry() => Post(() => { if (drag is { Carried: true } carrying) EndDrag(carrying.Managed.Handle); });

    private void BeginDrag(nint window, bool byKeyboardModifier)
    {
        if (drag is not null || paused || system.Pointer() is not { } pointer) return;
        if (!windows.TryGetValue(window, out var managed))
        {
            if (!byKeyboardModifier) return;
            // A window outside the arrangement can still be carried, but never lands in it.
            uint owner = Native.GetWindowThreadProcessId(window, out uint process);
            managed = new Managed(window, process, owner);
        }
        else if (!managed.Floating && displays.All(display => display.Device != managed.Home.Display)) Release(managed);
        if (byKeyboardModifier && Native.IsZoomed(window)) ShowWindow(window, 9);
        if (!Native.GetWindowRect(window, out var outer) || !Native.TryVisibleBounds(window, out var visible)) return;
        if (byKeyboardModifier)
        {
            Native.SetForegroundWindow(window);
            if (!Inside(outer, pointer)) outer = outer.Offset(pointer.X - outer.Left - outer.Width / 2, pointer.Y - outer.Top - 20);
        }
        // Apps can need more room than when they opened, and the preview has to know.
        foreach (var tree in trees) if (tree.Key.Space == space) foreach (var tile in tree.Value.Tiles) if (!tile.Away) ReadMinimum(tile);
        _ = Follow(drag = new Drag(managed, pointer, visible, outer, byKeyboardModifier));
    }

    private void EndDrag(nint window)
    {
        if (drag?.Managed.Handle == window) drag.Ended = true;
    }

    private void CancelDrag()
    {
        if (drag is not null) drag.Cancelled = drag.Ended = true;
        drag = null;
        landing?.Dispose();
        displaced?.Dispose();
        landing = displaced = null;
    }

    private async Task Follow(Drag current)
    {
        long last = Stopwatch.GetTimestamp();
        try
        {
            while (!current.Ended && !stopped && Same(current.Managed))
            {
                double elapsed = Stopwatch.GetElapsedTime(last).TotalMilliseconds;
                last = Stopwatch.GetTimestamp();
                Step(current, Math.Min(elapsed, 50));
                if (!current.Carried && !InMoveLoop(current.Managed.Thread)) current.Ended = true; // The end event can get lost.
                await Task.Run(NextFrame);
            }
            if (stopped || current.Cancelled) return;
            Step(current, 0);
        }
        finally
        {
            if (drag == current) drag = null;
            landing?.Hide();
            displaced?.Hide();
        }
        Finish(current);
        Sync();
    }

    private static bool InMoveLoop(uint thread)
    {
        var state = new ThreadState { Size = Marshal.SizeOf<ThreadState>() };
        return !GetGUIThreadInfo(thread, ref state) || (state.Flags & 2) != 0;
    }

    private static void NextFrame()
    {
        long before = Stopwatch.GetTimestamp();
        if (DwmFlush() != 0 || Stopwatch.GetElapsedTime(before).TotalMilliseconds < .5) System.Threading.Thread.Sleep(5);
    }

    private void Step(Drag current, double elapsed)
    {
        if (system.Held(0x1B)) current.Cancelled = true;
        if (system.Pointer() is not { } pointer || !Native.TryVisibleBounds(current.Managed.Handle, out var visible)) return;
        if (current is { Moving: false, Resizing: false })
        {
            bool resized = visible.Width != current.Visible.Width || visible.Height != current.Visible.Height;
            if (!current.Carried && resized && !Native.IsZoomed(current.Managed.Handle) && !RestoredFromMaximized(current, visible)) current.Resizing = true;
            else if (Math.Abs(pointer.X - current.Origin.X) + Math.Abs(pointer.Y - current.Origin.Y) > 10) current.Moving = true;
            else return;
        }
        if (current.Resizing) { ResizeNeighbours(current, visible); return; }
        if (current.Carried)
        {
            var home = current.Cancelled ? current.Outer : current.Outer.Offset(pointer.X - current.Origin.X, pointer.Y - current.Origin.Y);
            Native.SetWindowPos(current.Managed.Handle, 0, home.Left, home.Top, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x0200 | 0x4000);
        }
        // Shift switches: an arranged window comes loose, and a loose one can be placed in the arrangement.
        bool shift = system.Held(0x10);
        bool arrange = current.Managed.Floating == shift && windows.ContainsKey(current.Managed.Handle) && !current.Managed.Refuses;
        var drop = arrange && !current.Cancelled ? Find(current, pointer) : null;
        if (drop != current.Drop)
        {
            current.Drop = drop;
            if (drop is { } chosen) (current.Preview, current.Displaced) = Rehearse(current.Managed, chosen);
        }
        Show(ref landing, current.Drop is null ? default : current.Preview, .46, visible);
        Show(ref displaced, current.Drop is null ? default : current.Displaced, .22, current.Displaced);

        void Show(ref DropPreview? preview, Native.Rect target, double strength, Native.Rect from)
        {
            if (target.Width <= 0) { preview?.FadeOut(elapsed); return; }
            (preview ??= new DropPreview()).Follow(target, from, strength, current.Managed.Handle, elapsed);
        }
    }

    // Dragging a maximized window by its title bar restores it first, which also changes its size.
    private static bool RestoredFromMaximized(Drag current, Native.Rect visible) =>
        visible.Width < current.Visible.Width && visible.Height < current.Visible.Height &&
        visible.Left != current.Visible.Left && visible.Right != current.Visible.Right;

    /// <summary>The drop under the pointer. Every point of a display leads somewhere, so there are no small targets to hit.</summary>
    private Drop? Find(Drag current, Native.Point pointer)
    {
        var display = displays.FirstOrDefault(display => Inside(display.Bounds, pointer));
        if (display is null) return null;
        var place = new Place(space, display.Device);
        var area = Area(display);
        var own = current.Managed.Tile;
        var others = trees.TryGetValue(place, out var tree) ? tree.Tiles.Where(tile => !tile.Away && tile != own && tile.Bounds.Width > 0).ToList() : [];
        if (others.Count == 0) return new(place, 0, null, false);
        pointer = new(Math.Clamp(pointer.X, area.Left, area.Right - 1), Math.Clamp(pointer.Y, area.Top, area.Bottom - 1));

        int edge = display.Pixels(26);
        if (others.Count + (own is not null && place == current.Managed.Home ? 1 : 0) > 1)
        {
            if (pointer.X - area.Left < edge) return new(place, 0, Side.Left, true);
            if (area.Right - pointer.X <= edge) return new(place, 0, Side.Right, true);
            if (area.Bottom - pointer.Y <= edge) return new(place, 0, Side.Bottom, true);
            if (pointer.Y - area.Top < edge / 2) return new(place, 0, Side.Top, true);
        }
        if (own is { Away: false } && place == current.Managed.Home && Inside(own.Bounds, pointer)) return new(place, own.Window, null, false);
        var target = others.MinBy(tile => Distance(tile.Bounds, pointer))!;
        double x = (pointer.X - target.Bounds.Left) / (double)target.Bounds.Width, y = (pointer.Y - target.Bounds.Top) / (double)target.Bounds.Height;
        bool wide = target.Bounds.Width >= display.Pixels(SmallestTileDip) * 2, tall = target.Bounds.Height >= display.Pixels(SmallestTileDip) * 2;
        // The middle trades places; the rest takes the nearest side.
        if (Math.Abs(x - .5) < .2 && Math.Abs(y - .5) < .2 || !wide && !tall) return new(place, target.Window, null, false);
        double across = wide ? Math.Min(x, 1 - x) : double.MaxValue, along = tall ? Math.Min(y, 1 - y) : double.MaxValue;
        return new(place, target.Window, across <= along ? x < .5 ? Side.Left : Side.Right : y < .5 ? Side.Top : Side.Bottom, false);
    }

    private static double Distance(Native.Rect area, Native.Point point) =>
        Math.Pow(Math.Max(0, Math.Max(area.Left - point.X, point.X - area.Right)), 2) + Math.Pow(Math.Max(0, Math.Max(area.Top - point.Y, point.Y - area.Bottom)), 2);

    /// <summary>Makes the change on a copy, so the preview is where the window really lands.</summary>
    private (Native.Rect Landing, Native.Rect Displaced) Rehearse(Managed managed, Drop drop)
    {
        var display = displays.First(display => display.Device == drop.Place.Display);
        var to = trees.TryGetValue(drop.Place, out var tree) ? tree.Copy() : new TileTree();
        bool same = managed.Tile is null || managed.Home == drop.Place;
        var from = same ? to : trees[managed.Home].Copy();
        var tile = Apply(from, to, from.Find(managed.Handle) ?? NewTile(managed.Handle), drop);
        to.Arrange(Area(display), display.Pixels(GapDip));
        if (!same && displays.FirstOrDefault(item => item.Device == managed.Home.Display) is { } source) from.Arrange(Area(source), source.Pixels(GapDip));
        bool swap = drop is { Target: not 0, Side: null } && drop.Target != managed.Handle && managed.Tile is not null;
        return (tile.Bounds, swap ? (from.Find(drop.Target) ?? to.Find(drop.Target))?.Bounds ?? default : default);
    }

    private static Tile Apply(TileTree from, TileTree to, Tile tile, Drop drop)
    {
        if (drop.Target == tile.Window) return tile;
        var target = drop.Target == 0 ? null : to.Find(drop.Target);
        if (target is not null && drop.Side is null && tile.Parent is not null) { TileTree.Swap(tile, target); return tile; }
        from.Remove(tile);
        if (target is not null) to.Split(tile, target, drop.Side ?? (target.Bounds.Width >= target.Bounds.Height ? Side.Right : Side.Bottom));
        else to.AddAtEdge(tile, drop.Side ?? (to.Root.Vertical ? Side.Bottom : Side.Right));
        return tile;
    }

    private void Finish(Drag current)
    {
        var managed = current.Managed;
        if (current.Cancelled || !Same(managed) || !windows.ContainsKey(managed.Handle)) return;
        if (current.Resizing) { dirty = true; return; }
        if (!current.Moving) return;
        if (current.Drop is { } drop)
        {
            if (drop.Target == managed.Handle) return;
            var to = Tree(drop.Place);
            var from = managed.Tile is null ? to : trees[managed.Home];
            var other = drop.Target != 0 && windows.TryGetValue(drop.Target, out var found) ? found : null;
            bool swap = other is not null && drop.Side is null && managed.Tile is not null;
            var home = managed.Home;
            managed.Tile = Apply(from, to, managed.Tile ?? NewTile(managed.Handle), drop);
            managed.Home = drop.Place;
            if (swap) other!.Home = home;
            lastFocus[drop.Place] = managed.Handle;
        }
        else if (!managed.Floating) Release(managed); // Shift: it stays loose where it was dropped.
        managed.Settled = managed.Target = default;
        dirty = true;
    }

    /// <summary>Neighbours give way while an edge is dragged, instead of jumping afterwards.</summary>
    private void ResizeNeighbours(Drag current, Native.Rect visible)
    {
        var managed = current.Managed;
        if (managed.Tile is not { Fullscreen: false } tile || managed.Home.Space != space || !trees.TryGetValue(managed.Home, out var tree) ||
            displays.FirstOrDefault(display => display.Device == managed.Home.Display) is not { } display) return;
        int gap = display.Pixels(GapDip), smallest = display.Pixels(SmallestTileDip);
        var area = Area(display);
        var place = tile.Bounds;
        bool changed = false;
        foreach (var (side, delta) in new[] { (Side.Left, visible.Left - place.Left), (Side.Right, visible.Right - place.Right),
            (Side.Top, visible.Top - place.Top), (Side.Bottom, visible.Bottom - place.Bottom) })
        {
            if (Math.Abs(delta) < 2) continue;
            changed |= tree.MoveEdge(tile, side, delta, gap, smallest);
            tree.Arrange(area, gap);
        }
        if (!changed) return;
        foreach (var other in tree.Tiles.ToArray()) // Put can take a window out of the tree.
            if (other != tile && !other.Away && windows.TryGetValue(other.Window, out var neighbour)) Put(neighbour, display);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadState { internal int Size, Flags; internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret; internal Native.Rect CaretBounds; }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref ThreadState state);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
}

/// <summary>
/// The translucent shape that glides to where a dragged window will land. It is a plain window with constant opacity,
/// so the compositor moves and blends it without anything being redrawn.
/// </summary>
internal sealed class DropPreview : System.Windows.Forms.NativeWindow, IDisposable
{
    private double left, top, right, bottom, opacity;
    private bool visible;
    private nint brush;

    internal DropPreview()
    {
        CreateHandle(new System.Windows.Forms.CreateParams
        {
            Caption = "Midna drop preview", Style = unchecked((int)0x80000000), // WS_POPUP
            ExStyle = 0x80000 | 0x20 | Native.ToolWindow | Native.NoActivate // Layered, click-through
        });
        int rounded = Native.RoundedCorners, color = Accent();
        Native.DwmSetWindowAttribute(Handle, 33, ref rounded, sizeof(int));
        int edge = Lighten(color);
        Native.DwmSetWindowAttribute(Handle, 34, ref edge, sizeof(int));
        brush = CreateSolidBrush(color);
    }

    internal void Follow(Native.Rect target, Native.Rect from, double strength, nint below, double elapsed)
    {
        if (!visible) (left, top, right, bottom, opacity) = (from.Left, from.Top, from.Right, from.Bottom, 0);
        double step = Motion.Enabled ? 1 - Math.Exp(-elapsed / 42) : 1;
        left += (target.Left - left) * step;
        top += (target.Top - top) * step;
        right += (target.Right - right) * step;
        bottom += (target.Bottom - bottom) * step;
        opacity += (strength - opacity) * step;
        Place(below);
    }

    internal void FadeOut(double elapsed)
    {
        if (!visible) return;
        opacity *= Math.Exp(-elapsed / 30);
        if (opacity < .02 || !Motion.Enabled) Hide();
        else SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(opacity * 255), 2);
    }

    private void Place(nint below)
    {
        SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(opacity * 255), 2);
        int x = (int)Math.Round(left), y = (int)Math.Round(top);
        Native.SetWindowPos(Handle, below, x, y, (int)Math.Round(right) - x, (int)Math.Round(bottom) - y, 0x0010 | 0x0200 | 0x0040);
        visible = true;
    }

    internal void Hide()
    {
        if (!visible) return;
        visible = false;
        Native.SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0080);
    }

    protected override void WndProc(ref System.Windows.Forms.Message message)
    {
        if (message.Msg == 0x0014 && GetClientRect(Handle, out var area)) // WM_ERASEBKGND
        {
            FillRect(message.WParam, ref area, brush);
            message.Result = 1;
            return;
        }
        base.WndProc(ref message);
    }

    // The user's Windows accent colour, as 0x00BBGGRR.
    private static int Accent() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int accent
        ? accent & 0xFFFFFF : 0xF67B2F;

    private static int Lighten(int color)
    {
        int Channel(int shift) { int value = color >> shift & 255; return value + (255 - value) / 2 << shift; }
        return Channel(0) | Channel(8) | Channel(16);
    }

    public void Dispose()
    {
        if (Handle != 0) DestroyHandle();
        if (brush != 0) DeleteObject(brush);
        brush = 0;
    }

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Native.Rect area);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc, ref Native.Rect area, nint brush);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(int color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
