using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Midna;

internal sealed class WidgetMeter : FrameworkElement
{
    private double fraction;
    private readonly Brush track;
    private readonly Brush accent;
    private readonly bool perimeter;
    private bool circular;
    private double radius;

    internal WidgetMeter(Brush track, Brush accent, bool perimeter)
    {
        this.track = track;
        this.accent = accent;
        this.perimeter = perimeter;
        IsHitTestVisible = false;
    }

    internal double Radius
    {
        set { radius = value; InvalidateVisual(); }
    }

    internal bool Circular
    {
        set { if (circular != value) { circular = value; InvalidateVisual(); } }
    }

    internal double Fraction
    {
        set
        {
            if (fraction == value) return;
            fraction = Math.Clamp(value, 0, 1);
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        if (!perimeter)
        {
            var bounds = new Rect(0, 0, width, height);
            var ink = FollowsInk ? WidgetChrome.Ink(this, accent) : accent;
            if (ink != accent)
            {
                drawing.PushOpacity(.24);
                drawing.DrawRoundedRectangle(ink, null, bounds, radius, radius);
                drawing.Pop();
            }
            else if (!IsWidgetSurface || !WidgetChrome.Appearance(this).ReplacesSurface)
                drawing.DrawRoundedRectangle(track, null, bounds, radius, radius);
            if (fraction == 0) return;
            drawing.PushClip(new RectangleGeometry(new Rect(0, 0, width * fraction, height)));
            drawing.DrawRoundedRectangle(ink, null, bounds, radius, radius);
            drawing.Pop();
            return;
        }
        if (width <= 4 || height <= 4) return;
        if (circular)
        {
            DrawRing(drawing, new Point(width / 2, height / 2), Math.Min(width, height) / 2 - 2, fraction, track, accent, 2.5);
            return;
        }

        DrawOutline(drawing, new Rect(1, 1, width - 2, height - 2), radius - 1, fraction, track, accent, 2);
    }

    /// <summary>Draws progress around a rounded rectangle, clockwise from the middle of its top edge.</summary>
    internal static void DrawOutline(DrawingContext drawing, Rect area, double radius, double fraction, Brush track, Brush accent, double stroke)
    {
        double r = Math.Clamp(radius, 0, Math.Min(area.Width, area.Height) / 2);
        var size = new Size(r, r);
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            path.BeginFigure(new Point(area.X + area.Width / 2, area.Top), false, true);
            path.LineTo(new Point(area.Right - r, area.Top), true, false);
            path.ArcTo(new Point(area.Right, area.Top + r), size, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(area.Right, area.Bottom - r), true, false);
            path.ArcTo(new Point(area.Right - r, area.Bottom), size, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(area.Left + r, area.Bottom), true, false);
            path.ArcTo(new Point(area.Left, area.Bottom - r), size, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(area.Left, area.Top + r), true, false);
            path.ArcTo(new Point(area.Left + r, area.Top), size, 0, false, SweepDirection.Clockwise, true, true);
        }
        drawing.DrawGeometry(null, new Pen(track, stroke), outline);
        if (fraction <= 0) return;
        var pen = new Pen(accent, stroke) { DashCap = PenLineCap.Round };
        if (fraction < 1)
        {
            double length = (2 * (area.Width + area.Height - 4 * r) + 2 * Math.PI * r) / stroke;
            pen.DashStyle = new DashStyle([length * fraction, length], 0);
        }
        drawing.DrawGeometry(null, pen, outline);
    }

    internal bool IsWidgetSurface { get; init; }

    /// <summary>Draws in the text color the user chose for the widget, when there is one.</summary>
    internal bool FollowsInk { get; init; }

    internal static void DrawRing(DrawingContext drawing, Point center, double radius, double fraction, Brush track, Brush accent, double stroke)
    {
        drawing.DrawEllipse(null, new Pen(track, stroke), center, radius, radius);
        if (fraction <= 0) return;
        var pen = new Pen(accent, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (fraction >= 1)
        {
            drawing.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        double angle = fraction * Math.PI * 2;
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            ctx.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            ctx.ArcTo(new Point(center.X + Math.Sin(angle) * radius, center.Y - Math.Cos(angle) * radius),
                new Size(radius, radius), 0, fraction > .5, SweepDirection.Clockwise, true, false);
        }
        drawing.DrawGeometry(null, pen, path);
    }
}

internal sealed class WidgetDesignView : Grid
{
    private readonly WidgetDesign design;
    private readonly WidgetMeter meter;
    private readonly WidgetMeter outline;
    private readonly Border outlineBackground;
    private readonly TextBlock value, caption;
    private readonly ToolTip tip;
    private bool compact, alternate;

