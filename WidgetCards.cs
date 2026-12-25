using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Midna;

/// <summary>
/// A widget's two colors: the flat card, and the deeper tile its picture sits on. The media widget takes both from the cover;
/// the others keep their own.
/// </summary>
internal sealed class WidgetPalette
{
    private static readonly Dictionary<string, WidgetPalette> Kinds = new()
    {
        ["clock"] = new("#F5B83D", "#FBF6EA"),
        ["calendar"] = new("#F5F2EC", "#E23B32"),
        ["focus"] = new("#F26B3A", "#4A1808"),
        ["system"] = new("#2A5FF0", "#0B1D55"),
        ["battery"] = new("#3CC468", "#0D3A1E"),
        ["network"] = new("#17AFA6", "#06383B"),
        ["storage"] = new("#7C4DF0", "#281259")
    };

    private WidgetPalette(string card, string art)
    {
        Card = Theme.Brush(card);
        Art = Theme.Brush(art);
        var ink = MediaWidget.ContrastInk(Icons.Color(card));
        Ink = Tint(ink, 1);
        Soft = Tint(ink, .14);
        Track = Tint(ink, .24);
    }

    internal static WidgetPalette For(WidgetKind kind) => Kinds[kind.Id];

    internal Brush Card { get; }
    internal Brush Art { get; }
    internal Brush Ink { get; }
    /// <summary>The ink at a low strength, behind buttons and rows on the card.</summary>
    internal Brush Soft { get; }
    /// <summary>The part of a meter that is not filled.</summary>
    internal Brush Track { get; }

    internal static readonly Brush GlassTrack = Tint(Colors.White, .24);

    private static Brush Tint(Color color, double opacity)
    {
        var brush = new SolidColorBrush(color) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }
}

/// <summary>A card in the dock: a picture, a title over a smaller line, and optional controls, like the media widget.</summary>
internal sealed class DockCard : Grid
{
    internal const double Tall = 54;
    private readonly Border card;
    private readonly Grid tile, picture;
    private readonly TextBlock title, detail;
    private readonly StackPanel words = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly double width;
    private bool compact, wordsOnly;

    /// <param name="inCard">The picture beside the words.</param>
    /// <param name="alone">The picture of the compact widget.</param>
    internal DockCard(WidgetPalette palette, double width, double titleSize, FrameworkElement inCard, FrameworkElement alone, FrameworkElement? controls = null)
    {
        this.width = width;
        VerticalAlignment = VerticalAlignment.Center;
        title = Label(titleSize, FontWeights.Bold, palette.Ink);
        title.LineHeight = Math.Round(titleSize * 1.24);
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        detail = Label(11, FontWeights.Normal, palette.Ink);
        detail.Margin = new Thickness(0, 1, 0, 0);
        words.Children.Add(title);
        if (controls is null) words.Children.Add(detail);
        else
        {
            var lower = new DockPanel();
            DockPanel.SetDock(controls, System.Windows.Controls.Dock.Right);
            lower.Children.Add(controls);
            lower.Children.Add(detail);
            words.Children.Add(lower);
        }
        picture = Tile(palette.Art, 42, 8, inCard);
        var layout = new DockPanel();
        layout.Children.Add(picture);
        layout.Children.Add(words);
        card = new Border
        {
            Height = Tall, CornerRadius = new CornerRadius(15), Background = palette.Card, Child = layout, Padding = new Thickness(6, 6, 10, 6)
        };
        WidgetChrome.BindLayer(card, Border.BackgroundProperty, palette.Card);
        WidgetChrome.BindCorners(card, 15);
        tile = Tile(palette.Art, Icons.DockIconSize, 9, alone);
        Children.Add(WidgetChrome.Shadowed(card, palette.Card,
            new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = .28 }, card: true));
        Children.Add(tile);
        Lay();
    }

    internal bool Compact { get => compact; set { compact = value; Lay(); } }

    /// <summary>Leaves the picture out and centers the words.</summary>
    internal bool WordsOnly { set { if (wordsOnly != value) { wordsOnly = value; Lay(); } } }

    internal void Show(string value, string description)
    {
        if (title.Text != value) title.Text = value;
        if (detail.Text != description) detail.Text = description;
    }

    private void Lay()
    {
        card.Width = wordsOnly ? width - 42 : width;
        card.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        tile.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        picture.Visibility = wordsOnly ? Visibility.Collapsed : Visibility.Visible;
        words.Margin = wordsOnly ? new Thickness(4, 0, 0, 0) : new Thickness(10, 0, 0, 0);
        title.HorizontalAlignment = detail.HorizontalAlignment = wordsOnly ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
    }

    internal static TextBlock Label(double size, FontWeight weight, Brush ink)
    {
        var label = new TextBlock { FontFamily = Theme.UiFont, FontSize = size, FontWeight = weight, TextTrimming = TextTrimming.CharacterEllipsis };
        WidgetChrome.BindInk(label, ink);
        return label;
    }

    /// <summary>A picture on its tile, with the same soft shadow as cover art.</summary>
    internal static Grid Tile(Brush fill, double size, double radius, FrameworkElement picture) => WidgetChrome.Shadowed(
        new Border { Width = size, Height = size, CornerRadius = new CornerRadius(radius), Background = fill, Child = picture }, fill,
        new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = .35 });

    /// <summary>A control drawn like the media widget's transport buttons.</summary>
    internal static Button Transport(Geometry glyph, double size, double width, string name, Brush ink, Action action)
    {
        var icon = new Path { Data = glyph, StrokeThickness = size / 9, StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.Uniform, Height = size, Width = size * 1.35 };
        WidgetChrome.BindInk(icon, Shape.FillProperty, ink);
        WidgetChrome.BindInk(icon, Shape.StrokeProperty, ink);
        var button = Theme.Button(icon, name, ButtonLook.Pill);
        button.Width = width;
        button.Height = size + 10;
        button.Margin = button.Padding = new Thickness(0);
        button.Click += (_, args) => { args.Handled = true; action(); };
        return button;
    }
}
