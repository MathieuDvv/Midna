using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace Midna.Settings;

internal sealed class WidgetFramePreview : Canvas
{
    private static readonly Dictionary<WidgetFrameArt, BitmapImage> Textures = new();
    private readonly WidgetFrameArt art;
    private readonly FrameworkElement sample;
    private readonly BitmapImage image;

    internal WidgetFramePreview(WidgetFrameArt art, FrameworkElement sample)
    {
        this.art = art;
        this.sample = sample;
        Children.Add(sample);
        if (!Textures.TryGetValue(art, out var texture))
        {
            texture = new BitmapImage(new Uri($"ms-appx:///Assets/WidgetFrames/{art.File}"));
            Textures.Add(art, texture);
        }
        image = texture;
        SizeChanged += (_, _) => Place();
    }

    private void Place()
    {
        var layout = art.At(ActualWidth, ActualHeight);
        SetLeft(sample, layout.Opening.X);
        SetTop(sample, layout.Opening.Y);
        sample.Width = layout.Opening.Width;
        sample.Height = layout.Opening.Height;
        while (Children.Count > 1) Children.RemoveAt(Children.Count - 1);
        foreach (var (column, row) in WidgetFrameArt.Edges())
        {
            var source = art.SourceTile(column, row);
            foreach (var piece in layout.Pieces(column, row, source, art.RepeatRails))
            {
                var area = piece.Area;
                double xScale = area.Width / source.Width, yScale = area.Height / source.Height;
                var texture = new Image { Source = image, Stretch = Stretch.Fill,
                    Width = WidgetFrameArt.ImageSize * xScale, Height = WidgetFrameArt.ImageSize * yScale };
                var crop = new Canvas
                {
                    Width = area.Width, Height = area.Height, IsHitTestVisible = false, Children = { texture },
                    Clip = new RectangleGeometry { Rect = new Rect(0, 0, area.Width, area.Height) },
                    RenderTransformOrigin = new Point(.5, .5),
                    RenderTransform = new ScaleTransform { ScaleX = piece.MirrorX ? -1 : 1, ScaleY = piece.MirrorY ? -1 : 1 }
                };
                SetLeft(crop, area.X);
                SetTop(crop, area.Y);
                SetLeft(texture, -source.X * xScale);
                SetTop(texture, -source.Y * yScale);
                Children.Add(crop);
            }
        }
    }
}
