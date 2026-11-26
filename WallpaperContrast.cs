using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Midna;

internal enum WallpaperPosition { Center, Tile, Stretch, Fit, Fill, Span }

/// <summary>A small sample of the source wallpaper, positioned in physical desktop coordinates.</summary>
internal sealed class WallpaperContrast(BitmapSource image, byte[] pixels, int originalWidth, int originalHeight)
{
    private static readonly double[] Linear = Enumerable.Range(0, 256).Select(value =>
    {
        double channel = value / 255d;
        return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
    }).ToArray();
    private static readonly double Split = Math.Sqrt(.05 * 1.05);

    internal static WallpaperContrast? Read(string path)
    {
        try
        {
            using var metadata = Open(path);
            var frame = BitmapDecoder.Create(metadata, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            using var content = Open(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (width >= height) bitmap.DecodePixelWidth = Math.Min(320, width);
            else bitmap.DecodePixelHeight = Math.Min(320, height);
            bitmap.StreamSource = content;
            bitmap.EndInit();
            var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int stride = bgra.PixelWidth * 4;
            byte[] pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            return new WallpaperContrast(bgra, pixels, width, height);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FileFormatException or NotSupportedException or ArgumentException)
        {
            return null;
        }

        static FileStream Open(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    internal static double Luminance(byte red, byte green, byte blue) =>
        .2126 * Linear[red] + .7152 * Linear[green] + .0722 * Linear[blue];

    internal static bool PreferBlack(double luminance) => luminance + .05 >= Split;

    internal bool PreferBlack(Native.Rect region, Native.Rect display, WallpaperPosition position, double background)
    {
        double scaleX = (double)display.Width / originalWidth, scaleY = (double)display.Height / originalHeight;
        double scale = position switch
        {
            WallpaperPosition.Fit => Math.Min(scaleX, scaleY),
            WallpaperPosition.Fill or WallpaperPosition.Span => Math.Max(scaleX, scaleY),
            _ => 1
        };
        double width = position == WallpaperPosition.Stretch ? display.Width : originalWidth * scale;
        double height = position == WallpaperPosition.Stretch ? display.Height : originalHeight * scale;
        double left = position == WallpaperPosition.Tile ? display.Left : display.Left + (display.Width - width) / 2;
        double top = position == WallpaperPosition.Tile ? display.Top : display.Top + (display.Height - height) / 2;
        int columns = Math.Clamp(region.Width / 16, 4, 48);
        const int rows = 5;
        double contrast = 0;

        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
            {
                double u = (region.Left + (x + .5) * region.Width / columns - left) / width;
                double v = (region.Top + (y + .5) * region.Height / rows - top) / height;
                if (position == WallpaperPosition.Tile) { u -= Math.Floor(u); v -= Math.Floor(v); }
                double luminance = background;
                if (u >= 0 && u < 1 && v >= 0 && v < 1)
                {
                    int offset = ((int)(v * image.PixelHeight) * image.PixelWidth + (int)(u * image.PixelWidth)) * 4;
                    double opacity = pixels[offset + 3] / 255d;
                    luminance = opacity * Luminance(pixels[offset + 2], pixels[offset + 1], pixels[offset]) + (1 - opacity) * background;
                }
                // Compare the geometric mean of WCAG contrast ratios for black and white.
                contrast += Math.Log((luminance + .05) / Split);
            }

        return contrast >= 0;
    }
}
