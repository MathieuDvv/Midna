using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Midna;

internal abstract class WidgetFace : FrameworkElement
{
    protected static readonly Brush Paper = Theme.Brush("#F3EAD8");
    protected static readonly Brush Ink = Theme.Brush("#251F27");
    protected static readonly Brush Ember = Theme.Brush("#CF382D");
    protected static readonly Brush Chalk = Theme.Brush("#F8F1E5");
    protected static readonly Brush Muted = Theme.Brush("#A5B5BF");

    protected static void Plate(DrawingContext dc, Brush fill, double x, double y, double width, double height, double radius = 0, Pen? stroke = null)
    {
        if (width <= 0 || height <= 0) return;
        dc.DrawRoundedRectangle(fill, stroke, new Rect(x, y, width, height), radius, radius);
    }

    protected void FacePlate(DrawingContext dc, Brush fill, double x, double y, double width, double height, double radius = 0, Pen? stroke = null)
    {
        var appearance = WidgetChrome.Appearance(this);
        if (appearance.ReplacesOutline) stroke = null;
        if (width <= 0 || height <= 0 || appearance.ReplacesSurface && stroke is null) return;
        radius = Math.Min(appearance.Corners(radius), Math.Min(width, height) / 2);
        dc.DrawRoundedRectangle(appearance.ReplacesSurface ? null : fill, stroke, new Rect(x, y, width, height), radius, radius);
    }

    protected void Label(DrawingContext dc, string value, double x, double y, double size, Brush color, bool bold = false,
        TextAlignment align = TextAlignment.Left, double maxWidth = double.PositiveInfinity, FontFamily? family = null)
    {
        if (value.Length == 0 || maxWidth <= 0) return;
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(family ?? Theme.UiFont, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Medium, FontStretches.Normal),
            size, WidgetChrome.Ink(this, color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (double.IsFinite(maxWidth))
        {
            text.MaxTextWidth = maxWidth;
            text.MaxLineCount = 1;
            text.Trimming = TextTrimming.CharacterEllipsis;
        }
        double offset = align == TextAlignment.Center ? text.Width / 2 : align == TextAlignment.Right ? text.Width : 0;
        dc.DrawText(text, new Point(x - offset, y - text.Height / 2));
    }

    protected static Pen Line(Brush color, double width) => new(color, width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    protected static void Trace(DrawingContext dc, IReadOnlyList<double> samples, Rect bounds, Brush line, Brush? fill = null,
        bool inverted = false, int capacity = 24)
    {
        if (samples.Count < 1 || bounds.Width <= 0 || bounds.Height <= 0) return;
        int count = Math.Min(capacity, samples.Count);
        double baseline = inverted ? bounds.Top : bounds.Bottom;
        Point Sample(int index) => new(bounds.Right - (count - 1 - index) * bounds.Width / Math.Max(1, capacity - 1),
            baseline + (inverted ? 1 : -1) * Math.Clamp(samples[samples.Count - count + index], 0, 1) * bounds.Height);
        if (count == 1)
        {
            dc.DrawEllipse(line, null, Sample(0), 2, 2);
            return;
        }
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var start = Sample(0);
            ctx.BeginFigure(start, fill is not null, fill is not null);
            for (int i = 1; i < count; i++) ctx.LineTo(Sample(i), true, true);
            if (fill is not null)
            {
                ctx.LineTo(new Point(bounds.Right, baseline), false, false);
                ctx.LineTo(new Point(start.X, baseline), false, false);
                ctx.LineTo(start, false, false);
            }
        }
        dc.DrawGeometry(fill, Line(line, 1.5), geometry);
    }
}

internal sealed class StationClockFace(bool acrylic = false) : WidgetFace
{
    private static readonly Brush Bezel = Theme.Brush("#24313E"), Edge = Theme.Brush("#4C5D6C");
    private static readonly Brush Dial = Theme.Brush("#F7EED9"), DialInk = Theme.Brush("#202B38");
    private static readonly Brush FrostEdge = Theme.Brush("#6AE7F0FA"), FrostDial = Theme.Brush("#140C1520");
    private static readonly FontFamily Numerals = new("Bahnschrift");
    private DateTime time;

