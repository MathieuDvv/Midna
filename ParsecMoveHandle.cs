using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Midna;

internal sealed class ParsecMoveHandle : ParsecControlOverlay
{
    private readonly Button pin;
    private bool pinned;
    private nint target;

    internal ParsecMoveHandle(Func<nint, Native.Point, Native.Point?, bool> beginDrag, Action togglePin,
        Action<nint> minimize, Action<nint> close)
        : base("Midna Parsec move handle")
    {
        var row = new Grid { Margin = new Thickness(3, 1, 3, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        var grip = new Border
        {
            Background = Theme.Brush("#01000000"), Cursor = Cursors.SizeAll,
            Child = new Border { Background = Theme.Muted, Width = 24, Height = 3, CornerRadius = new CornerRadius(2) }
        };
        AutomationProperties.SetName(grip, "Move Parsec window");
        Grid.SetColumn(grip, 1);
        pin = ControlButton("Pin above other windows", "\uE718");
        pin.Click += (_, _) => { if (target != 0) togglePin(); };
        var minimizeButton = ControlButton("Minimize Parsec window", "\uE921");
        minimizeButton.Click += (_, _) => { if (target != 0) minimize(target); };
        Grid.SetColumn(minimizeButton, 2);
        var closeButton = ControlButton("Close Parsec window", "\uE711");
        closeButton.Click += (_, _) => { if (target != 0) close(target); };
        Grid.SetColumn(closeButton, 3);
        row.Children.Add(pin);
        row.Children.Add(grip);
        row.Children.Add(minimizeButton);
        row.Children.Add(closeButton);
        Content = new Border
        {
            Background = Theme.PopupSurface,
            BorderBrush = Theme.PopupStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Child = row
        };
        grip.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (Native.GetCursorPos(out var pointer) && beginDrag(target, pointer, null)) args.Handled = true;
        };
    }

    private static Button ControlButton(string name, string glyph)
    {
        var button = Theme.Button(Theme.Symbol(glyph, 11, Theme.Text), name, ButtonLook.Rounded);
        button.Padding = new Thickness(0);
        button.Focusable = false;
        button.ToolTip = name;
        return button;
    }

    private void UpdatePin(bool value)
    {
        if (pinned == value) return;
        pinned = value;
        string name = value ? "Unpin from the top" : "Pin above other windows";
        AutomationProperties.SetName(pin, name);
        pin.ToolTip = name;
        pin.Content = Theme.Symbol(value ? "\uE77A" : "\uE718", 11, Theme.Text);
        pin.Background = value ? Theme.PopupItem : System.Windows.Media.Brushes.Transparent;
    }

    internal bool IsFor(nint window) => IsVisible && target == window;

    internal static bool CanReveal(nint target, Native.Rect bounds, Native.Point pointer, double scale, ParsecMoveHandle? current)
    {
        bool following = current?.IsFor(target) == true;
        if (following && Native.RootWindowAt(pointer) == Native.Handle(current!)) return true;
        int reach = (int)Math.Round((following ? 38 : 10) * scale);
        int inside = (int)Math.Round(14 * scale);
        if (pointer.X < bounds.Left || pointer.X >= bounds.Right || pointer.Y < bounds.Top - reach ||
            pointer.Y >= bounds.Top + inside) return false;
        var probe = new Native.Point(pointer.X, Math.Max(pointer.Y, bounds.Top + 1));
        return Native.RootWindowAt(probe) == target;
    }

    internal void Follow(nint window, nint anchorWindow, Native.Rect bounds, bool pinEnabled)
    {
        target = window;
        UpdatePin(pinEnabled);
        double scale = Math.Max(96, Native.GetDpiForWindow(target)) / 96.0;
        int width = (int)Math.Round(141 * scale), height = (int)Math.Round(27 * scale);
        int gap = (int)Math.Round(5 * scale);
        int center = bounds.Left + bounds.Width / 2;
        var anchor = new Native.Point(center, bounds.Top);
        var work = Native.WorkArea(Native.MonitorFromPoint(anchor, 2), bounds);
        int left = Math.Clamp(center - width / 2, work.Left, Math.Max(work.Left, work.Right - width));
        int top = Math.Clamp(bounds.Top - gap - height, work.Top, Math.Max(work.Top, work.Bottom - height));
        FollowAbove(anchorWindow, new Native.Rect(left, top, left + width, top + height),
            (Native.WindowStyle(target) & Native.TopmostStyle) != 0);
    }

    internal void Dismiss()
    {
        if (IsVisible) Hide();
        target = 0;
    }
}
