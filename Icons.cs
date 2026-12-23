using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System;

namespace Midna;

/// <summary>Vector artwork drawn by Midna so every dock and menu bar glyph renders crisply at any DPI.</summary>
internal static class Icons
{
    internal const double DockIconSize = 40;

    internal static System.Windows.Shapes.Path Brand(string data, double size, Brush fill)
    {
        var geometry = Geometry.Parse(data).Clone();
        var bounds = geometry.Bounds;
        double scale = size / Math.Max(bounds.Width, bounds.Height);
        geometry.Transform = new MatrixTransform(scale, 0, 0, scale,
            (size - bounds.Width * scale) / 2 - bounds.Left * scale,
            (size - bounds.Height * scale) / 2 - bounds.Top * scale);
        geometry.Freeze();
        return new System.Windows.Shapes.Path
        {
            Data = geometry, Width = size, Height = size, Fill = fill, Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
    }

    /// <summary>The Windows Recycle Bin in its empty or full state.</summary>
    internal static FrameworkElement Trash(bool full, double size = DockIconSize)
    {
        if (RecycleBin.Icon(full) is { } source)
            return new Image { Source = source, Width = size, Height = size, Stretch = Stretch.Uniform };

        var drawing = new DrawingGroup();
        if (full)
        {
            var paper = Gradient("#FFFFFFFF", "#FFDCE2EA");
            var edge = new Pen(Theme.Brush("#668A96A6"), .5);
            drawing.Children.Add(new GeometryDrawing(paper, edge, Geometry.Parse("M12.5,10.5 C11.5,7.5 13.5,5 16.5,5.6 C18,3.4 21.8,3.6 22.6,6 C25.5,5.4 27.6,7.6 26.8,10.5 Z")));
            drawing.Children.Add(new GeometryDrawing(null, new Pen(Theme.Brush("#558A96A6"), .45), Geometry.Parse("M15.5,8.6 L17.6,6.8 M20.5,7.4 L22.4,9 M23.8,7.2 L25.2,8.4")));
        }
        // Body: a tapered cylinder of frosted glass.
        var body = Geometry.Parse("M8.6,12 L29.4,12 L27.5,33.2 C27.4,34.4 26.5,35.2 25.3,35.2 L12.7,35.2 C11.5,35.2 10.6,34.4 10.5,33.2 Z");
        var glass = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        glass.GradientStops.Add(new GradientStop(Color(full ? "#C8DDE5EE" : "#B8D8E1EC"), 0));
        glass.GradientStops.Add(new GradientStop(Color("#E8F6F9FC"), .38));
        glass.GradientStops.Add(new GradientStop(Color("#B0C4CFDC"), 1));
        drawing.Children.Add(new GeometryDrawing(glass, new Pen(Theme.Brush("#99FFFFFF"), .7), body));
        // Mesh ribs converge slightly towards the base.
        var ribs = new GeometryGroup();
        double[] top = [11.8, 15.2, 19, 22.8, 26.2], bottom = [13, 16, 19, 22, 25];
        for (int index = 0; index < top.Length; index++) ribs.Children.Add(new LineGeometry(new Point(top[index], 13.6), new Point(bottom[index], 33.6)));
        drawing.Children.Add(new GeometryDrawing(null, new Pen(Theme.Brush("#5A62748A"), .75), ribs));
        drawing.Children.Add(new GeometryDrawing(null, new Pen(Theme.Brush("#70FFFFFF"), .5), Geometry.Parse("M9.6,17 L28.4,17 M10,24 L28,24 M10.4,30 L27.6,30")));
        // Rim.
        drawing.Children.Add(new GeometryDrawing(Gradient("#FFFDFEFF", "#FFC3CDD8"), new Pen(Theme.Brush("#5A3C4A5C"), .55),
            new RectangleGeometry(new Rect(7, 9.6, 24, 3.6), 1.8, 1.8)));
        drawing.Children.Add(new GeometryDrawing(null, new Pen(Theme.Brush("#C0FFFFFF"), .5), new LineGeometry(new Point(8.4, 10.3), new Point(29.6, 10.3))));
        // The bin is drawn in a 24 × 32 area; scale it so it stands as tall as an app icon.
        drawing.Transform = new TransformGroup { Children = { new ScaleTransform(1.16, 1.16, 19, 19.6), new TranslateTransform(1, -2.7) } };
        return Picture(drawing, size);
    }

    internal static ImageSource FilesSource { get; } = LoadFiles();

    internal static FrameworkElement Downloads(double size = DockIconSize)
    {
        var artwork = new DrawingGroup();
        artwork.Children.Add(new GeometryDrawing(Gradient("#D6E6FA", "#90AACC"), null,
            Geometry.Parse("M10,7 Q10,4 13,4 H27 Q30,4 30,7 V29 H10 Z")));
        artwork.Children.Add(new GeometryDrawing(Gradient("#FDFFFF", "#C9DCF3"), null,
            Geometry.Parse("M6,10 Q6,7 9,7 H23 L31,15 V30 H6 Z")));
        artwork.Children.Add(new GeometryDrawing(Theme.Brush("#A4B9D5"), null, Geometry.Parse("M23,7 L31,15 H25 Q23,15 23,13 Z")));
        var arrow = new Pen(Theme.Brush("#355D8B"), 2.15) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        artwork.Children.Add(new GeometryDrawing(null, arrow, Geometry.Parse("M18,13 V23 M14,19 L18,23 L22,19")));
        artwork.Children.Add(new GeometryDrawing(Gradient("#5B7FAC", "#36577D"), null,
            Geometry.Parse("M4,26 H12 Q14,26 15,28 L16,29 H24 L25,28 Q26,26 28,26 H34 V32 Q34,35 31,35 H7 Q4,35 4,32 Z")));
        return Picture(artwork, size);
    }

    internal static FrameworkElement Switch2(double size = DockIconSize)
    {
        var artwork = new DrawingGroup();
        artwork.Children.Add(new GeometryDrawing(Gradient("#2B313B", "#12151C"),
            new Pen(Theme.Brush("#AEB8CB"), .65), new RectangleGeometry(new Rect(3.2, 11.6, 33.6, 16.8), 3.8, 3.8)));
        artwork.Children.Add(new GeometryDrawing(Gradient("#304E68", "#101827"),
            new Pen(Theme.Brush("#0C1018"), .9), new RectangleGeometry(new Rect(9.9, 13.2, 20.2, 13.6), .8, .8)));

        var blue = Theme.Brush("#72D4FF");
        var coral = Theme.Brush("#FF897D");
        artwork.Children.Add(new GeometryDrawing(null, new Pen(blue, .7), Geometry.Parse("M9,12.5 V27.5")));
        artwork.Children.Add(new GeometryDrawing(null, new Pen(coral, .7), Geometry.Parse("M31,12.5 V27.5")));
        var stick = Theme.Brush("#1B1F29");
        artwork.Children.Add(new GeometryDrawing(stick, new Pen(blue, .8), new EllipseGeometry(new Point(6.1, 16.6), 1.3, 1.3)));
        artwork.Children.Add(new GeometryDrawing(stick, new Pen(coral, .8), new EllipseGeometry(new Point(33.9, 22.8), 1.3, 1.3)));
        var buttons = Geometry.Parse("M4.7,22.4 H7.5 M6.1,21 V23.8 M32.5,17 H35.3 M33.9,15.6 V18.4");
        artwork.Children.Add(new GeometryDrawing(null, new Pen(Theme.Brush("#C4CCDB"), .65), buttons));
        return Picture(artwork, size);
    }

    private static ImageSource LoadFiles()
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/Midna;component/Files.png"));
        image.Freeze();
        return image;
    }