    internal void Update(DateTime now)
    {
        if (time.Ticks / TimeSpan.TicksPerSecond == now.Ticks / TimeSpan.TicksPerSecond) return;
        time = now;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 24 || h < 24) return;
        bool compact = w < 65;
        double inset = compact ? 2.5 : h * .055;
        double radius = compact ? 8 : h * .115;
        Brush marks = WidgetChrome.Ink(this, acrylic ? Chalk : DialInk);
        Brush seconds = acrylic ? Theme.Brush("#FF946E") : Ember;
        FacePlate(dc, acrylic ? Theme.Brush("#33232C38") : Bezel, .5, .5, w - 1, h - 1, radius, Line(acrylic ? FrostEdge : Edge, 1));
        FacePlate(dc, acrylic ? FrostDial : Dial, inset, inset, w - inset * 2, h - inset * 2, radius * .66,
            Line(acrylic ? Theme.Brush("#40E7F0FA") : Theme.Brush("#CEC4AD"), 1));

        Point center = new(w / 2, h / 2);
        double xRadius = w / 2 - inset, yRadius = h / 2 - inset;
        double font = h * (compact ? .21 : .225);
        Point At(double angle, double reach) => new(center.X + xRadius * Math.Sin(angle) * reach,
            center.Y - yRadius * Math.Cos(angle) * reach);
        for (int hour = 1; hour <= 12; hour++)
        {
            double angle = hour * Math.PI / 6;
            bool cardinal = hour % 3 == 0;
            bool number = cardinal || !compact && hour % 2 == 0;
            if (number)
            {
                Point place = cardinal ? At(angle, hour is 3 or 9 && !compact ? .85 : .75) :
                    new Point(center.X + xRadius * Math.Sin(angle) * .67,
                        center.Y - yRadius * Math.Sign(Math.Cos(angle)) * .63);
                Label(dc, hour.ToString(CultureInfo.InvariantCulture), place.X, place.Y, font, marks, true, TextAlignment.Center, family: Numerals);
            }
            else
                dc.DrawLine(Line(marks, compact ? 1 : h * .017), At(angle, .79), At(angle, .96));
        }

        double minute = time.Minute + time.Second / 60.0;
        double hourAngle = (time.Hour % 12 + minute / 60) * Math.PI / 6;
        double minuteAngle = minute * Math.PI / 30;
        double secondAngle = time.Second * Math.PI / 30;
        Hand(hourAngle, .46, h * .082);
        Hand(minuteAngle, .69, h * .047);
        dc.DrawLine(Line(seconds, Math.Max(1, h * .012)), At(secondAngle, -.25), At(secondAngle, .72));
        dc.DrawEllipse(marks, null, center, h * .055, h * .055);
        dc.DrawEllipse(seconds, null, center, h * .023, h * .023);

        void Hand(double angle, double reach, double thickness)
        {
            Point tail = At(angle, -.13), tip = At(angle, reach);
            var axis = tip - tail;
            axis.Normalize();
            var side = new Vector(-axis.Y, axis.X) * (thickness / 2);
            var shape = new StreamGeometry();
            using (var path = shape.Open())
            {
                path.BeginFigure(tail + side, true, true);
                path.LineTo(center + side, true, false);
                path.LineTo(tip + side * .27, true, false);
                path.LineTo(tip - side * .27, true, false);
                path.LineTo(center - side, true, false);
                path.LineTo(tail - side, true, false);
            }
            dc.DrawGeometry(marks, null, shape);
        }
    }
}

internal sealed class DockDateFace : WidgetFace
{
    private DateTime date;
    private bool classic;

