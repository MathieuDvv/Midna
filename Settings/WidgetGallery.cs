using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace Midna.Settings;

/// <summary>The widgets Midna offers, with a small picture of each one sitting in the dock.</summary>
internal static class WidgetGallery
{
    internal static FrameworkElement Icon(WidgetKind kind, double size) => kind == WidgetCatalog.Onbun ? OnbunIcon(size) : Art(size, kind.Accent, kind.Shade, kind.Glyph);

    /// <summary>A live-sized sample inside a small slice of the dock.</summary>
    internal static FrameworkElement Preview(WidgetKind kind, bool compact)
    {
        var dock = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        dock.Children.Add(AppIcon("#FF6FB6FF", "#FF2F7BF6", ""));
        dock.Children.Add(new Rectangle { Width = 1, Height = 26, Fill = Ui.Solid("#59FFFFFF"), Margin = new Thickness(2, 0, 2, 0) });
        dock.Children.Add(kind.Design is not null ? Custom(kind, compact)
            : kind == WidgetCatalog.Media ? (compact ? MediaTile() : MediaCard())
            : kind == WidgetCatalog.Onbun ? (compact ? OnbunTile() : OnbunCard())
            : WidgetCatalog.IsImage(kind) ? Artwork(compact ? 35 : 44)
            : FacePreview(kind, compact));
        var plate = new Border
        {
            Background = Ui.Solid("#692B303A"), BorderBrush = Ui.Solid("#44FFFFFF"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8, 6, 8, 6), Child = dock, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var wallpaper = new Grid { Height = 124, CornerRadius = new CornerRadius(9), Background = Ui.Gradient("#293449", "#131924") };
        if (kind == WidgetCatalog.Onbun)
        {
            var group = new StackPanel { Spacing = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            header.Children.Add(OnbunIcon(19));
            header.Children.Add(Ui.Text("Onbun", 10, bold: true));
            header.Children.Add(new FontIcon { Glyph = kind.Glyph, FontSize = 9, Foreground = Ui.Solid("#E0FFFFFF"), Margin = new Thickness(6, 0, 0, 0) });
            group.Children.Add(new Border { Child = header, CornerRadius = new CornerRadius(8), Background = Ui.Solid("#000000"), Padding = new Thickness(6, 4, 6, 4), HorizontalAlignment = HorizontalAlignment.Center });
            group.Children.Add(plate);
            wallpaper.Children.Add(group);
        }
        else wallpaper.Children.Add(plate);
        return wallpaper;
    }

    private static Image FacePreview(WidgetKind kind, bool compact) => new()
    {
        Height = compact ? 35 : 44,
        Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Center,
        Source = new BitmapImage(new Uri($"ms-appx:///Assets/WidgetPreviews/{kind.Id}{(compact ? "-compact" : "")}.png"))
    };

    private static Border Custom(WidgetKind kind, bool compact)
    {
        var design = kind.Design!;
        var sample = new DateTime(2026, 1, 8, 9, 41, 0);
        string ink = WidgetCatalog.Color(design.Foreground, "#171520");
        var labels = new StackPanel { Margin = new Thickness(compact ? 3 : 8, 0, compact ? 3 : 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var value = Ui.Text(WidgetCatalog.Format(design.Value ?? design.Name, sample, compact), compact ? 9 : 17, ink, bold: true);
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        value.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        labels.Children.Add(value);
        if (!compact)
        {
            var caption = Ui.Text(WidgetCatalog.Format(design.Caption ?? "", sample), 9, ink);
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            labels.Children.Add(caption);
        }
        var layers = new Grid();
        double width = compact ? 35 : Math.Clamp(design.Width, 72, 280) * .75;
        layers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width * WidgetCatalog.Progress(design.Progress, sample)) });
        layers.ColumnDefinitions.Add(new ColumnDefinition());
        layers.Children.Add(new Border { Background = Ui.Solid(kind.Accent) });
        Grid.SetColumnSpan(labels, 2);
        layers.Children.Add(labels);
        return new Border { Width = width, Height = compact ? 35 : 41, CornerRadius = new CornerRadius(Math.Clamp(design.Radius * .75, 0, 18)), Background = Ui.Solid(kind.Shade), Child = layers };
    }

    private static Border AppIcon(string from, string to, string glyph) => new()
    {
        Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Background = Ui.Gradient(from, to, false),
        Child = new FontIcon { Glyph = glyph, FontSize = 15, Foreground = Ui.Solid("#FFFFFFFF") }
    };

    private static Border Art(double size, string from, string to, string glyph) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * .2), Background = Ui.Gradient(from, to),
        Child = new FontIcon { Glyph = glyph, FontSize = size * .42, Foreground = Ui.Solid("#FFFFFFFF") }
    };

    private static FrameworkElement MediaCard()
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 4, 0), Width = 70 };
        words.Children.Add(Ui.Text("Golden Hour", 10.5, bold: true));
        words.Children.Add(Ui.Text("Artist", 9));
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 2, 3) };
        foreach (var glyph in new[] { "", "", "" }) controls.Children.Add(new FontIcon { Glyph = glyph, FontSize = 9, Foreground = Ui.Solid("#FFFFFF") });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Artwork(30));
        row.Children.Add(words);
        row.Children.Add(controls);
        return new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(5), Background = Ui.Solid(WidgetCatalog.MediaAccent), Child = row };
    }

    private static FrameworkElement MediaTile()
    {
        var grid = new Grid();
        grid.Children.Add(Artwork(34));
        grid.Children.Add(new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = Ui.Solid("#E6141416"), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -3, -3), Child = Equalizer()
        });
        return grid;
    }

    private static Border Artwork(double size)
    {
        var scene = new Grid { CornerRadius = new CornerRadius(size * .22), Background = Ui.Gradient("#DE7356", "#352250") };
        scene.Children.Add(new Ellipse { Width = size * .49, Height = size * .49, Fill = Ui.Solid("#FFFCC089"), Margin = new Thickness(0, 0, 0, size * .18) });
        scene.Children.Add(new Ellipse { Width = size * 1.39, Height = size * .63, Fill = Ui.Solid("#FF4F385F"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-8, 0, 0, -6) });
        scene.Children.Add(new Ellipse { Width = size, Height = size * .43, Fill = Ui.Solid("#FF221C40"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, -5) });
        return new Border { Width = size, Height = size, Child = scene };
    }

    private static FrameworkElement OnbunCard()
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 6, 0), Width = 78 };
        words.Children.Add(Ui.Text("Golden Hour", 11, bold: true));
        words.Children.Add(Ui.Text("YouTube Music", 9, "#B3FFFFFF"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(Artwork(30));
        row.Children.Add(words);
        row.Children.Add(new FontIcon { Glyph = WidgetCatalog.Onbun.Glyph, FontSize = 12, Foreground = Ui.Solid("#DFFFFFFF"), VerticalAlignment = VerticalAlignment.Center });
        return new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 4, 8, 4), Background = Ui.Solid("#000000"), BorderBrush = Ui.Solid(WidgetCatalog.DockStroke), BorderThickness = new Thickness(1), Child = row };
    }

    private static FrameworkElement OnbunTile() => MediaTile();

    private static Border OnbunIcon(double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * .22),
        Background = new ImageBrush { ImageSource = new BitmapImage(new Uri("ms-appx:///Assets/Onbun.png")), Stretch = Stretch.UniformToFill }
    };

    private static StackPanel Equalizer()
    {
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Height = 7, Spacing = 1.2,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (double height in new[] { 7 * .55, 7d, 7 * .7 })
            bars.Children.Add(new Rectangle { Width = 1.6, Height = height, RadiusX = .8, RadiusY = .8,
                Fill = Ui.Solid("#FFFFFFFF"), VerticalAlignment = VerticalAlignment.Center });
        return bars;
    }
}
