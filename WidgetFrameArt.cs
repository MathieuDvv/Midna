using System;
using System.Collections.Generic;

namespace Midna;

internal sealed record WidgetFrameArt(string File, WidgetFrameArt.Axis X, WidgetFrameArt.Axis Y, bool RepeatRails = false)
{
    private static readonly WidgetFrameArt Baroque = new("baroque.png",
        new(0, 348, 410, 848, 910, 1254, 239, 1014),
        new(0, 350, 413, 842, 910, 1254, 234, 1016));
    private static readonly WidgetFrameArt Gallery = new("beaded-gallery.png",
        new(43, 318, 557, 695, 944, 1211, 270, 981),
        new(36, 313, 551, 690, 940, 1210, 266, 980), RepeatRails: true);

    internal const int ImageSize = 1254;

    internal static WidgetFrameArt? Find(string? skin) => skin switch
    {
        "gilt" => Baroque,
        "beaded" => Gallery,
        _ => null
    };

    internal readonly record struct Axis(int Start, int NearCorner, int NearCrest, int FarCrest, int FarCorner, int End, int OpeningStart, int OpeningEnd)
    {
        internal int[] Pixels => [Start, NearCorner, NearCrest, FarCrest, FarCorner, End];

        // Corners and center ornaments stay proportional. The two stretches of moulding absorb the size difference.
        internal double[] Positions(double length, double scale)
        {
            double crestHalf = (FarCrest - NearCrest) * scale / 2;
            return [0, (NearCorner - Start) * scale, length / 2 - crestHalf, length / 2 + crestHalf,
                length - (End - FarCorner) * scale, length];
        }
    }

    internal readonly record struct Box(double X, double Y, double Width, double Height);
    internal readonly record struct Tile(int X, int Y, int Width, int Height);
    internal readonly record struct Piece(Box Area, bool MirrorX = false, bool MirrorY = false);

    internal static IEnumerable<(int Column, int Row)> Edges()
    {
        for (int row = 0; row < 5; row++)
            for (int col = 0; col < 5; col++)
                if (row is 0 or 4 || col is 0 or 4) yield return (col, row);
    }

    internal Tile SourceTile(int column, int row)
    {
        var x = X.Pixels;
        var y = Y.Pixels;
        return new(x[column], y[row], x[column + 1] - x[column], y[row + 1] - y[row]);
    }

    internal Layout At(double width, double height)
    {
        double scale = Math.Clamp(Math.Min(width, height) / 1320, 0, .106);
        double left = (X.OpeningStart - X.Start) * scale, right = (X.End - X.OpeningEnd) * scale;
        double top = (Y.OpeningStart - Y.Start) * scale, bottom = (Y.End - Y.OpeningEnd) * scale;
        return new(new(left, top, Math.Max(0, width - left - right), Math.Max(0, height - top - bottom)),
            X.Positions(width, scale), Y.Positions(height, scale), scale);
    }

    internal sealed record Layout(Box Opening, double[] X, double[] Y, double Scale)
    {
        internal IEnumerable<Piece> Pieces(int column, int row, Tile source, bool repeat)
        {
            var area = new Box(X[column], Y[row], X[column + 1] - X[column], Y[row + 1] - Y[row]);
            if (area.Width <= 0 || area.Height <= 0) yield break;
            bool across = column is 1 or 3;
            if (!repeat || !across && row is not (1 or 3))
            {
                yield return new(area);
                yield break;
            }

            // A mirrored odd repeat connects both ends of a long rail to the original adjacent carving.
            double stretch = across ? area.Width / (source.Width * Scale) : area.Height / (source.Height * Scale);
            int count = 2 * (int)Math.Round((stretch - 1) / 2) + 1;
            double step = (across ? area.Width : area.Height) / count;
            for (int i = 0; i < count; i++)
            {
                bool mirror = i % 2 != 0;
                yield return across
                    ? new(new Box(area.X + i * step, area.Y, step, area.Height), MirrorX: mirror)
                    : new(new Box(area.X, area.Y + i * step, area.Width, step), MirrorY: mirror);
            }
        }
    }
}