    internal bool Classic
    {
        set { if (classic != value) { classic = value; InvalidateVisual(); } }
    }

    internal void Update(DateTime value)
    {
        date = value;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 30) return;
        bool compact = w < 65;
        double cut = compact ? 0 : Math.Min(48, w * .42);
        double radius = WidgetChrome.Appearance(this).Corners(compact ? 9 : 12);
        var red = Theme.Brush("#B72932");
        if (classic)
        {
            FacePlate(dc, Theme.Brush(WidgetCatalog.DockSurface), .5, .5, w - 1, h - 1, radius, Line(Theme.Brush(WidgetCatalog.DockStroke), 1));
            var accent = Theme.Brush(WidgetCatalog.Calendar.Accent);
            double dateX = compact ? w / 2 : 24;
            Label(dc, date.Day.ToString(), dateX, compact ? h * .45 : h * .5, compact ? 19 : 25, Chalk, true, TextAlignment.Center);
            if (compact)
                Label(dc, date.ToString("MMM").ToUpper(CultureInfo.CurrentCulture), dateX, h * .78, 7, accent, true, TextAlignment.Center, w - 7);
            else
            {
                dc.DrawLine(Line(accent, 1.5), new Point(46, 13), new Point(46, h - 13));
                Label(dc, date.ToString("dddd"), 54, h * .38, 13, Chalk, true, maxWidth: w - 60);
                Label(dc, date.ToString("MMM yyyy"), 54, h * .68, 10, Muted, maxWidth: w - 60);
            }
            return;
        }
        FacePlate(dc, Paper, 0, 0, w, h, radius);
        string month = date.ToString("MMM").ToUpper(CultureInfo.CurrentCulture);
        if (compact)
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), radius, radius));
            Plate(dc, red, 0, 0, w, 14);
            dc.Pop();
            Label(dc, month, w / 2, 7, 8, Brushes.White, true, TextAlignment.Center, w - 4);
            Label(dc, date.Day.ToString(), w / 2, (h + 13) / 2, 22, Ink, true, TextAlignment.Center);
            return;
        }
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), radius, radius));
        Plate(dc, red, 0, 0, cut, h);
        dc.Pop();
        Label(dc, date.Day.ToString(), cut / 2, h / 2, 30, Chalk, true, TextAlignment.Center);
        dc.DrawLine(new Pen(Theme.Brush("#AA814B57"), 1) { DashStyle = DashStyles.Dot }, new Point(cut + 2, 5), new Point(cut + 2, h - 5));
        Label(dc, date.ToString("dddd"), cut + 9, h * .36, 13, Ink, true, maxWidth: w - cut - 14);
        Label(dc, month, cut + 9, h * .68, 10, red, true, maxWidth: w - cut - 14);
    }
}

internal sealed class DigitalClockFace : WidgetFace
{
    private string time = "", compactTime = "", caption = "";

    internal void Update(DateTime now, bool utc)
    {
        string value = now.ToString("t");
        string detail = utc ? now.ToString("ddd d MMM") + " · UTC" : now.ToString("ddd d MMM");
        if (time == value && caption == detail) return;
        time = value;
        compactTime = now.ToString("HH:mm");
        caption = detail;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 30) return;
        bool compact = w < 65;
        FacePlate(dc, Theme.Brush(WidgetCatalog.DockSurface), .5, .5, w - 1, h - 1, compact ? 9 : 13, Line(Theme.Brush(WidgetCatalog.DockStroke), 1));
        Label(dc, compact ? compactTime : time, w / 2, compact ? h / 2 : h * .38, compact ? 11 : 20, Chalk, true, TextAlignment.Center, w - 6);
        if (!compact) Label(dc, caption, w / 2, h * .72, 10, Muted, align: TextAlignment.Center, maxWidth: w - 12);
    }
}

