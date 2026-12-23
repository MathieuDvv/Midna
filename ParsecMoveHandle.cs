using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Midna;

internal sealed class ParsecMoveHandle : ParsecControlOverlay
{
    private const int ToolbarHeight = 27;
    private const int VolumePanelHeight = 29;
    private readonly Button pin;
    private readonly Border grip;
    private readonly Button volumeButton;
    private readonly Grid volumePanel;
    private readonly Slider volumeSlider;
    private readonly TextBlock volumeLabel = Theme.Label("0%", 11);
    private bool pinned;
    private bool syncingVolume;
    private int? shownVolume;
    private nint target;

    internal ParsecMoveHandle(Func<nint, Native.Point, Native.Point?, bool> beginDrag, Action togglePin,
        Action<nint> minimize, Action<nint> close, Func<nint, bool> toggleFullscreen)
        : base("Midna Parsec move handle")
    {
        var row = new Grid { Margin = new Thickness(3, 1, 3, 1), Height = ToolbarHeight - 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        grip = new Border
        {
            Background = Theme.Brush("#01000000"), Cursor = Cursors.SizeAll,
            Child = new Border { Background = Theme.Muted, Width = 24, Height = 3, CornerRadius = new CornerRadius(2) }
        };
        AutomationProperties.SetName(grip, "Move Parsec window");
        Grid.SetColumn(grip, 2);
        pin = ControlButton("Pin above other windows", "\uE718");
        pin.Click += (_, _) => { if (target != 0) togglePin(); };
        volumeButton = ControlButton("Capture volume", "\uE767");
        volumeButton.Width = 25;
        volumeButton.Visibility = Visibility.Collapsed;
        volumeButton.IsEnabled = false;
        volumeButton.ToolTip = "Capture audio unavailable";
        ToolTipService.SetShowOnDisabled(volumeButton, true);
        Grid.SetColumn(volumeButton, 1);
        var minimizeButton = ControlButton("Minimize Parsec window", "\uE921");
        minimizeButton.Click += (_, _) => { if (target != 0) minimize(target); };
        Grid.SetColumn(minimizeButton, 3);
        var closeButton = ControlButton("Close Parsec window", "\uE711");
        closeButton.Click += (_, _) => { if (target != 0) close(target); };
        Grid.SetColumn(closeButton, 4);
        row.Children.Add(pin);
        row.Children.Add(volumeButton);
        row.Children.Add(grip);
        row.Children.Add(minimizeButton);
        row.Children.Add(closeButton);

        volumePanel = new Grid { Height = VolumePanelHeight, Margin = new Thickness(9, 0, 9, 0), Visibility = Visibility.Collapsed };
        volumePanel.ColumnDefinitions.Add(new ColumnDefinition());
        volumePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35) });
        volumeSlider = new Slider
        {
            Maximum = 100, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 10,
            IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(volumeSlider, "Capture volume");
        volumeSlider.ValueChanged += (_, args) =>
        {
            int level = (int)args.NewValue;
            volumeLabel.Text = $"{level}%";
            if (!syncingVolume && shownVolume is not null && StreamViewer.IsViewer(target))
                Native.PostMessage(target, (int)CaptureWindowControl.SetVolumeMessage, level, 0);
        };
        volumeLabel.VerticalAlignment = VerticalAlignment.Center;
        volumeLabel.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(volumeLabel, 1);
        volumePanel.Children.Add(volumeSlider);
        volumePanel.Children.Add(volumeLabel);
        volumeButton.Click += (_, _) =>
        {
            volumePanel.Visibility = volumePanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (volumePanel.Visibility == Visibility.Visible && shownVolume is int level) SyncSlider(level);
        };
        var content = new StackPanel();
        content.Children.Add(row);
        content.Children.Add(volumePanel);
        Content = new Border
        {
            Background = Theme.PopupSurface,
            BorderBrush = Theme.PopupStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Child = content
        };
        grip.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (args.ClickCount == 2 && toggleFullscreen(target))
            {
                args.Handled = true;
                return;
            }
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

    private void UpdateVolume(int? level)
    {
        if (shownVolume != level)
        {
            shownVolume = level;
            volumeButton.IsEnabled = level is not null;
            volumeButton.ToolTip = level is int value ? $"Capture volume · {value}%" : "Capture audio unavailable";
            volumeButton.Content = Theme.Symbol(level == 0 ? "\uE74F" : "\uE767", 11, Theme.Text);
        }
        if (level is null) volumePanel.Visibility = Visibility.Collapsed;
        else if (volumePanel.Visibility == Visibility.Visible && !volumeSlider.IsMouseCaptureWithin) SyncSlider(level.Value);
    }

    private void SyncSlider(int level)
    {
        if (volumeSlider.Value == level) return;
        syncingVolume = true;
        volumeSlider.Value = level;
        syncingVolume = false;
    }

    internal bool IsFor(nint window) => IsVisible && target == window;

    internal static bool CanReveal(nint target, Native.Rect bounds, Native.Point pointer, double scale, ParsecMoveHandle? current)
    {
        bool following = current?.IsFor(target) == true;
        if (following && (current!.volumeSlider.IsMouseCaptureWithin || Native.RootWindowAt(pointer) == Native.Handle(current))) return true;
        int reach = (int)Math.Round((following ? 38 : 10) * scale);
        int inside = (int)Math.Round(14 * scale);
        if (pointer.X < bounds.Left || pointer.X >= bounds.Right || pointer.Y < bounds.Top - reach ||
            pointer.Y >= bounds.Top + inside) return false;
        var probe = new Native.Point(pointer.X, Math.Max(pointer.Y, bounds.Top + 1));
        return Native.RootWindowAt(probe) == target;
    }

    internal void Follow(nint window, nint anchorWindow, Native.Rect bounds, bool pinEnabled, bool captureViewer)
    {
        if (target != window) volumePanel.Visibility = Visibility.Collapsed;
        target = window;
        UpdatePin(pinEnabled);
        bool fullscreen = captureViewer && CaptureWindowControl.IsFullscreen(window);
        grip.Cursor = fullscreen ? Cursors.Hand : Cursors.SizeAll;
        AutomationProperties.SetName(grip, captureViewer
            ? fullscreen ? "Double-click to exit fullscreen" : "Move capture window or double-click for fullscreen"
            : "Move Parsec window");
        volumeButton.Visibility = captureViewer ? Visibility.Visible : Visibility.Collapsed;
        UpdateVolume(captureViewer ? CaptureWindowControl.ReadVolume(window) : null);
        double scale = Math.Max(96, Native.GetDpiForWindow(target)) / 96.0;
        int width = (int)Math.Round((captureViewer ? 166 : 141) * scale);
        int toolbarHeight = (int)Math.Round(ToolbarHeight * scale);
        int height = volumePanel.Visibility == Visibility.Visible
            ? (int)Math.Round((ToolbarHeight + VolumePanelHeight) * scale) : toolbarHeight;
        int gap = (int)Math.Round(5 * scale);
        int center = bounds.Left + bounds.Width / 2;
        var anchor = new Native.Point(center, bounds.Top);
        var work = fullscreen ? bounds : Native.WorkArea(Native.MonitorFromPoint(anchor, 2), bounds);
        int left = Math.Clamp(center - width / 2, work.Left, Math.Max(work.Left, work.Right - width));
        int top = Math.Clamp(bounds.Top - gap - toolbarHeight, work.Top, Math.Max(work.Top, work.Bottom - height));
        FollowAbove(anchorWindow, new Native.Rect(left, top, left + width, top + height),
            (Native.WindowStyle(target) & Native.TopmostStyle) != 0);
    }

    internal void Dismiss()
    {
        if (IsVisible) Hide();
        volumePanel.Visibility = Visibility.Collapsed;
        target = 0;
    }
}
