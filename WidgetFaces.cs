using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Midna;

/// <summary>
/// The square picture on a widget's card. It takes the place of the cover art on the media widget, and stands alone as the
/// compact widget, where it also carries the reading.
/// </summary>
internal abstract class WidgetArt : FrameworkElement
{
    protected static readonly Brush White = Brushes.White;

    protected WidgetArt() => IsHitTestVisible = false;

    /// <summary>True when there are no words beside the picture.</summary>
    internal bool Alone { get; init; }

    /// <summary>The corner radius of the tile the picture fills.</summary>
    internal double Corner { get; init; }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 16) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, size, size), Corner, Corner));
        Draw(dc, size);
        dc.Pop();
    }

    protected abstract void Draw(DrawingContext dc, double size);

    protected static void Plate(DrawingContext dc, Brush fill, double x, double y, double width, double height, double radius = 0)
    {
        if (width > 0 && height > 0) dc.DrawRoundedRectangle(fill, null, new Rect(x, y, width, height), radius, radius);
    }

    /// <summary>Draws one line of text centered on a point.</summary>
    protected void Text(DrawingContext dc, string value, double x, double y, double size, Brush color, double maxWidth, bool bold = true)
    {
        if (value.Length == 0) return;
        var text = Format(size);
        if (text.Width > maxWidth) text = Format(size * maxWidth / text.Width);
        dc.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));

        FormattedText Format(double points) => new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Theme.UiFont, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal),
            points, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    protected static void Glyph(DrawingContext dc, Geometry glyph, Point center, double height, Brush fill)
    {
        var bounds = glyph.Bounds;
        double scale = height / bounds.Height;
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale,
            center.X - (bounds.X + bounds.Width / 2) * scale, center.Y - (bounds.Y + bounds.Height / 2) * scale));
        dc.DrawGeometry(fill, null, glyph);
        dc.Pop();
    }

    protected static Pen Line(Brush color, double width) => new(color, width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    /// <summary>Draws recent samples, newest at the right, over a soft fill.</summary>
    protected static void Trace(DrawingContext dc, IReadOnlyList<double> samples, Rect bounds, Brush line, Brush fill, double width,
        int capacity, bool inverted = false)
    {
        if (samples.Count == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;
        int count = Math.Min(capacity, samples.Count);
        double baseline = inverted ? bounds.Top : bounds.Bottom;
        Point Sample(int index) => new(bounds.Right - (count - 1 - index) * bounds.Width / (capacity - 1),
            baseline + (inverted ? 1 : -1) * Math.Clamp(samples[samples.Count - count + index], 0, 1) * bounds.Height);
        if (count == 1)
        {
            dc.DrawEllipse(line, null, Sample(0), width, width);
            return;
        }
        var area = new StreamGeometry();
        var top = new StreamGeometry();
        using (var under = area.Open())
        using (var over = top.Open())
        {
            under.BeginFigure(new Point(Sample(0).X, baseline), true, true);
            under.LineTo(Sample(0), false, false);
            over.BeginFigure(Sample(0), false, false);
            for (int index = 1; index < count; index++)
            {
                // Level out at each sample, so the line curves without passing beyond a reading.
                Point from = Sample(index - 1), to = Sample(index);
                double middle = (from.X + to.X) / 2;
                under.BezierTo(new(middle, from.Y), new(middle, to.Y), to, false, false);
                over.BezierTo(new(middle, from.Y), new(middle, to.Y), to, true, true);
            }
            under.LineTo(new Point(bounds.Right, baseline), false, false);
        }
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, Line(line, width), top);
    }
}

/// <summary>A clock dial that fills its tile.</summary>
internal sealed class ClockArt : WidgetArt
{
    private static readonly Brush Marks = Theme.Brush("#1D1A17"), Quiet = Theme.Brush("#701D1A17"), Seconds = Theme.Brush("#E5432D");
    private DateTime time;