    /// <summary>The Files (File Explorer) icon. Its macOS-style artwork fills 82% of the canvas, so it is drawn larger to match app icons.</summary>
    internal static FrameworkElement Files(double size = DockIconSize) => new Image
    {
        Source = FilesSource, Width = size, Height = size, Stretch = Stretch.Uniform, Margin = new Thickness(-size * .085),
        SnapsToDevicePixels = true
    };

    /// <summary>A coloured squircle with a Fluent glyph, used when an app has no usable artwork.</summary>
    internal static FrameworkElement Tile(string color, string glyph, double size = DockIconSize)
    {
        var baseColor = Color(color.Length == 7 ? "#FF" + color[1..] : color);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop(Mix(baseColor, Colors.White, .18), 0));
        brush.GradientStops.Add(new GradientStop(Mix(baseColor, Colors.Black, .12), 1));
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Border { CornerRadius = new CornerRadius(size * .225), Background = brush, Margin = new Thickness(size * .02) });
        grid.Children.Add(Theme.Symbol(glyph, size * .42, Brushes.White));
        return grid;
    }

    /// <summary>A frosted squircle showing up to four member icons, like a folder of apps.</summary>
    internal static FrameworkElement Group(IReadOnlyList<ImageSource?> members, IReadOnlyList<PinnedApp> apps, double size = DockIconSize)
    {
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(size * .225), Margin = new Thickness(size * .02),
            Background = Theme.Brush("#3DFFFFFF"), BorderBrush = Theme.Brush("#5CFFFFFF"), BorderThickness = new Thickness(.8)
        });
        var cells = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = 2, Margin = new Thickness(size * .14) };
        double cell = size * .32;
        for (int index = 0; index < 4; index++)
        {
            FrameworkElement item = index >= apps.Count ? new Border() : members[index] is { } image
                ? new Image { Source = image, Width = cell, Height = cell, Stretch = Stretch.Uniform }
                : Tile(apps[index].Color, apps[index].Glyph, cell);
            item.Margin = new Thickness(size * .015);
            cells.Children.Add(item);
        }
        grid.Children.Add(cells);
        return grid;
    }

    internal static DropShadowEffect IconShadow() => new() { Color = Colors.Black, BlurRadius = 7, ShadowDepth = 1.5, Direction = 270, Opacity = .32 };

    private static Geometry Squircle() => new RectangleGeometry(new Rect(2, 2, 36, 36), 8.6, 8.6);

    private static FrameworkElement Picture(Drawing drawing, double size)
    {
        // Pin the artboard to 40×40 so every icon shares the same optical box.
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 40, 40))));
        group.Children.Add(drawing);
        group.Freeze();
        return new Image { Source = new DrawingImage(group), Width = size, Height = size, Stretch = Stretch.Uniform };
    }

    private static Brush Gradient(string from, string to)
    {
        var brush = new LinearGradientBrush(Color(from), Color(to), 90);
        brush.Freeze();
        return brush;
    }

    internal static Color Color(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    internal static Color Mix(Color a, Color b, double amount) => System.Windows.Media.Color.FromArgb(a.A,
        (byte)(a.R + (b.R - a.R) * amount), (byte)(a.G + (b.G - a.G) * amount), (byte)(a.B + (b.B - a.B) * amount));
}