    internal WidgetDesignView(WidgetKind kind, bool desktop, bool acrylic = false)
    {
        design = kind.Design!;
        Background = Brushes.Transparent;
        Brush ink = acrylic ? Brushes.White : Theme.Brush(WidgetCatalog.Color(design.Foreground, "#171520"));
        Brush accent = Theme.Brush(kind.Accent);
        if (acrylic)
        {
            accent = accent.Clone();
            accent.Opacity = .32;
            accent.Freeze();
        }
        meter = new WidgetMeter(acrylic ? Brushes.Transparent : Theme.Brush(kind.Shade), accent, perimeter: false)
        {
            Radius = Math.Clamp(design.Radius, 0, 25), IsWidgetSurface = true
        };
        Children.Add(meter);
        double radius = Math.Clamp(design.Radius, 0, 25);
        outlineBackground = new Border { Background = acrylic ? Brushes.Transparent : Theme.Brush(kind.Shade),
            CornerRadius = new CornerRadius(radius), Visibility = Visibility.Collapsed };
        WidgetChrome.BindLayer(outlineBackground, Border.BackgroundProperty, outlineBackground.Background);
        Children.Add(outlineBackground);
        outline = new WidgetMeter(Theme.Brush("#30808080"), accent, perimeter: true)
        { Radius = radius, Visibility = Visibility.Collapsed };
        Children.Add(outline);
        value = Theme.Label("", desktop ? 58 : 22, true);
        caption = Theme.Label("", desktop ? 14 : 10);
        WidgetChrome.BindInk(value, ink);
        WidgetChrome.BindInk(caption, ink);
        value.TextTrimming = caption.TextTrimming = TextTrimming.CharacterEllipsis;
        var labels = new StackPanel { Margin = new Thickness(desktop ? 20 : 8, 0, desktop ? 20 : 8, 0), VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(value);
        labels.Children.Add(caption);
        Children.Add(labels);
        tip = Theme.Tip(this, kind.Name);
        if (!desktop) Width = Math.Clamp(design.Width, 72, 280);
        Update(DateTime.Now);
    }

    internal void SetCompact(bool compact)
    {
        this.compact = compact;
        Width = compact ? Icons.DockIconSize : Math.Clamp(design.Width, 72, 280);
        Height = compact ? Icons.DockIconSize : 54;
        caption.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        value.FontSize = compact ? 11 : 22;
        AlignLabels();
        Update(DateTime.Now);
    }

    internal void Configure(WidgetOptions options)
    {
        if (alternate == options.Alternate) return;
        alternate = options.Alternate;
        meter.Visibility = alternate ? Visibility.Collapsed : Visibility.Visible;
        outline.Visibility = outlineBackground.Visibility = alternate ? Visibility.Visible : Visibility.Collapsed;
        AlignLabels();
    }

    private void AlignLabels()
    {
        value.HorizontalAlignment = caption.HorizontalAlignment = compact || alternate ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }

    internal void Update(DateTime now)
    {
        string next = WidgetCatalog.Format(design.Value ?? design.Name, now, compact);
        string detail = WidgetCatalog.Format(design.Caption ?? "", now);
        if (value.Text != next || caption.Text != detail)
        {
            value.Text = next;
            caption.Text = detail;
            string fullValue = compact ? WidgetCatalog.Format(design.Value ?? design.Name, now) : next;
            tip.Content = detail.Length == 0 ? fullValue : fullValue + " · " + detail;
            AutomationProperties.SetName(this, tip.Content.ToString());
        }
        meter.Fraction = outline.Fraction = WidgetCatalog.Progress(design.Progress, now);
    }
}

internal sealed class LiveDockWidget : IDockWidget
{
    private readonly WidgetDesignView design;
    private bool compact;

    internal LiveDockWidget(WidgetKind kind)
    {
        Kind = kind;
        View = design = new WidgetDesignView(kind, desktop: false)
        {
            Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center
        };
        design.SetCompact(false);
    }

    public WidgetKind Kind { get; }
    public FrameworkElement View { get; }
    public bool Available => true;
    public bool Placed { get; set; }
    public bool Compact { get => compact; set { if (compact != value) { compact = value; design.SetCompact(value); } } }
    public event Action? AvailabilityChanged { add { } remove { } }
    public event Action<bool>? PopupChanged { add { } remove { } }
    public void Update(DateTime now) => design.Update(now);
    public void Configure(WidgetOptions options) => design.Configure(options);
}

internal sealed class LiveDesktopWidget : GlassWidget
{
    private readonly WidgetDesignView design;

    internal LiveDesktopWidget(WidgetKind kind, bool acrylic = false, WidgetOptions? options = null) : base(kind, solid: !acrylic)
    {
        design = new WidgetDesignView(kind, desktop: true, acrylic: acrylic);
        design.Configure(options ?? WidgetOptions.Default);
        View.Content = design;
    }

    internal override void Update(DateTime now) => design.Update(now);
}
