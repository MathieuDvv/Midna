using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Midna;

internal abstract class ParsecControlOverlay : Overlay
{
    private Native.Rect previous;

    protected ParsecControlOverlay(string title) : base(title, true) => Topmost = false;

    protected nint FollowAbove(nint anchor, Native.Rect area, bool topmost)
    {
        bool pinChanged = Topmost != topmost;
        if (pinChanged) Topmost = topmost;
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        if (IsVisible && !pinChanged && area == previous && Native.GetWindow(anchor, 3) == handle) return handle;
        previous = area;
        PlaceAbove();
        if (!IsVisible)
        {
            Show();
            PlaceAbove();
        }
        return handle;

        void PlaceAbove()
        {
            nint predecessor = Native.GetWindow(anchor, 3); // GW_HWNDPREV
            uint flags = 0x0010 | 0x0200;
            if (predecessor == handle) flags |= 0x0004; // SWP_NOZORDER
            // Inserting after a topmost HWND would also promote a normal control.
            if (!topmost && predecessor != 0 && (Native.WindowStyle(predecessor) & Native.TopmostStyle) != 0) predecessor = 0;
            Native.SetWindowPos(handle, predecessor, area.Left, area.Top, area.Width, area.Height, flags);
        }
    }
}

internal sealed class ParsecResizeCorner : ParsecControlOverlay
{
    private readonly Native.Point direction;

    internal ParsecResizeCorner(nint target, Native.Point direction, Func<nint, Native.Point, Native.Point?, bool> beginDrag)
        : base("Midna Parsec resize corner")
    {
        this.direction = direction;
        Cursor = direction.X == direction.Y ? Cursors.SizeNWSE : Cursors.SizeNESW;
        AutomationProperties.SetName(this, "Resize Parsec window");
        var marker = new Border
        {
            Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Opacity = 0,
            Background = Theme.Muted, BorderBrush = Theme.PopupSurface, BorderThickness = new Thickness(1)
        };
        // A layered window needs a nonzero alpha in the resize hit area.
        Content = new Border { Background = Theme.Brush("#01000000"), Child = marker };
        MouseEnter += (_, _) => marker.Opacity = 1;
        MouseLeave += (_, _) => marker.Opacity = 0;
        IsVisibleChanged += (_, _) => { if (!IsVisible) marker.Opacity = 0; };
        PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (Native.GetCursorPos(out var pointer) && beginDrag(target, pointer, direction)) args.Handled = true;
        };
    }

    internal nint Follow(nint anchor, Native.Rect bounds, double scale, bool topmost)
    {
        int size = (int)Math.Round(20 * scale);
        int x = (direction.X < 0 ? bounds.Left : bounds.Right) - size / 2;
        int y = (direction.Y < 0 ? bounds.Top : bounds.Bottom) - size / 2;
        return FollowAbove(anchor, new Native.Rect(x, y, x + size, y + size), topmost);
    }
}

internal sealed class ParsecWindowDrag(Action<nint, Native.Rect> follow)
{
    private const uint MoveFlags = 0x0004 | 0x0010 | 0x0200 | 0x4000;
    private Native.Rect startBounds, followedBounds;
    private Native.Point startPointer, lastPointer;
    private Native.Point? resizeDirection;
    private uint thread, process;
    private int minWidth, minHeight;

    internal nint Target { get; private set; }
    internal bool Active => Target != 0;
    internal bool Resizing => Active && resizeDirection is not null;

    internal bool Begin(nint handle, Native.Point pointer, Native.Point? direction)
    {
        if (Active || !Native.GetWindowRect(handle, out startBounds)) return false;
        thread = Native.GetWindowThreadProcessId(handle, out process);
        if (thread == 0) return false;
        if (direction is not null)
        {
            if (!Native.GetClientRect(handle, out var client)) return false;
            minWidth = 320 + Math.Max(0, startBounds.Width - client.Width);
            minHeight = 200 + Math.Max(0, startBounds.Height - client.Height);
        }
        Target = handle;
        resizeDirection = direction;
        followedBounds = startBounds;
        startPointer = lastPointer = pointer;
        CompositionTarget.Rendering += Render;
        return true;
    }

    private void Render(object? sender, EventArgs args)
    {
        nint target = Target;
        if (Native.GetWindowThreadProcessId(target, out uint current) != thread || current != process ||
            !Native.IsWindowVisible(target) || Native.IsIconic(target) || Native.IsCloaked(target) || Native.IsZoomed(target))
        {
            Stop();
            return;
        }
        if (Native.GetCursorPos(out var pointer)) DragTo(pointer);
        // The move is posted to the viewer's thread. Align controls to the bounds Windows has applied.
        if (Native.GetWindowRect(target, out var area) && area != followedBounds)
        {
            followedBounds = area;
            follow(target, area);
        }
        if ((Native.GetAsyncKeyState(1) & 0x8000) == 0) Stop();
    }

    private void DragTo(Native.Point pointer)
    {
        if (pointer == lastPointer) return;
        int dx = pointer.X - startPointer.X, dy = pointer.Y - startPointer.Y;
        var area = resizeDirection is { } direction
            ? ResizeBounds(startBounds, direction, dx, dy, minWidth, minHeight)
            : startBounds.Offset(dx, dy);
        uint flags = resizeDirection is null ? MoveFlags | 0x0001 : MoveFlags;
        if (Native.SetWindowPos(Target, 0, area.Left, area.Top, area.Width, area.Height, flags))
            lastPointer = pointer;
    }

    private static Native.Rect ResizeBounds(Native.Rect rect, Native.Point direction, int dx, int dy, int minimumWidth, int minimumHeight) =>
        new(direction.X < 0 ? Math.Min(rect.Left + dx, rect.Right - minimumWidth) : rect.Left,
            direction.Y < 0 ? Math.Min(rect.Top + dy, rect.Bottom - minimumHeight) : rect.Top,
            direction.X > 0 ? Math.Max(rect.Right + dx, rect.Left + minimumWidth) : rect.Right,
            direction.Y > 0 ? Math.Max(rect.Bottom + dy, rect.Top + minimumHeight) : rect.Bottom);

    internal void Stop()
    {
        if (!Active) return;
        CompositionTarget.Rendering -= Render;
        Target = 0;
    }
}
