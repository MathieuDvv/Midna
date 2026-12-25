using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Midna;

internal enum BarPanelKind { ControlCenter, Notifications }

/// <summary>
/// A panel that hangs from a menu bar button. The window reaches down to the bottom of the display and never moves or resizes;
/// its cards sit at the top, and the rest is empty and lets clicks through.
/// </summary>
internal abstract class BarPanel : Overlay
{
    private readonly StackPanel cards = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly double width;
    private Action? stopWatching;
    private nint returnFocus;
    private bool closing;
    private long lostFocusAt = -1000;

    protected BarPanel(string title, double width) : base(title, true)
    {
        this.width = width;
        ShowActivated = true;
        Content = cards;
        SourceInitialized += (_, _) => Native.AllowActivation(Native.Handle(this), true);
        Deactivated += (_, _) =>
        {
            if (IsOpen) lostFocusAt = Environment.TickCount64;
            Dismiss();
        };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            Dismiss(restoreFocus: true);
        };
        Closed += (_, _) => { stopWatching?.Invoke(); stopWatching = null; };
    }

    internal bool IsOpen => IsVisible && !closing;

    /// <summary>
    /// Pressing the button can take the focus from its panel, which closes it before the click arrives.
    /// That click was meant to close the panel, not to open it again.
    /// </summary>
    internal bool JustLostFocus => Environment.TickCount64 - lostFocusAt < 300;

    /// <summary>How tall the cards can get before the panel runs off the display, in DIP.</summary>
    protected double Room { get; private set; }

    internal void Present(FlyoutAnchor anchor)
    {
        var display = anchor.Display;
        returnFocus = Native.GetForegroundWindow();
        int height = display.Bounds.Bottom - anchor.Y - display.Pixels(8);
        Room = display.Dips(height);
        var area = anchor.Position(new Native.Rect(0, 0, display.Pixels(width), height));
        Build();
        Place(area);
        Show();
        Place(area);
        Activate();
        Native.TakeForeground(Native.Handle(this));
        stopWatching = PopupDismissal.Watch(() => PopupDismissal.ElementBounds(cards), () => anchor.Trigger, () => Dismiss());
        Motion.Enter(cards, fromAbove: true);
    }

    protected abstract void Build();

    protected virtual void Leaving() { }

    internal void Dismiss(bool restoreFocus = false)
    {
        if (closing || !IsVisible) return;
        closing = true;
        Leaving();
        if (restoreFocus && returnFocus != 0 && Native.IsWindowVisible(returnFocus)) Native.SetForegroundWindow(returnFocus);
        if (!Motion.Enabled) { Close(); return; }
        IsHitTestVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(Motion.HoverMilliseconds)) { EasingFunction = Motion.EaseOut };
        fade.Completed += (_, _) => Close();
        cards.BeginAnimation(OpacityProperty, fade);
    }

    protected Border Card(UIElement content, Thickness padding)
    {
        var card = new Border
        {
            Child = content, Padding = padding, CornerRadius = new CornerRadius(18), Background = Theme.PopupSurface,
            BorderBrush = Theme.PopupStroke, BorderThickness = new Thickness(1), Margin = new Thickness(0, cards.Children.Count == 0 ? 0 : 8, 0, 0)
        };
        cards.Children.Add(card);
        return card;
    }

    /// <summary>A row or tile that highlights as a whole under the pointer.</summary>
    protected static Button Surface(UIElement content, string name, Action click, double radius = 13, Brush? fill = null)
    {
        var back = new Border { CornerRadius = new CornerRadius(radius), Background = fill ?? Brushes.Transparent, Child = content };
        var button = Theme.Button(back, name, ButtonLook.Plain);
        button.Focusable = true;
        button.Padding = new Thickness(0);
        button.Foreground = Theme.Text;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Stretch;
        button.FocusVisualStyle = Theme.PanelFocus(radius);
        button.MouseEnter += (_, _) => back.Background = fill is null ? Theme.PopupItem : Theme.PopupSelection;
        button.MouseLeave += (_, _) => back.Background = fill ?? Brushes.Transparent;
        button.Click += (_, _) => click();
        return button;
    }

    protected static Button TextButton(string text, Action click, string? name = null)
    {
        var label = Theme.Label(text, 12, true);
        label.Foreground = Theme.PopupFocus;
        label.Margin = new Thickness(9, 5, 9, 6);
        return Surface(label, name ?? text, click, 8);
    }

    protected static Button GlyphButton(string glyph, string name, Action click)
    {
        var symbol = Theme.Symbol(glyph, 12, Theme.Text);
        symbol.Width = symbol.Height = 28;
        symbol.TextAlignment = TextAlignment.Center;
        symbol.Padding = new Thickness(0, 8, 0, 0);
        var button = Surface(symbol, name, click, 8);
        button.ToolTip = name;
        return button;
    }

    protected static ScrollViewer Scroller(UIElement content)
    {
        var viewer = new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        };
        viewer.Resources[typeof(ScrollBar)] = Theme.PopupScrollBar;
        return viewer;
    }
}

