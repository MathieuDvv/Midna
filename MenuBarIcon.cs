using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Midna;

/// <summary>Centers the ink of a system glyph and adds weight without a shadow.</summary>
internal sealed class MenuBarIcon : FrameworkElement
{
    internal const double StrokeWidth = .75;
    internal static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(MenuBarIcon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly double size;
    private string glyph = "";
    private Geometry outline = Geometry.Empty;

    internal MenuBarIcon(string glyph, double size)
    {
        this.size = size;
        Width = Height = size;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Glyph = glyph;
    }

    internal string Glyph
    {
        get => glyph;
        set
        {
            if (glyph == value) return;
            glyph = value;
            outline = Theme.SymbolOutline(glyph, size);
            InvalidateVisual();
        }
    }

    internal Brush Foreground => (Brush)GetValue(ForegroundProperty);

    protected override void OnRender(DrawingContext context)
    {
        Rect ink = outline.Bounds;
        if (ink.IsEmpty || ink.Width <= 0 || ink.Height <= 0 || ActualWidth <= StrokeWidth || ActualHeight <= StrokeWidth) return;
        double scale = Math.Min(1, Math.Min((ActualWidth - StrokeWidth) / ink.Width, (ActualHeight - StrokeWidth) / ink.Height));
        double x = (ActualWidth - ink.Width * scale) / 2 - ink.X * scale;
        double y = (ActualHeight - ink.Height * scale) / 2 - ink.Y * scale;
        context.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
        context.DrawGeometry(Foreground, new Pen(Foreground, StrokeWidth / scale) { LineJoin = PenLineJoin.Round }, outline);
        context.Pop();
    }
}