internal sealed class DockMetricFace(WidgetKind kind) : WidgetFace
{
    private static readonly Brush Cyan = Theme.Brush("#80F0F1"), Lilac = Theme.Brush("#C8AAFF");
    private static readonly Brush Coral = Theme.Brush("#FF9C99"), Green = Theme.Brush("#A9F688");
    private string value = "—", caption = "";
    private double? level;
    private double[] history = [], upload = [];
    private WidgetOptions options = WidgetOptions.Default;

    internal void Configure(WidgetOptions value)
    {
        if (options == value) return;
        options = value;
        InvalidateVisual();
    }

    internal void Update(string value, string caption, double? level, double[] history, double[] upload)
    {
        this.value = value;
        this.caption = caption;
        this.level = level;
        this.history = history;
        this.upload = upload;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 32 || h < 32) return;
        bool compact = w < 65;
        double r = WidgetChrome.Appearance(this).Corners(compact ? 9 : 12);
        var bounds = new Rect(0, 0, w, h);
        dc.PushClip(new RectangleGeometry(bounds, r, r));
        if (options.Alternate)
        {
            Classic(dc, w, h, compact, r);
            dc.Pop();
            return;
        }
        switch (kind.Id)
        {
            case "system": System(dc, w, h, compact, r); break;
            case "network": Network(dc, w, h, compact, r); break;
            case "battery": Battery(dc, w, h, compact); break;
            case "storage": Storage(dc, w, h, compact, r); break;
        }
        dc.Pop();
    }

    private void System(DrawingContext dc, double w, double h, bool compact, double r)
    {
        var baseColor = Theme.Brush("#0E3031");
        FacePlate(dc, baseColor, 0, 0, w, h, r);
        var grid = new Pen(Theme.Brush("#255FEBEB"), 1);
        for (double x = 10; x < w; x += 11) dc.DrawLine(grid, new Point(x, 0), new Point(x, h));
        for (double y = 9; y < h; y += 9) dc.DrawLine(grid, new Point(0, y), new Point(w, y));
        double chartTop = compact ? 21 : 7;
        double chartLeft = compact ? 4 : Math.Min(57, w * .47);
        Trace(dc, history, new Rect(chartLeft, chartTop, w - chartLeft - 5, h - chartTop - 5), Cyan, Theme.Brush("#3976F0EF"), capacity: compact ? 12 : 24);
        if (compact)
            Label(dc, value, w / 2, 13, 11, Chalk, true, TextAlignment.Center);
        else
        {
            Label(dc, caption, 8, 13, 9, Cyan, true, maxWidth: chartLeft - 8);
            Label(dc, value, 8, 34, 19, Chalk, true, maxWidth: chartLeft - 9);
        }
    }

    private void Network(DrawingContext dc, double w, double h, bool compact, double r)
    {
        FacePlate(dc, Theme.Brush("#202748"), 0, 0, w, h, r);
        double middle = h / 2, labelWidth = compact ? 19 : 87;
        if (value == "Offline")
        {
            Label(dc, compact ? "×" : "Offline", w / 2, middle, compact ? 17 : 15, Coral, true, TextAlignment.Center);
            return;
        }
        if (options.Content is "download" or "upload")
        {
            bool incoming = options.Content == "download";
            var color = incoming ? Cyan : Coral;
            double start = compact ? 6 : labelWidth;
            double top = compact ? 24 : 6;
            Trace(dc, incoming ? history : upload, new Rect(start, top, w - start - 5, h - top - 6), color, capacity: compact ? 10 : 24);
            Label(dc, compact ? (incoming ? "↓" : "↑") : incoming ? value : caption, compact ? w / 2 : 8,
                compact ? 13 : h / 2, 12, color, true,
                compact ? TextAlignment.Center : TextAlignment.Left, compact ? w - 8 : labelWidth - 10);
            return;
        }
        dc.DrawLine(new Pen(Theme.Brush("#50BBC9FF"), 1), new Point(0, middle), new Point(w, middle));
        Trace(dc, history, new Rect(labelWidth, 3, w - labelWidth - 4, middle - 3), Cyan, Theme.Brush("#325FE3FF"), capacity: compact ? 10 : 24);
        Trace(dc, upload, new Rect(labelWidth, middle, w - labelWidth - 4, middle - 3), Coral, Theme.Brush("#39FF8989"), inverted: true, capacity: compact ? 10 : 24);
        double x = compact ? 4 : 7, labelSpace = labelWidth - x - 2;
        Label(dc, compact ? "↓" : value, x, middle / 2, 11, Cyan, true, maxWidth: labelSpace);
        Label(dc, compact ? "↑" : caption, x, middle * 1.5, 11, Coral, true, maxWidth: labelSpace);
    }

    private void Battery(DrawingContext dc, double w, double h, bool compact)
    {
        var shell = Theme.Brush("#273B28");
        double body = w - (compact ? 5 : 8), inset = compact ? 3 : 4;
        double y = compact ? 5 : 4, height = h - 2 * y, r = compact ? 7 : 10;
        Plate(dc, shell, body - 1, h / 2 - height * .2, w - body + 1, height * .4, 2.5);
        Plate(dc, shell, 0, y, body, height, r);
        var inside = new Rect(inset, y + inset, body - inset * 2, height - inset * 2);
        dc.PushClip(new RectangleGeometry(inside, r - inset, r - inset));
        double charge = level ?? (value == "AC" ? 1 : 0);
        Brush fill = level is < .12 ? Coral : level is < .25 ? Theme.Brush("#FFD584") : Green;
        double edge = inside.Left + inside.Width * charge;
        Plate(dc, fill, inside.Left, inside.Top, inside.Width * charge, inside.Height);
        void Words(Brush color)
        {
            Label(dc, value, body / 2, compact ? h / 2 : h * .41, compact ? 10 : 22, color, true, TextAlignment.Center, body - 7);
            if (!compact) Label(dc, caption, body / 2, h * .68, 9.5, color, true, TextAlignment.Center, body - 10);
        }
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, edge, h)));
        Words(Theme.Brush("#1A2A1D"));
        dc.Pop();
        dc.PushClip(new RectangleGeometry(new Rect(edge, 0, w - edge, h)));
        Words(Chalk);
        dc.Pop();
        dc.Pop();
    }

    private void Storage(DrawingContext dc, double w, double h, bool compact, double r)
    {
        var baseColor = Theme.Brush("#36294D");
        FacePlate(dc, baseColor, 0, 0, w, h, r);
        Label(dc, compact ? value.Replace(" ", "") : value, compact ? w / 2 : 9, compact ? 14 : 16, compact ? 9.5 : 16,
            Chalk, true, compact ? TextAlignment.Center : TextAlignment.Left, compact ? w - 4 : w * .56);
        if (!compact)
            Label(dc, caption, w - 8, 16, 9, Lilac, true, TextAlignment.Right, w * .35);
        int count = compact ? 6 : 15;
        double margin = compact ? 4 : 8, step = (w - 2 * margin) / count, gap = compact ? 2 : 3;
        for (int index = 0; index < count; index++)
        {
            double x = margin + step * index;
            double y = compact ? 24 : 31, height = h - y - 6, segment = step - gap;
            Plate(dc, Theme.Brush("#62547B"), x, y, segment, height, 1.5);
            double portion = Math.Clamp(level.GetValueOrDefault() * count - index, 0, 1);
            Plate(dc, Lilac, x, y, segment * portion, height, 1.5);
        }
    }

    private void Classic(DrawingContext dc, double w, double h, bool compact, double r)
    {
        FacePlate(dc, Theme.Brush(WidgetCatalog.DockSurface), .5, .5, w - 1, h - 1, r, Line(Theme.Brush(WidgetCatalog.DockStroke), 1));
        var accent = Theme.Brush(kind.Accent);
        if (kind.Id is "system" or "battery")
        {
            double radius = compact ? h * .38 : 18;
            double x = compact ? w / 2 : 25;
            WidgetMeter.DrawRing(dc, new Point(x, h / 2), radius, level ?? (value == "AC" ? 1 : 0),
                Theme.Brush("#35FFFFFF"), accent, 2.5);
            Label(dc, value, x, h / 2, compact ? 9 : 11, Chalk, true, TextAlignment.Center, radius * 1.75);
            if (!compact)
                Label(dc, caption, 50, h / 2, 12, accent, true, maxWidth: w - 57);
            return;
        }
        if (kind.Id == "storage")
        {
            Label(dc, compact ? value.Replace(" ", "") : value, compact ? w / 2 : 9, h * .32, compact ? 9 : 16, Chalk, true,
                compact ? TextAlignment.Center : TextAlignment.Left, compact ? w - 6 : w * .57);
            if (!compact)
                Label(dc, caption, w - 9, h * .33, 9, accent, align: TextAlignment.Right, maxWidth: w * .36);
            Plate(dc, Theme.Brush("#35FFFFFF"), 6, h * .67, w - 12, compact ? 4 : 6, 2);
            Plate(dc, accent, 6, h * .67, (w - 12) * (level ?? 0), compact ? 4 : 6, 2);
            return;
        }
        if (value == "Offline")
        {
            Label(dc, compact ? "×" : value, w / 2, h / 2, compact ? 15 : 16, Coral, true, TextAlignment.Center);
            return;
        }
        if (options.Content is "download" or "upload")
        {
            bool incoming = options.Content == "download";
            string rate = incoming ? value : caption;
            if (compact) rate = CompactRate(rate);
            Label(dc, rate, w / 2, h / 2, compact ? 8 : 16, incoming ? Cyan : Coral, true, TextAlignment.Center, w - 6);
            return;
        }
        Label(dc, compact ? CompactRate(value) : value, w / 2, h * .32, compact ? 8 : 14, Cyan, true, TextAlignment.Center, w - 6);
        Label(dc, compact ? CompactRate(caption) : caption, w / 2, h * .69, compact ? 8 : 14, Coral, true, TextAlignment.Center, w - 6);

        static string CompactRate(string rate) => rate.Replace(" ", "").Replace("/s", "").Replace("B", "");
    }
}