    internal void Update(DateTime now)
    {
        if (time.Ticks / TimeSpan.TicksPerSecond == now.Ticks / TimeSpan.TicksPerSecond) return;
        time = now;
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        var center = new Point(s / 2, s / 2);
        Point At(double turn, double reach) => new(center.X + s * reach * Math.Sin(turn * 2 * Math.PI), center.Y - s * reach * Math.Cos(turn * 2 * Math.PI));
        for (int hour = 0; hour < 12; hour++)
        {
            bool major = hour % 3 == 0;
            dc.DrawLine(Line(major ? Marks : Quiet, s * (major ? .032 : .022)), At(hour / 12.0, major ? .355 : .385), At(hour / 12.0, .42));
        }
        double minute = time.Minute + time.Second / 60.0;
        dc.DrawLine(Line(Marks, s * .072), center, At((time.Hour % 12 + minute / 60) / 12, .205));
        dc.DrawLine(Line(Marks, s * .05), center, At(minute / 60, .315));
        dc.DrawLine(Line(Seconds, s * .022), At(time.Second / 60.0, -.09), At(time.Second / 60.0, .35));
        dc.DrawEllipse(Seconds, null, center, s * .042, s * .042);
    }
}

/// <summary>The hour over the minute, for a compact digital clock.</summary>
internal sealed class DigitsArt : WidgetArt
{
    private static readonly Brush Digits = Theme.Brush("#1D1A17"), Minutes = Theme.Brush("#E5432D");
    private string hour = "", minute = "";

    internal void Update(DateTime now)
    {
        var (nextHour, nextMinute) = (now.ToString("HH", CultureInfo.InvariantCulture), now.ToString("mm", CultureInfo.InvariantCulture));
        if (hour == nextHour && minute == nextMinute) return;
        (hour, minute) = (nextHour, nextMinute);
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        Text(dc, hour, s / 2, s * .29, s * .43, Digits, s * .9);
        Text(dc, minute, s / 2, s * .69, s * .43, Minutes, s * .9);
    }
}

/// <summary>Today's date, as a red tile or as a page torn from a calendar.</summary>
internal sealed class DateArt : WidgetArt
{
    private static readonly Brush Red = Theme.Brush("#E23B32"), Page = Theme.Brush("#FFFFFF"), Digits = Theme.Brush("#1D1A17");
    private DateTime date;
    private bool page;

    internal void Update(DateTime now, bool page = false)
    {
        if (date == now.Date && this.page == page) return;
        (date, this.page) = (now.Date, page);
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        string month = date.ToString("MMM", CultureInfo.CurrentCulture).TrimEnd('.').ToUpper(CultureInfo.CurrentCulture);
        string day = date.Day.ToString(CultureInfo.CurrentCulture);
        if (page)
        {
            Plate(dc, Page, 0, 0, s, s);
            Plate(dc, Red, 0, 0, s, s * .32);
            Text(dc, month, s / 2, s * .155, s * .19, White, s * .8);
            Text(dc, day, s / 2, s * .64, s * .52, Digits, s * .9);
            return;
        }
        Text(dc, month, s / 2, s * .22, s * .2, White, s * .8);
        Text(dc, day, s / 2, s * .61, s * .56, White, s * .9);
    }
}

/// <summary>Recent use as a graph, or current use as a ring.</summary>
internal sealed class UsageArt(int capacity = 24) : WidgetArt
{
    private static readonly Brush Line1 = Theme.Brush("#6FD0FF"), Fill = Theme.Brush("#4D49AFFF"), Track = Theme.Brush("#30FFFFFF");
    private IReadOnlyList<double> history = [];
    private double? level;
    private string value = "";
    private bool ring;

    internal void Update(double? level, string value, IReadOnlyList<double> history, bool ring)
    {
        (this.level, this.value, this.history, this.ring) = (level, value, history, ring);
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        if (ring)
        {
            WidgetMeter.DrawRing(dc, new Point(s / 2, s / 2), s * .355, level ?? 0, Track, Line1, s * (Alone ? .075 : .1));
            if (Alone || s >= 60) Text(dc, value, s / 2, s / 2, s * (Alone ? .26 : .22), White, s * .54);
            return;
        }
        Trace(dc, history, new Rect(0, s * (Alone ? .5 : .18), s, s * (Alone ? .5 : .82)), Line1, Fill, Math.Max(1.6, s * .024), Alone ? 12 : capacity);
        if (Alone) Text(dc, value, s / 2, s * .27, s * .33, White, s * .84);
    }
}

