using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Midna;

internal sealed class WidgetChrome : Panel
{
    internal static readonly DependencyProperty AppearanceProperty = DependencyProperty.RegisterAttached(
        "Appearance", typeof(WidgetAppearance), typeof(WidgetChrome),
        new FrameworkPropertyMetadata(WidgetAppearance.Default, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty InkProperty = DependencyProperty.RegisterAttached(
        "Ink", typeof(Brush), typeof(WidgetChrome),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly double defaultRadius;
    private WidgetAppearance appearance = WidgetAppearance.Default;
    private Brush? surface;
    private readonly MotionLoop drifting;
    private readonly Grid viewport;
    private readonly MatrixTransform transform = new();
    private readonly FrameOverlay frame = new();
    private bool isImage;
    internal Brush? DefaultBackground { get; init; }
    internal bool ReflowContent { get; init; }

    internal WidgetChrome(double defaultRadius)
    {
        this.defaultRadius = defaultRadius;
        viewport = new Grid { RenderTransform = transform };
        Children.Add(viewport);
        Children.Add(frame);
        drifting = new MotionLoop(this, Drift, StopAnimation);
        Loaded += (_, _) => Animate();
        Unloaded += (_, _) => StopAnimation();
    }

    internal static WidgetAppearance Appearance(DependencyObject element) => (WidgetAppearance)element.GetValue(AppearanceProperty);
    internal static Brush Ink(DependencyObject element, Brush fallback) => (Brush?)element.GetValue(InkProperty) ?? fallback;

    internal static void BindInk(TextBlock label, Brush fallback) => BindInk(label, TextBlock.ForegroundProperty, fallback);

    internal static void BindInk(FrameworkElement element, DependencyProperty property, Brush fallback) =>
        element.SetBinding(property, new Binding { RelativeSource = RelativeSource.Self,
            Path = new PropertyPath("(0)", InkProperty), TargetNullValue = fallback });

    internal static void BindLayer(DependencyObject target, DependencyProperty property, Brush original, bool outline = false) =>
        BindingOperations.SetBinding(target, property, new Binding { RelativeSource = RelativeSource.Self,
            Path = new PropertyPath("(0)", AppearanceProperty), Converter = new LayerBrush(original, outline) });

    internal static void BindCorners(Border border, double fallback) =>
        border.SetBinding(Border.CornerRadiusProperty, new Binding { RelativeSource = RelativeSource.Self,
            Path = new PropertyPath("(0)", AppearanceProperty), Converter = new Corners(fallback) });

    /// <summary>
    /// Puts a shadow behind a surface as a separate, cached picture. A shadow on the surface itself is blurred again for every
    /// frame in which anything inside it moves, such as a scrolling title.
    /// </summary>
    /// <param name="card">True when a widget style can replace the surface. Its contents then cast the shadow, as they have no surface.</param>
    internal static Grid Shadowed(Border surface, Brush fill, DropShadowEffect shadow, bool card = false)
    {
        shadow.Freeze();
        var caster = new Border { Background = fill, CornerRadius = surface.CornerRadius, Effect = shadow, CacheMode = new BitmapCache(), IsHitTestVisible = false };
        foreach (var property in new[] { FrameworkElement.WidthProperty, FrameworkElement.HeightProperty, UIElement.VisibilityProperty })
            caster.SetBinding(property, new Binding { Source = surface, Path = new PropertyPath(property) });
        if (card)
        {
            BindLayer(caster, Border.BackgroundProperty, fill);
            BindCorners(caster, surface.CornerRadius.TopLeft);
            BindingOperations.SetBinding(surface, UIElement.EffectProperty, new Binding { RelativeSource = RelativeSource.Self,
                Path = new PropertyPath("(0)", AppearanceProperty), Converter = new ContentShadow(shadow) });
        }
        var layers = new Grid();
        layers.Children.Add(caster);
        layers.Children.Add(surface);
        return layers;
    }

    private sealed class ContentShadow(DropShadowEffect shadow) : IValueConverter
    {
        public object? Convert(object value, Type type, object parameter, CultureInfo culture) =>
            value is WidgetAppearance { ReplacesSurface: true } ? shadow : null;

        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    private sealed class Corners(double fallback) : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
            new CornerRadius(value is WidgetAppearance style ? style.Corners(fallback) : fallback);

        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    private sealed class LayerBrush(Brush original, bool outline) : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
            value is WidgetAppearance style && (outline ? style.ReplacesOutline : style.ReplacesSurface) ? Brushes.Transparent : original;

        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    internal void Apply(WidgetAppearance next)
    {
        if (appearance == next) return;
        StopAnimation();
        appearance = next;
        frame.Art = next.FrameArt;
        frame.InvalidateVisual();
        SetValue(AppearanceProperty, next);
        var first = ColorValue(WidgetCatalog.Color(next.Color, "#28344B"));
        var second = ColorValue(WidgetCatalog.Color(next.SecondColor, "#684578"));
        double luminance = WallpaperContrast.Luminance(first.R, first.G, first.B);
        if (next.Surface is "gradient" or "dynamic")
            luminance = (luminance + WallpaperContrast.Luminance(second.R, second.G, second.B)) / 2;
        SetValue(InkProperty, SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
            WidgetCatalog.Color(next.TextColor, "") is { Length: > 0 } ink ? Theme.Brush(ink) :
            next.Surface == "clear" ? Brushes.White :
            next.Surface is "solid" or "gradient" or "dynamic" ? (WallpaperContrast.PreferBlack(luminance) ? Brushes.Black : Brushes.White) : null);
        surface = next.Surface switch
        {
            "solid" => new SolidColorBrush(first),
            "gradient" or "dynamic" => new LinearGradientBrush(first, second, 35),
            _ => null
        };
        if (IsLoaded) Animate();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private double OutlineInset => appearance.ReplacesOutline && appearance.Outline != "none" ? appearance.Width : 0;

    protected override Size MeasureOverride(Size constraint)
    {
        viewport.Measure(constraint);
        frame.Measure(constraint);
        return viewport.DesiredSize;
    }

    protected override Size ArrangeOverride(Size size)
    {
        var opening = Opening(size);
        var content = Inset(opening, OutlineInset);
        frame.Arrange(new Rect(size));
        Size viewportSize;
        if (isImage)
        {
            // Let the image brush crop or fit against the actual opening.
            viewportSize = content.Size;
            viewport.Arrange(content);
            transform.Matrix = Matrix.Identity;
        }
        else
        {
            double width = Math.Max(size.Width, viewport.DesiredSize.Width);
            double height = Math.Max(size.Height, viewport.DesiredSize.Height);
            double scale = width > 0 && height > 0
                ? Math.Min(content.Width / width, content.Height / height) : 1;
            // Desktop layouts can use the extra space on the longer axis at the same scale.
            viewportSize = ReflowContent && scale > 0
                ? new Size(content.Width / scale, content.Height / scale) : new Size(width, height);
            viewport.Arrange(new Rect(viewportSize));
            transform.Matrix = content == new Rect(size) ? Matrix.Identity : new Matrix(scale, 0, 0, scale,
                content.X + (content.Width - viewportSize.Width * scale) / 2,
                content.Y + (content.Height - viewportSize.Height * scale) / 2);
        }
        double radius = Corner(size);
        Clip = appearance.FrameArt is null && (appearance.Radius.HasValue || appearance.HasSkin || appearance.ReplacesSurface || appearance.ReplacesOutline)
            ? new RectangleGeometry(new Rect(size), radius, radius) : null;
        viewport.Clip = appearance.FrameArt is not null ? new RectangleGeometry(new Rect(viewportSize)) : null;
        return size;
    }

    internal void SetContent(UIElement content)
    {
        isImage = content is WidgetImageView;
        viewport.Children.Clear();
        viewport.Children.Add(content);
    }

    private double Corner(Size size) => Math.Min(appearance.Corners(defaultRadius), Math.Min(size.Width, size.Height) / 2);

    internal Rect Opening(Size size) => appearance.FrameArt is { } art
        ? Rectangle(art.At(size.Width, size.Height).Opening) : Inset(new Rect(size), appearance.FrameWidth);

    private double OpeningRadius(Rect opening, Size size, double extra = 0) =>
        appearance.FrameArt is not null ? 0 : Math.Max(0, Corner(size) - Math.Min(opening.X, opening.Y) - extra);

    private static Rect Rectangle(WidgetFrameArt.Box box) => new(box.X, box.Y, box.Width, box.Height);

    private static Rect Inset(Rect area, double inset) =>
        new(area.X + Math.Min(inset, area.Width / 2), area.Y + Math.Min(inset, area.Height / 2),
            Math.Max(0, area.Width - 2 * inset), Math.Max(0, area.Height - 2 * inset));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double frameInset = appearance.FrameWidth;
        if (frameInset > 0 && !SystemParameters.HighContrast)
        {
            var (light, dark, edge) = appearance.FrameColors;
            var outer = new Rect(RenderSize);
            DrawLine(outer, 0, frameInset, new LinearGradientBrush(ColorValue(light), ColorValue(dark), 60));
            DrawLine(outer, .25, .7, Theme.Brush(edge));
            DrawLine(outer, frameInset - .9, .7, Theme.Brush(edge));
        }
        var opening = Opening(RenderSize);
        if ((surface ?? DefaultBackground) is { } fill && opening.Width > 0 && opening.Height > 0)
        {
            double radius = OpeningRadius(opening, RenderSize);
            dc.DrawRoundedRectangle(SystemParameters.HighContrast ? SystemColors.WindowBrush : fill, null, opening, radius, radius);
        }
        if (OutlineInset > 0)
            DrawLine(opening, 0, OutlineInset, SystemParameters.HighContrast ? SystemColors.WindowTextBrush
                : Theme.Brush(WidgetCatalog.Color(appearance.OutlineColor, "#FFFFFF")),
                appearance.Outline switch { "dashed" => DashStyles.Dash, "dotted" => DashStyles.Dot, _ => DashStyles.Solid });

        void DrawLine(Rect area, double start, double width, Brush brush, DashStyle? dash = null)
        {
            double padding = start + width / 2;
            if (area.Width <= padding * 2 || area.Height <= padding * 2) return;
            double radius = OpeningRadius(area, RenderSize, padding);
            var pen = new Pen(brush, width) { DashStyle = dash ?? DashStyles.Solid, DashCap = PenLineCap.Round };
            dc.DrawRoundedRectangle(null, pen, Inset(area, padding), radius, radius);
        }
    }

    private sealed class FrameOverlay : FrameworkElement
    {
        private static readonly Dictionary<WidgetFrameArt, List<(int Column, int Row, WidgetFrameArt.Tile Source, BitmapSource Bitmap)>> Textures = new();
        internal WidgetFrameArt? Art { get; set; }

        internal FrameOverlay() => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext dc)
        {
            if (Art is not { } art || ActualWidth <= 0 || ActualHeight <= 0) return;
            if (!Textures.TryGetValue(art, out var tiles))
            {
                var sheet = new BitmapImage(new Uri($"pack://application:,,,/Midna;component/Assets/WidgetFrames/{art.File}"));
                tiles = [];
                foreach (var (column, row) in WidgetFrameArt.Edges())
                {
                    var source = art.SourceTile(column, row);
                    var tile = new CroppedBitmap(sheet, new Int32Rect(source.X, source.Y, source.Width, source.Height));
                    tile.Freeze();
                    tiles.Add((column, row, source, tile));
                }
                Textures.Add(art, tiles);
            }
            var layout = art.At(ActualWidth, ActualHeight);
            // Align adjacent slices to physical pixels to keep the seams closed.
            var guides = new GuidelineSet(layout.X, layout.Y);
            dc.PushGuidelineSet(guides);
            foreach (var (column, row, source, tile) in tiles)
            {
                foreach (var piece in layout.Pieces(column, row, source, art.RepeatRails))
                {
                    var area = Rectangle(piece.Area);
                    bool mirrored = piece.MirrorX || piece.MirrorY;
                    if (mirrored)
                        dc.PushTransform(new ScaleTransform(piece.MirrorX ? -1 : 1, piece.MirrorY ? -1 : 1,
                            area.X + area.Width / 2, area.Y + area.Height / 2));
                    dc.DrawImage(tile, area);
                    if (mirrored) dc.Pop();
                }
            }
            dc.Pop();
        }
    }

    private static Color ColorValue(string hex) => ((SolidColorBrush)Theme.Brush(hex)).Color;

    private void Animate()
    {
        drifting.Wanted = appearance.Surface == "dynamic" && !SystemParameters.HighContrast;
        drifting.Restart();
    }

    private void Drift()
    {
        if (surface is not LinearGradientBrush gradient) return;
        var first = gradient.GradientStops[0];
        var second = gradient.GradientStops[1];
        var firstColor = first.Color;
        first.BeginAnimation(GradientStop.ColorProperty, Loop(second.Color));
        second.BeginAnimation(GradientStop.ColorProperty, Loop(firstColor));

        static ColorAnimation Loop(Color to)
        {
            var loop = new ColorAnimation(to, TimeSpan.FromSeconds(5))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            // A colour that takes seconds to change needs few frames.
            Timeline.SetDesiredFrameRate(loop, 15);
            return loop;
        }
    }

    private void StopAnimation()
    {
        if (surface is not LinearGradientBrush gradient) return;
        foreach (var stop in gradient.GradientStops) stop.BeginAnimation(GradientStop.ColorProperty, null);
    }
}