/// <summary>A thick slider with its icon inside. Drag anywhere on it, scroll over it, or use the arrow keys.</summary>
internal sealed class PanelSlider : Slider
{
    private const double Thick = 32;
    private readonly TextBlock glyph;
    private Border? fill;
    private bool setting;

    /// <summary>Raised only when the person changes the value.</summary>
    internal event Action<double>? Moved;

    internal PanelSlider(string name)
    {
        Maximum = 1;
        SmallChange = .02;
        LargeChange = .1;
        Height = Thick;
        Cursor = Cursors.Hand;
        FocusVisualStyle = Theme.PanelFocus(Thick / 2);
        AutomationProperties.SetName(this, name);
        glyph = Theme.Symbol("", 15, Theme.PopupSurface);
        var track = new FrameworkElementFactory(typeof(Border), "Track");
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(Thick / 2));
        track.SetValue(Border.BackgroundProperty, Theme.PopupItem);
        var bar = new FrameworkElementFactory(typeof(Border), "Fill");
        bar.SetValue(Border.CornerRadiusProperty, new CornerRadius(Thick / 2));
        bar.SetValue(Border.BackgroundProperty, Theme.PopupFocus);
        bar.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        track.AppendChild(bar);
        Template = new ControlTemplate(typeof(Slider)) { VisualTree = track };
        SizeChanged += (_, _) => Draw();
    }

    internal string Glyph { set => glyph.Text = value; }
    internal bool Dragging => IsMouseCaptured;

    /// <summary>Follows a change made elsewhere.</summary>
    internal void Follow(double value)
    {
        if (Dragging) return;
        setting = true;
        try { Value = value; }
        finally { setting = false; }
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        fill = GetTemplateChild("Fill") as Border;
        if (fill is null) return;
        glyph.HorizontalAlignment = HorizontalAlignment.Left;
        glyph.Margin = new Thickness(9, 0, 0, 0);
        fill.Child = glyph;
        Draw();
    }

    protected override void OnValueChanged(double before, double value)
    {
        base.OnValueChanged(before, value);
        Draw();
        if (!setting) Moved?.Invoke(value);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs args)
    {
        args.Handled = true;
        Focus();
        CaptureMouse();
        Point(args);
    }

    protected override void OnMouseMove(MouseEventArgs args) { if (Dragging) Point(args); }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs args)
    {
        args.Handled = true;
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs args)
    {
        args.Handled = true;
        Value += args.Delta / 120.0 * SmallChange;
    }

    private void Point(MouseEventArgs args)
    {
        double half = Thick / 2, room = ActualWidth - Thick;
        if (room > 0) Value = Math.Clamp((args.GetPosition(this).X - half) / room, 0, 1);
    }

    private void Draw()
    {
        // Even at zero there is a full circle, which carries the icon.
        if (fill is not null && ActualWidth > Thick) fill.Width = Thick + (ActualWidth - Thick) * Value;
    }
}