/// <summary>A battery that fills from the bottom, or a ring.</summary>
internal sealed class BatteryArt : WidgetArt
{
    private static readonly Brush Green = Theme.Brush("#6BE88F"), Yellow = Theme.Brush("#FFD25E"), Red = Theme.Brush("#FF7A6B");
    private static readonly Brush Shell = Theme.Brush("#38FFFFFF"), OnCharge = Theme.Brush("#0D2B18");
    private static readonly Geometry Bolt = Geometry.Parse("M9,0 L1,10 L6.4,10 L4.6,18 L13,7 L7.4,7 Z");
    private double? level;
    private string value = "";
    private bool charging, ring;

    internal void Update(double? level, string value, bool charging, bool ring)
    {
        if (this.level == level && this.value == value && this.charging == charging && this.ring == ring) return;
        (this.level, this.value, this.charging, this.ring) = (level, value, charging, ring);
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        // A desktop PC has no battery to measure: show it full, on wall power.
        double charge = level ?? 1;
        bool power = charging || level is null;
        var fill = charging ? Green : level is < .12 ? Red : level is < .25 ? Yellow : Green;
        var center = new Point(s / 2, s / 2);
        bool words = Alone && level is not null;
        if (ring)
        {
            WidgetMeter.DrawRing(dc, center, s * .355, charge, Shell, fill, s * (Alone ? .075 : .1));
            if (words) Text(dc, value, s / 2, s / 2, s * .26, White, s * .54);
            else if (power) Glyph(dc, Bolt, center, s * .34, White);
            else Text(dc, value, s / 2, s / 2, s * .22, White, s * .52);
            return;
        }
        double width = s * .42, height = s * .64, left = (s - width) / 2, top = s * .22, radius = s * .1;
        Plate(dc, Shell, s * .41, s * .13, s * .18, s * .07, s * .03);
        Plate(dc, Shell, left, top, width, height, radius);
        dc.PushClip(new RectangleGeometry(new Rect(left, top, width, height), radius, radius));
        Plate(dc, fill, left, top + height * (1 - charge), width, height * charge);
        dc.Pop();
        var middle = new Point(s / 2, top + height / 2);
        if (words) Text(dc, value.TrimEnd('%'), s / 2, middle.Y, s * .28, charge > .55 ? OnCharge : White, width * .86);
        else if (power) Glyph(dc, Bolt, middle, s * .3, charge > .5 ? OnCharge : White);
    }
}

/// <summary>Download above the middle and upload below it, or arrows for the direction shown.</summary>
internal sealed class TrafficArt : WidgetArt
{
    private static readonly Brush Down = Theme.Brush("#7CF5E6"), DownFill = Theme.Brush("#4D35D9C8");
    private static readonly Brush Up = Theme.Brush("#FFC27A"), UpFill = Theme.Brush("#4DFFA84A"), Seam = Theme.Brush("#38FFFFFF");
    private static readonly Geometry Arrow = Geometry.Parse("M4.6,0 H7.4 V7 H12 L6,14 L0,7 H4.6 Z"), Raised = Geometry.Parse("M4.6,14 H7.4 V7 H12 L6,0 L0,7 H4.6 Z");
    private IReadOnlyList<double> received = [], sent = [];
    private bool offline, arrows;
    private string? only;

    internal void Update(IReadOnlyList<double> received, IReadOnlyList<double> sent, bool offline, bool arrows, string? only)
    {
        (this.received, this.sent, this.offline, this.arrows, this.only) = (received, sent, offline, arrows, only);
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        if (offline)
        {
            var pen = Line(Up, s * .08);
            dc.DrawLine(pen, new Point(s * .34, s * .34), new Point(s * .66, s * .66));
            dc.DrawLine(pen, new Point(s * .66, s * .34), new Point(s * .34, s * .66));
            return;
        }
        double stroke = Math.Max(1.6, s * .024);
        if (arrows)
        {
            if (only is null)
            {
                Glyph(dc, Arrow, new Point(s * .33, s * .55), s * .42, Down);
                Glyph(dc, Raised, new Point(s * .67, s * .45), s * .42, Up);
            }
            else Glyph(dc, only == "download" ? Arrow : Raised, new Point(s / 2, s / 2), s * .5, only == "download" ? Down : Up);
            return;
        }
        if (only is not null)
        {
            bool down = only == "download";
            Trace(dc, down ? received : sent, new Rect(0, s * .2, s, s * .8), down ? Down : Up, down ? DownFill : UpFill, stroke, 14);
            return;
        }
        Trace(dc, received, new Rect(0, s * .08, s, s * .4), Down, DownFill, stroke, 14);
        Trace(dc, sent, new Rect(0, s * .52, s, s * .4), Up, UpFill, stroke, 14, inverted: true);
        Plate(dc, Seam, 0, s / 2 - .5, s, 1);
    }
}

