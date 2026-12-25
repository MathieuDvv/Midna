using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Midna;

/// <summary>A widget the user placed in the dock, in dock order.</summary>
internal sealed class WidgetPlacement
{
    public string Id { get; set; } = "";
    public bool Compact { get; set; }
    public WidgetOptions? Options { get; set; }
}

internal interface IDockWidget
{
    WidgetKind Kind { get; }
    FrameworkElement View { get; }
    /// <summary>False while the widget has nothing to show, such as media controls with nothing playing.</summary>
    bool Available { get; }
    /// <summary>True while the widget is in the dock; widgets that poll stop when removed.</summary>
    bool Placed { get; set; }
    /// <summary>Compact widgets take the size of an app icon.</summary>
    bool Compact { get; set; }
    event Action? AvailabilityChanged;
    /// <summary>Raised when the widget opens or closes a panel; the dock stays put while one is open.</summary>
    event Action<bool>? PopupChanged;
    void Update(DateTime now);
    void Configure(WidgetOptions options) { }
}

internal static class WidgetCustomizationMenu
{
    internal static MenuEntry? Entry(WidgetKind kind, WidgetOptions options, bool desktop, Action<WidgetOptions> save)
    {
        var settings = WidgetCustomization.Settings(kind, options, desktop);
        return settings.Length == 0 ? null : new("Layout and content", Children: settings.Select(setting =>
            new MenuEntry(setting.Name, Children: setting.Choices.Select((choice, index) =>
                new MenuEntry(choice.Label, () => save(setting.Set(options, choice.Value)),
                    Glyph: index == setting.Selected(options) ? "\uE73E" : null)).ToArray())).ToArray(), Glyph: "\uE713");
    }
}

internal sealed class ClockWidget : IDockWidget
{
    private readonly ClockArt[] dials = [new() { Corner = 8 }, new() { Corner = 9, Alone = true }];
    private readonly DigitsArt digits = new() { Corner = 9, Alone = true };
    private readonly Grid alone = new();
    private readonly DockCard card;
    private readonly ToolTip tip;
    private WidgetOptions options = WidgetOptions.Default;

    internal ClockWidget()
    {
        digits.Visibility = Visibility.Collapsed;
        alone.Children.Add(dials[1]);
        alone.Children.Add(digits);
        View = card = new DockCard(WidgetPalette.For(Kind), 146, 18, dials[0], alone) { Background = Brushes.Transparent, Margin = new Thickness(4, 0, 4, 0) };
        tip = Theme.Tip(card, "Clock", PlacementMode.Top, 8);
        Update(DateTime.Now);
    }

    public WidgetKind Kind => WidgetCatalog.Clock;
    public FrameworkElement View { get; }
    public bool Available => true;
    public bool Placed { get; set; }
    public event Action? AvailabilityChanged { add { } remove { } }
    public event Action<bool>? PopupChanged { add { } remove { } }
    public bool Compact { get => card.Compact; set { if (card.Compact != value) card.Compact = value; } }

    public void Update(DateTime now)
    {
        now = options.ClockTime(now);
        bool utc = options.Content == "utc";
        foreach (var dial in dials) dial.Update(now);
        digits.Update(now);
        card.Show(now.ToString("t", CultureInfo.CurrentCulture), now.ToString("ddd d MMM", CultureInfo.CurrentCulture) + (utc ? " · UTC" : ""));
        string label = now.ToString("t", CultureInfo.CurrentCulture) + " · " + now.ToString("D", CultureInfo.CurrentCulture) + (utc ? " · UTC" : "");
        if (Equals(tip.Content, label)) return;
        tip.Content = label;
        System.Windows.Automation.AutomationProperties.SetName(card, label);
    }

    public void Configure(WidgetOptions value)
    {
        if (options == value) return;
        options = value;
        card.WordsOnly = value.Alternate;
        dials[1].Visibility = value.Alternate ? Visibility.Collapsed : Visibility.Visible;
        digits.Visibility = value.Alternate ? Visibility.Visible : Visibility.Collapsed;
        Update(DateTime.Now);
    }
}

/// <summary>
/// A panel that grows out of a dock widget: dark glass tinted by the widget, closed by clicking outside or on the widget again.
/// </summary>
internal sealed class WidgetPanel
{
    private readonly Popup popup;
    private readonly Border frame;
    private Action? stopWatching;
    private bool closing;