internal sealed class DesktopCalendarFace(bool acrylic, DayOfWeek? weekStart = null) : WidgetFace
{
    private DateTime date = DateTime.Today;

    internal void Update(DateTime now)
    {
        if (date.Date == now.Date) return;
        date = now;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 200 || h < 100) return;
        var culture = CultureInfo.CurrentCulture;
        double split = w * .36;
        var red = Theme.Brush(acrylic ? "#AAB92B32" : "#B72932");
        if (!acrylic) FacePlate(dc, Paper, 0, 0, w, h);
        Plate(dc, red, 0, 0, split, h);
        var seam = new Pen(Theme.Brush(acrylic ? "#75FFFFFF" : "#957B6B"), 1) { DashStyle = DashStyles.Dot };
        dc.DrawLine(seam, new Point(split + 2, 8), new Point(split + 2, h - 8));
        Label(dc, date.ToString("dddd").ToUpper(culture), split / 2, 34, 11, Chalk, true, TextAlignment.Center, split - 16);
        Label(dc, date.Day.ToString(culture), split / 2, h * .56, 58, Chalk, true, TextAlignment.Center);
        Label(dc, date.Year.ToString(culture), split / 2, h - 19, 12, Chalk, true, TextAlignment.Center);

        Brush localInk = acrylic ? Chalk : Ink;
        Brush quiet = Theme.Brush(acrylic ? "#C2FFFFFF" : "#655661");
        double margin = 13;
        double firstX = split + margin, column = (w - firstX - margin) / 7;
        Label(dc, date.ToString("MMMM").ToUpper(culture), firstX + 2, 18, 12, acrylic ? Theme.Brush("#FFC4B5") : red, true, maxWidth: w - firstX - margin);
        var first = weekStart ?? culture.DateTimeFormat.FirstDayOfWeek;
        for (int index = 0; index < 7; index++)
        {
            var day = (DayOfWeek)(((int)first + index) % 7);
            Label(dc, culture.DateTimeFormat.GetShortestDayName(day).ToUpper(culture), firstX + column * (index + .5),
                36, 8, quiet, true, TextAlignment.Center, column - 2);
        }
        int offset = ((int)new DateTime(date.Year, date.Month, 1).DayOfWeek - (int)first + 7) % 7;
        double row = (h - 51) / 6;
        for (int number = 1; number <= DateTime.DaysInMonth(date.Year, date.Month); number++)
        {
            int cell = offset + number - 1;
            double x = firstX + column * (cell % 7 + .5);
            double y = 48 + row * (cell / 7 + .5);
            bool today = number == date.Day;
            if (today) Plate(dc, Theme.Brush("#C3323B"), x - 9, y - 8, 18, 16, 4);
            Label(dc, number.ToString(culture), x, y, 11, today ? Chalk : localInk, today, TextAlignment.Center);
        }
    }
}