/// <summary>How full a drive is, as blocks or as one level.</summary>
internal sealed class StorageArt : WidgetArt
{
    private static readonly Brush Used = Theme.Brush("#C3A6FF"), Free = Theme.Brush("#30FFFFFF"), Low = Theme.Brush("#FF8F7D");
    private double? level;
    private string value = "";
    private bool solid;

    internal void Update(double? level, string value, bool solid)
    {
        if (this.level == level && this.value == value && this.solid == solid) return;
        (this.level, this.value, this.solid) = (level, value, solid);
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        double used = level ?? 0, margin = s * .17, room = s - margin * 2;
        var fill = used > .92 ? Low : Used;
        if (Alone)
        {
            var parts = value.Split(' ');
            Text(dc, parts[0], s / 2, s * .3, s * .32, White, s * .82);
            if (parts.Length > 1) Text(dc, parts[1], s / 2, s * .57, s * .19, Used, s * .8);
            Plate(dc, Free, margin, s * .74, room, s * .11, s * .055);
            dc.PushClip(new RectangleGeometry(new Rect(margin, s * .74, room, s * .11), s * .055, s * .055));
            Plate(dc, fill, margin, s * .74, room * used, s * .11);
            dc.Pop();
            return;
        }
        if (solid)
        {
            Plate(dc, Free, margin, margin, room, room, s * .1);
            dc.PushClip(new RectangleGeometry(new Rect(margin, margin, room, room), s * .1, s * .1));
            Plate(dc, fill, margin, margin + room * (1 - used), room, room * used);
            dc.Pop();
            return;
        }
        const int Side = 4;
        double gap = s * .045, block = (room - gap * (Side - 1)) / Side;
        for (int index = 0; index < Side * Side; index++)
        {
            double x = margin + index % Side * (block + gap), y = s - margin - block - index / Side * (block + gap);
            Plate(dc, Free, x, y, block, block, block * .28);
            // Blocks fill in turn from the bottom left. The one being filled shows how far it is.
            double part = Math.Clamp(used * Side * Side - index, 0, 1);
            if (part <= 0) continue;
            dc.PushOpacity(part);
            Plate(dc, fill, x, y, block, block, block * .28);
            dc.Pop();
        }
    }
}

/// <summary>The time left, around the edge of the tile or as a ring.</summary>
internal sealed class TimerArt : WidgetArt
{
    private static readonly Brush Glow = Theme.Brush("#FFC59A"), Track = Theme.Brush("#30FFFFFF");
    private double portion = 1;
    private string value = "";
    private bool running, ring;

    internal void Update(double portion, string value, bool running, bool ring)
    {
        if (this.portion == portion && this.value == value && this.running == running && this.ring == ring) return;
        (this.portion, this.value, this.running, this.ring) = (portion, value, running, ring);
        InvalidateVisual();
    }

    protected override void Draw(DrawingContext dc, double s)
    {
        double stroke = s * (Alone ? .07 : .085);
        if (ring) WidgetMeter.DrawRing(dc, new Point(s / 2, s / 2), s * .37, portion, Track, Glow, stroke);
        else
        {
            double inset = s * .12;
            WidgetMeter.DrawOutline(dc, new Rect(inset, inset, s - inset * 2, s - inset * 2), s * .16, portion, Track, Glow, stroke);
        }
        if (Alone) Text(dc, value, s / 2, s / 2, s * .25, White, s * .58);
        else Glyph(dc, running ? MediaWidget.Glyphs.Pause : MediaWidget.Glyphs.Play, new Point(s / 2, s / 2), s * .28, White);
    }
}