    internal event Action? Closing;
    internal event Action? Closed;

    internal WidgetPanel(FrameworkElement anchor, UIElement content, double width, Brush? surface = null, bool drawBorder = true)
    {
        frame = new Border
        {
            Width = width, CornerRadius = new CornerRadius(20), Child = content, Background = surface ?? Theme.Brush(WidgetCatalog.DockSurface),
            BorderBrush = drawBorder ? Theme.Brush(WidgetCatalog.DockStroke) : null, BorderThickness = new Thickness(drawBorder ? 1 : 0),
            Margin = new Thickness(16), RenderTransformOrigin = new Point(.5, 1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = .45 }
        };
        // Top placement works in DIPs; the window's bottom edge (the frame's shadow margin) sits above the anchor so the
        // widget below stays clickable and can close the panel again.
        popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Top, AllowsTransparency = true, StaysOpen = true, Child = frame,
            HorizontalOffset = (anchor.ActualWidth - (width + 32)) / 2, VerticalOffset = -8
        };
        popup.Closed += (_, _) => { stopWatching?.Invoke(); stopWatching = null; Closed?.Invoke(); };
    }

    internal bool IsOpen => popup.IsOpen;

    internal void Open()
    {
        popup.IsOpen = true;
        stopWatching = PopupDismissal.Watch(() => PopupDismissal.ElementBounds(frame),
            () => popup.PlacementTarget is FrameworkElement anchor ? PopupDismissal.ElementBounds(anchor) : null, Close);
        AnimateOpening(frame);
    }

    internal static void AnimateOpening(FrameworkElement frame)
    {
        if (!Motion.Enabled) return;
        frame.RenderTransformOrigin = new Point(.5, 1);
        var scale = new ScaleTransform(1, 1);
        frame.RenderTransform = scale;
        var grow = new DoubleAnimation(.88, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { Amplitude = .3, EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        frame.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
    }

    internal void Close() => Close(true);

    internal void Close(bool animate)
    {
        if (!popup.IsOpen) return;
        if (closing) { if (!animate) popup.IsOpen = false; return; }
        closing = true;
        Closing?.Invoke();
        if (!animate) { popup.IsOpen = false; return; }
        AnimateClosing(frame, () => popup.IsOpen = false);
    }

    internal static void AnimateClosing(FrameworkElement frame, Action finished)
    {
        if (!Motion.Enabled) { finished(); return; }
        var length = TimeSpan.FromMilliseconds(130);
        if (frame.RenderTransform is ScaleTransform { IsFrozen: false } scale)
        {
            // Sink back toward the widget it grew out of, from wherever an unfinished opening left it.
            var shrink = new DoubleAnimation(.95, length) { EasingFunction = Motion.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        }
        var fade = new DoubleAnimation(0, length) { EasingFunction = Motion.EaseOut };
        fade.Completed += (_, _) => finished();
        frame.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}

/// <summary>A single-line label that scrolls when its text does not fit, fading at the edges.</summary>
internal sealed class Marquee : Canvas
{
    private const double Gap = 36;
    private readonly TextBlock first, second;
    private readonly TranslateTransform shift = new();
    private string text = "";
    private readonly MotionLoop scrolling;
    private (double Width, double Text) laidOut;
    private (double Width, double PixelsPerDip)? measured;
    private bool endless = true, passing;
    private int pass;

    internal Marquee(double size, FontWeight weight)
    {
        first = Make();
        second = Make();
        Height = Math.Ceiling(size * 1.36);
        ClipToBounds = true;
        scrolling = new MotionLoop(this, Scroll, () =>
        {
            pass++;
            passing = false;
            shift.BeginAnimation(TranslateTransform.XProperty, null);
        });
        Children.Add(first);
        Children.Add(second);
        // Re-evaluate after every layout pass: the label can be measured while the dock is still sizing itself.
        LayoutUpdated += (_, _) =>
        {
            if (ActualWidth <= 0 || laidOut == (ActualWidth, TextWidth())) return;
            Restart();
        };

        TextBlock Make() => new()
        {
            FontFamily = Theme.UiFont, FontSize = size, FontWeight = weight, Foreground = Brushes.White, RenderTransform = shift,
            TextTrimming = TextTrimming.None
        };
    }

    internal string Text
    {
        get => text;
        set { if (text == value) return; text = value; measured = null; first.Text = second.Text = value; Restart(); }
    }

    /// <summary>Off lets the text finish its pass and rest, instead of scrolling for as long as it can be seen.</summary>
    internal bool Endless
    {
        get => endless;
        set
        {
            if (endless == value) return;
            endless = value;
            if (value && !passing) scrolling.Restart();
        }
    }

    internal Brush Foreground
    {
        set
        {
            WidgetChrome.BindInk(first, value);
            WidgetChrome.BindInk(second, value);
        }
    }

    private void Restart()
    {
        double width = TextWidth();
        laidOut = (ActualWidth, width);
        bool scrolls = ActualWidth > 0 && width > ActualWidth + .5;
        second.Visibility = scrolls ? Visibility.Visible : Visibility.Collapsed;
        SetLeft(second, width + Gap);
        OpacityMask = scrolls ? EdgeFade() : null;
        scrolling.Wanted = scrolls;
        scrolling.Restart();
    }

    private void Scroll()
    {
        double distance = laidOut.Text + Gap;
        int current = ++pass;
        passing = true;
        // Waiting to begin needs no frames, unlike holding the first position. The second copy ends where the first began.
        var slide = new DoubleAnimation(0, -distance, TimeSpan.FromSeconds(distance / 32))
        { BeginTime = TimeSpan.FromSeconds(2.2), FillBehavior = FillBehavior.Stop };
        Timeline.SetDesiredFrameRate(slide, Motion.LoopFrameRate);
        slide.Completed += (_, _) =>
        {
            if (current != pass) return;
            passing = false;
            if (endless) Scroll();
        };
        shift.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private double TextWidth()
    {
        if (text.Length == 0) return 0;
        // Every layout pass in the dock asks for this, so measure each title once per scale.
        double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (measured is { } known && known.PixelsPerDip == scale) return known.Width;
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(first.FontFamily, first.FontStyle, first.FontWeight, first.FontStretch), first.FontSize, Brushes.White, scale);
        double width = Math.Ceiling(formatted.WidthIncludingTrailingWhitespace);
        measured = (width, scale);
        return width;
    }

    private Brush EdgeFade()
    {
        double edge = Math.Min(.12, 14 / Math.Max(1, ActualWidth));
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        mask.GradientStops.Add(new GradientStop(Colors.Black, edge));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 1 - edge));
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        return mask;
    }
}

/// <summary>Three bouncing bars on a dark disc, shown on the compact tile while media plays.</summary>
internal sealed class Equalizer : Border
{
    private readonly ScaleTransform[] bars = new ScaleTransform[3];
    private readonly MotionLoop bouncing;
    private bool playing;

    internal Equalizer()
    {
        Width = Height = 17;
        CornerRadius = new CornerRadius(8.5);
        Background = Theme.Brush("#E6141416");
        BorderBrush = Theme.Brush("#40FFFFFF");
        BorderThickness = new Thickness(.6);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int index = 0; index < bars.Length; index++)
        {
            bars[index] = new ScaleTransform(1, .4);
            row.Children.Add(new Border
            {
                Width = 2, Height = 8, Margin = new Thickness(.6, 0, .6, 0), CornerRadius = new CornerRadius(1), Background = Brushes.White,
                RenderTransformOrigin = new Point(.5, 1), RenderTransform = bars[index], VerticalAlignment = VerticalAlignment.Bottom
            });
        }
        Child = row;
        Visibility = Visibility.Collapsed;
        bouncing = new MotionLoop(this, Bounce, () =>
        {
            foreach (var bar in bars) bar.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        });
    }

    internal bool Playing
    {
        set
        {
            if (playing == value) return;
            playing = value;
            Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            bouncing.Wanted = value;
        }
    }

    private void Bounce()
    {
        for (int index = 0; index < bars.Length; index++)
        {
            var bounce = new DoubleAnimation(.25, 1, TimeSpan.FromMilliseconds(320 + index * 110))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                BeginTime = TimeSpan.FromMilliseconds(index * 90)
            };
            Timeline.SetDesiredFrameRate(bounce, Motion.LevelFrameRate);
            bars[index].BeginAnimation(ScaleTransform.ScaleYProperty, bounce);
        }
    }
}