internal sealed class DesktopSystemFace(bool acrylic, WidgetOptions? options = null) : WidgetFace
{
    private static readonly Brush Aqua = Theme.Brush("#8EF4DF"), Sand = Theme.Brush("#F5C699"), Lavender = Theme.Brush("#C8B8F9");
    private readonly Queue<double> history = new();
    private readonly WidgetOptions settings = options ?? WidgetOptions.Default;
    private double? cpu, memory, disk;

    internal void Update(double?[] values)
    {
        (cpu, memory, disk) = (values[0], values[1], values[2]);
        if (Value(settings.Primary) is double sample)
        {
            if (history.Count == 30) history.Dequeue();
            history.Enqueue(sample);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 200 || h < 100) return;
        if (!acrylic) FacePlate(dc, Theme.Brush("#142A2C"), 0, 0, w, h);
        var metrics = settings.VisibleMetrics;
        if (settings.Alternate)
        {
            double columnWidth = (w - 20) / metrics.Count;
            for (int i = 0; i < metrics.Count; i++)
            {
                var metric = metrics[i];
                double x = 10 + columnWidth * (i + .5);
                double radius = Math.Min(40, Math.Min(columnWidth * .36, h * .28));
                WidgetMeter.DrawRing(dc, new Point(x, h * .44), radius, Value(metric) ?? 0, Theme.Brush("#35FFFFFF"), Tint(metric), 5);
                Label(dc, Percent(Value(metric)), x, h * .44, metrics.Count == 1 ? 24 : 16, Chalk, true, TextAlignment.Center);
                Label(dc, Title(metric), x, h * .80, 11, Tint(metric), true, TextAlignment.Center, columnWidth - 10);
            }
            return;
        }
        double height = metrics.Count == 1 ? h - 22 : 88;
        Plate(dc, Theme.Brush(acrylic ? "#52112D31" : "#244347"), 11, 11, w - 22, height, 10);
        var grid = new Pen(Theme.Brush("#2895F8E7"), 1);
        for (int y = 22; y < height + 8; y += 15) dc.DrawLine(grid, new Point(100, y), new Point(w - 18, y));
        for (int x = 104; x < w - 14; x += 16) dc.DrawLine(grid, new Point(x, 17), new Point(x, height + 6));
        var primary = settings.Primary;
        Label(dc, Title(primary), 23, height * .25 + 11, 11, Tint(primary), true, maxWidth: 74);
        Label(dc, Percent(Value(primary)), 22, height * .6 + 11, 29, Chalk, true, maxWidth: 76);
        Trace(dc, history.ToArray(), new Rect(104, 20, w - 123, height - 18), Tint(primary), Theme.Brush("#3786F0CC"), capacity: 30);
        int count = metrics.Count - 1;
        double column = count == 1 ? w - 36 : (w - 54) / 2;
        for (int i = 0; i < count; i++)
        {
            var metric = metrics[i + 1];
            Gauge(Title(metric), Value(metric), Tint(metric), 18 + (column + 18) * i, column);
        }

        void Gauge(string title, double? amount, Brush tint, double x, double width)
        {
            Label(dc, title, x, h - 37, 11, Chalk, true);
            Label(dc, Percent(amount), x + width, h - 37, 11, tint, true, TextAlignment.Right);
            Plate(dc, Theme.Brush("#36FFFFFF"), x, h - 24, width, 5, 2.5);
            Plate(dc, tint, x, h - 24, width * Math.Clamp(amount ?? 0, 0, 1), 5, 2.5);
        }
    }

