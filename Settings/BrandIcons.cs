using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Midna.Settings;

internal static class BrandIcons
{
    internal static PathIcon Create(string data) => new()
    {
        Data = Geometry(data)
    };

    internal const double RupeeOutlineSize = 20;

    internal static PathIcon RupeeOutline()
    {
        const double scale = RupeeOutlineSize / 24;
        var geometry = Geometry(BrandGlyphs.RupeeOutline);
        geometry.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        return new PathIcon
        {
            Data = geometry,
            Width = RupeeOutlineSize,
            Height = RupeeOutlineSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    internal static Geometry Geometry(string data)
    {
        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
        var tokens = Regex.Matches(data.StartsWith("F0 ", StringComparison.Ordinal) ? data[3..] : data, @"[A-Z]|-?\d+(?:\.\d+)?");
        PathFigure? figure = null;
        Point point = default;
        int i = 0;
        double Number() => double.Parse(tokens[i++].Value, CultureInfo.InvariantCulture);
        Point Position() => new(Number(), Number());
        while (i < tokens.Count)
        {
            switch (tokens[i++].Value)
            {
                case "M":
                    point = Position();
                    figure = new PathFigure { StartPoint = point, IsFilled = true };
                    geometry.Figures.Add(figure);
                    break;
                case "L":
                    point = Position();
                    figure!.Segments.Add(new LineSegment { Point = point });
                    break;
                case "H":
                    point = new Point(Number(), point.Y);
                    figure!.Segments.Add(new LineSegment { Point = point });
                    break;
                case "V":
                    point = new Point(point.X, Number());
                    figure!.Segments.Add(new LineSegment { Point = point });
                    break;
                case "C":
                    var control1 = Position();
                    var control2 = Position();
                    point = Position();
                    figure!.Segments.Add(new BezierSegment { Point1 = control1, Point2 = control2, Point3 = point });
                    break;
                case "A":
                    var size = new Size(Number(), Number());
                    double angle = Number();
                    bool large = Number() != 0;
                    var sweep = Number() != 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
                    point = Position();
                    figure!.Segments.Add(new ArcSegment { Point = point, Size = size, RotationAngle = angle,
                        IsLargeArc = large, SweepDirection = sweep });
                    break;
                case "Z":
                    figure!.IsClosed = true;
                    point = figure.StartPoint;
                    break;
            }
        }
        return geometry;
    }
}