    private string Title(PerformanceMetric metric) => metric == PerformanceMetric.Disk ? "Disk " + WidgetDrives.Selection(settings.Drive) : WidgetOptions.MetricName(metric);
    private double? Value(PerformanceMetric metric) => metric switch { PerformanceMetric.Memory => memory, PerformanceMetric.Disk => disk, _ => cpu };
    private static Brush Tint(PerformanceMetric metric) => metric switch { PerformanceMetric.Memory => Sand, PerformanceMetric.Disk => Lavender, _ => Aqua };
    private static string Percent(double? amount) => amount is double level ? $"{level:P0}" : "—";
}

internal sealed class DesktopBatteryFace(bool acrylic) : WidgetFace
{
    private double? level;
    private string value = "—", state = "";

    internal void Update(double? charge, string display, string description)
    {
        (level, value, state) = (charge, display, description);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 215 || h < 110) return;
        if (!acrylic) FacePlate(dc, Theme.Brush("#213125"), 0, 0, w, h);
        var housing = Theme.Brush(acrylic ? "#AD213D2F" : "#375143");
        var accent = Theme.Brush(level is < .12 ? "#F49986" : level is < .25 ? "#F2CD7D" : "#BDF498");
        double x = 17, y = 18, body = w - 48, batteryHeight = h - 60;
        Plate(dc, housing, x + body - 3, y + batteryHeight * .34, 17, batteryHeight * .32, 4);
        Plate(dc, housing, x, y, body, batteryHeight, 13);
        var inside = new Rect(x + 5, y + 5, body - 10, batteryHeight - 10);
        dc.PushClip(new RectangleGeometry(inside, 9, 9));
        double charge = level ?? (value == "AC" ? 1 : 0);
        double fillWidth = inside.Width * charge;
        double edge = inside.Left + fillWidth;
        Plate(dc, accent, inside.Left, inside.Top, fillWidth, inside.Height);
        for (int i = 1; i <= 9; i++)
        {
            double mark = inside.Left + i * inside.Width / 10;
            var color = mark < edge ? Theme.Brush("#25213B20") : Theme.Brush("#33FFFFFF");
            dc.DrawLine(new Pen(color, 1), new Point(mark, inside.Bottom - 11), new Point(mark, inside.Bottom));
        }
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, edge, h)));
        Label(dc, value, x + body / 2, y + batteryHeight / 2, 42, Theme.Brush("#203225"), true, TextAlignment.Center);
        dc.Pop();
        dc.PushClip(new RectangleGeometry(new Rect(edge, 0, w - edge, h)));
        Label(dc, value, x + body / 2, y + batteryHeight / 2, 42, Chalk, true, TextAlignment.Center);
        dc.Pop();
        dc.Pop();
        Label(dc, state, x + 1, h - 22, 12, Chalk, true, maxWidth: w - 36);
    }
}
