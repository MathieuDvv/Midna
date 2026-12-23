using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Windows.Media.Control;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Midna;

/// <summary>
/// A medium widget in the style of macOS, on frosted glass. The same widgets appear on the lock screen and the desktop.
/// </summary>
internal abstract class GlassWidget
{
    internal const double WidthDip = 338, HeightDip = 158, Radius = 22;
    protected static readonly Brush Primary = Brushes.White;
    protected static readonly Brush Secondary = Theme.Brush("#B8FFFFFF");
    protected static readonly Brush Faint = Theme.Brush("#6BFFFFFF");

    protected GlassWidget(WidgetKind kind, bool solid = false)
    {
        Kind = kind;
        UsesBackdrop = !solid;
        View = new GlassSurface(kind.Design is { } design ? Math.Clamp(design.Radius, 0, 25) : Radius, solid: !UsesBackdrop)
        { Width = WidthDip, Height = HeightDip, SnapsToDevicePixels = true };
        System.Windows.Automation.AutomationProperties.SetName(View, kind.Name);
    }

    internal WidgetKind Kind { get; }
    internal GlassSurface View { get; }
    internal bool UsesBackdrop { get; }

    /// <summary>Called about once a second while the widget is shown.</summary>
    internal abstract void Update(DateTime now);

    internal virtual void Stop() { }

    protected void Describe(string value)
    {
        if (System.Windows.Automation.AutomationProperties.GetName(View) != value)
            System.Windows.Automation.AutomationProperties.SetName(View, value);
    }

    internal static GlassWidget? Create(string id, bool desktop = false, bool acrylic = true, WidgetOptions? options = null)
    {
        var selected = desktop ? options ?? WidgetOptions.Default : WidgetOptions.Default;
        return WidgetCatalog.FindGlass(id)?.Id switch
        {
            "calendar" => desktop && !selected.Alternate ? new DesktopCalendarWidget(acrylic, selected) : new GlassCalendar(!desktop || acrylic, selected),
            "clock" => desktop && !selected.Alternate ? new DesktopClockWidget(acrylic, selected) : new GlassClock(!desktop || acrylic, selected),
            "battery" => new GlassBattery(desktop, acrylic, selected),
            "system" => new GlassSystem(desktop, acrylic, selected),
            "media" => new GlassMedia(desktop, acrylic, selected),
            _ => null
        };
    }

    protected static TextBlock Text(string text, double size, Brush brush, FontWeight? weight = null)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = Theme.UiFont
        };
        WidgetChrome.BindInk(label, brush);
        return label;
    }

    /// <summary>A progress ring like macOS's Batteries widget.</summary>
    protected sealed class Ring : Grid
    {
        private readonly Path arc = new() { StrokeThickness = 5.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        private readonly double size;

        internal Ring(double size, Brush color, UIElement? center = null)
        {
            this.size = size;
            Width = Height = size;
            arc.Stroke = color;
            Children.Add(new Ellipse { Stroke = Theme.Brush("#2EFFFFFF"), StrokeThickness = 5.5, Margin = new Thickness(0) });
            Children.Add(arc);
            if (center is not null) Children.Add(center);
        }

        internal Brush Color { set => arc.Stroke = value; }

        internal double Value
        {
            set
            {
                double fraction = Math.Clamp(value, 0, .9999);
                double r = (size - 5.5) / 2, c = size / 2;
                double angle = fraction * 2 * Math.PI;
                var start = new Point(c, c - r);
                var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
                var figure = new PathFigure { StartPoint = start, IsClosed = false };
                if (fraction > 0) figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > .5, SweepDirection.Clockwise, true));
                arc.Data = new PathGeometry([figure]);
            }
        }
    }

    protected static Grid Padded(UIElement content)
    {
        var grid = new Grid { Margin = new Thickness(18, 15, 18, 15) };
        grid.Children.Add(content);
        return grid;
    }
}

internal sealed class DesktopClockWidget : GlassWidget
{
    private readonly StationClockFace face;
    private readonly ToolTip tip;
    private readonly WidgetOptions options;

    internal DesktopClockWidget(bool acrylic, WidgetOptions? options = null) : base(WidgetCatalog.Clock, solid: !acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        face = new StationClockFace(acrylic) { Margin = new Thickness(1) };
        View.Content = face;
        tip = Theme.Tip(View, Kind.Name);
        Update(DateTime.Now);
    }

    internal override void Update(DateTime now)
    {
        now = options.ClockTime(now);
        face.Update(now);
        string label = now.ToString("t") + " · " + now.ToString("D") + (options.Content == "utc" ? " · UTC" : "");
        if (Equals(tip.Content, label)) return;
        tip.Content = label;
        Describe(label);
    }
}

internal sealed class DesktopCalendarWidget : GlassWidget
{
    private readonly DesktopCalendarFace face;

    internal DesktopCalendarWidget(bool acrylic, WidgetOptions? options = null) : base(WidgetCatalog.Calendar, solid: !acrylic)
    {
        View.Content = face = new DesktopCalendarFace(acrylic, options?.WeekStart);
        Update(DateTime.Now);
    }

    internal override void Update(DateTime now)
    {
        face.Update(now);
        Describe(now.ToString("D"));
    }
}

/// <summary>Today and the month, like macOS's Calendar widget.</summary>
internal sealed class GlassCalendar : GlassWidget
{
    private static readonly Brush Red = Theme.Brush("#FF6B63");
    private readonly TextBlock weekday = Text("", 12.5, Red, FontWeights.SemiBold);
    private readonly TextBlock day = Text("", 50, Primary, FontWeights.Normal);
    private readonly TextBlock note = Text("", 11.5, Secondary);
    private readonly TextBlock month = Text("", 11, Red, FontWeights.Bold);
    private readonly UniformGrid days = new() { Columns = 7 };
    private DateTime shown;
    private readonly WidgetOptions options;

    internal GlassCalendar(bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.Calendar, solid: !acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        if (!acrylic) View.Background = Theme.Brush("#29242A");
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel();
        left.Children.Add(weekday);
        day.Margin = new Thickness(-2, -6, 0, 0);
        left.Children.Add(day);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 6, 0, 0);
        left.Children.Add(note);
        layout.Children.Add(left);
        var right = new DockPanel();
        month.Margin = new Thickness(4, 1, 0, 4);
        DockPanel.SetDock(month, Dock.Top);
        right.Children.Add(month);
        right.Children.Add(days);
        Grid.SetColumn(right, 1);
        layout.Children.Add(right);
        View.Content = Padded(layout);
        Update(DateTime.Now);
    }

    internal override void Update(DateTime now)
    {
        if (now.Date == shown) return;
        shown = now.Date;
        var culture = CultureInfo.CurrentCulture;
        weekday.Text = culture.DateTimeFormat.GetDayName(now.DayOfWeek).ToUpper(culture);
        day.Text = now.Day.ToString(culture);
        int week = ISOWeek.GetWeekOfYear(now);
        note.Text = $"Week {week} · Day {now.DayOfYear}";
        month.Text = culture.DateTimeFormat.GetMonthName(now.Month).ToUpper(culture);
        days.Children.Clear();
        var first = options.WeekStart;
        for (int index = 0; index < 7; index++)
        {
            var name = culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)first + index) % 7)).ToUpper(culture);
            var label = Text(name[..1], 9.5, Faint, FontWeights.SemiBold);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            days.Children.Add(label);
        }
        var start = new DateTime(now.Year, now.Month, 1);
        int offset = ((int)start.DayOfWeek - (int)first + 7) % 7;
        for (int index = 0; index < offset; index++) days.Children.Add(new Border());
        int count = DateTime.DaysInMonth(now.Year, now.Month);
        days.Rows = 1 + (offset + count + 6) / 7;
        for (int date = 1; date <= count; date++)
        {
            bool today = date == now.Day;
            var weekend = new DateTime(now.Year, now.Month, date).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var label = Text(date.ToString(culture), 10, today ? Primary : weekend ? Secondary : Primary, today ? FontWeights.Bold : FontWeights.Medium);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            days.Children.Add(today ? new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Red, Child = label } : label);
        }
    }
}

/// <summary>An analog clock with the local time and date.</summary>
internal sealed class GlassClock : GlassWidget
{
    private readonly RotateTransform hour = new(), minute = new(), second = new();
    private readonly TextBlock time = Text("", 34, Primary, FontWeights.SemiBold);
    private readonly TextBlock date = Text("", 12, Secondary);
    private readonly TextBlock zone = Text("", 11, Faint, FontWeights.SemiBold);
    private readonly WidgetOptions options;

    internal GlassClock(bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.Clock, solid: !acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        if (!acrylic) View.Background = Theme.Brush("#24313E");
        const double Size = 124;
        var face = new Grid { Width = Size, Height = Size, VerticalAlignment = VerticalAlignment.Center };
        face.Children.Add(new Ellipse { Fill = Theme.Brush("#F2F4F6FA") });
        var ticks = new Canvas { Width = Size, Height = Size };
        for (int index = 0; index < 12; index++)
        {
            bool major = index % 3 == 0;
            var mark = new Rectangle
            {
                Width = major ? 2.4 : 1.4, Height = major ? 9 : 6, Fill = major ? Theme.Brush("#FF1C1C1E") : Theme.Brush("#8C1C1C1E"),
                RenderTransform = new RotateTransform(index * 30, major ? 1.2 : .7, Size / 2 - 6), RadiusX = 1, RadiusY = 1
            };
            Canvas.SetLeft(mark, Size / 2 - mark.Width / 2);
            Canvas.SetTop(mark, 6);
            ticks.Children.Add(mark);
        }
        face.Children.Add(ticks);
        face.Children.Add(Hand(4, 32, Theme.Brush("#FF1C1C1E"), hour, Size));
        face.Children.Add(Hand(3, 46, Theme.Brush("#FF1C1C1E"), minute, Size));
        face.Children.Add(Hand(1.3, 50, Theme.Brush("#FFFF9F0A"), second, Size));
        face.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Theme.Brush("#FFFF9F0A"), Stroke = Theme.Brush("#FF1C1C1E"), StrokeThickness = 1.2 });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        words.Children.Add(zone);
        words.Children.Add(time);
        words.Children.Add(date);
        var row = new DockPanel();
        row.Children.Add(face);
        row.Children.Add(words);
        View.Content = Padded(row);
        Update(DateTime.Now);
    }

    private static Border Hand(double width, double length, Brush brush, RotateTransform rotation, double size) => new()
    {
        Width = width, Height = length, Background = brush, CornerRadius = new CornerRadius(width / 2), VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, size / 2 - length + 4, 0, 0),
        RenderTransformOrigin = new Point(.5, (length - 4) / length), RenderTransform = rotation
    };

    internal override void Update(DateTime now)
    {
        now = options.ClockTime(now);
        second.Angle = now.Second * 6;
        minute.Angle = now.Minute * 6 + now.Second * .1;
        hour.Angle = now.Hour % 12 * 30 + now.Minute * .5;
        time.Text = LockClock.Time(now);
        var day = now.ToString("dddd d MMMM", CultureInfo.CurrentCulture);
        date.Text = day.Length > 0 ? char.ToUpper(day[0], CultureInfo.CurrentCulture) + day[1..] : day;
        zone.Text = options.Content == "utc" ? "UTC" :
            (TimeZoneInfo.Local.IsDaylightSavingTime(now) ? TimeZoneInfo.Local.DaylightName : TimeZoneInfo.Local.StandardName).ToUpper(CultureInfo.CurrentCulture);
    }
}

/// <summary>Charge level and power source, like macOS's Batteries widget.</summary>
internal sealed class GlassBattery : GlassWidget
{
    private static readonly Brush Green = Theme.Brush("#32D74B"), Yellow = Theme.Brush("#FFD60A"), Red = Theme.Brush("#FF453A");
    private readonly Ring? ring;
    private readonly DesktopBatteryFace? face;
    private readonly TextBlock glyph = Theme.Symbol("\uE7F8", 22, Brushes.White);
    private readonly TextBlock bolt = Theme.Symbol("\uE945", 11, Brushes.White);
    private readonly TextBlock percent = Text("", 40, Primary, FontWeights.SemiBold);
    private readonly TextBlock state = Text("", 12.5, Secondary);
    private long next;
    private readonly WidgetOptions options;

    internal GlassBattery(bool desktop = false, bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.Battery, solid: desktop && !acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        if (desktop && !this.options.Alternate)
        {
            View.Content = face = new DesktopBatteryFace(acrylic);
            Update(DateTime.Now);
            return;
        }
        if (!UsesBackdrop) View.Background = Theme.Brush("#213125");
        var center = new Grid();
        center.Children.Add(glyph);
        bolt.VerticalAlignment = VerticalAlignment.Bottom;
        bolt.Margin = new Thickness(0, 0, 0, 22);
        center.Children.Add(bolt);
        ring = new Ring(96, Green, center) { VerticalAlignment = VerticalAlignment.Center };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 0, 0) };
        words.Children.Add(Text("BATTERY", 11, Faint, FontWeights.Bold));
        words.Children.Add(percent);
        state.TextWrapping = TextWrapping.Wrap;
        words.Children.Add(state);
        var row = new DockPanel();
        row.Children.Add(ring);
        row.Children.Add(words);
        View.Content = Padded(row);
        Update(DateTime.Now);
    }

    internal override void Update(DateTime now)
    {
        if (Environment.TickCount64 < next) return;
        next = Environment.TickCount64 + 5000;
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        var status = power.BatteryChargeStatus;
        bool plugged = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        if (status == System.Windows.Forms.BatteryChargeStatus.Unknown || status.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery))
        {
            face?.Update(null, status == System.Windows.Forms.BatteryChargeStatus.Unknown ? "—" : "AC",
                status == System.Windows.Forms.BatteryChargeStatus.Unknown ? "Battery reading unavailable" : "Running on wall power");
            if (face is not null) Describe(status == System.Windows.Forms.BatteryChargeStatus.Unknown ? "Battery reading unavailable" : "Running on wall power");
            if (ring is null) return;
            ring.Value = 1;
            ring.Color = Green;
            glyph.Text = "\uE83E";
            bolt.Visibility = Visibility.Collapsed;
            percent.Text = "AC";
            state.Text = "Running on power from the wall";
            return;
        }
        double charge = Math.Clamp(power.BatteryLifePercent, 0, 1);
        bool charging = status.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging);
        string amount = Math.Round(charge * 100).ToString(CultureInfo.CurrentCulture) + "%";
        string description = charging ? "Charging" : plugged ? "Plugged in" :
            options.Content != "state" && power.BatteryLifeRemaining is int seconds and > 0 ? $"{Duration(seconds)} remaining" : "On battery";
        if (face is not null)
        {
            face.Update(charge, amount, description);
            Describe($"Battery {amount}, {description}");
            return;
        }
        if (ring is null) return;
        ring.Value = charge;
        ring.Color = plugged ? Green : charge <= .1 ? Red : charge <= .2 ? Yellow : Green;
        glyph.Text = "\uE7F8";
        bolt.Visibility = plugged ? Visibility.Visible : Visibility.Collapsed;
        percent.Text = amount;
        state.Text = description;
    }

    private static string Duration(int seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{span.Minutes} min";
    }
}

/// <summary>Processor, memory and system drive as three rings.</summary>
internal sealed class GlassSystem : GlassWidget
{
    private readonly (Ring Ring, TextBlock Value)[] gauges = new (Ring, TextBlock)[3];
    private readonly DesktopSystemFace? face;
    private readonly PerformanceSampler sampler = new();
    private readonly WidgetOptions options;
    private long next;
    private bool reading, stopped;

    internal GlassSystem(bool desktop = false, bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.System, solid: desktop && !acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        if (desktop)
        {
            View.Content = face = new DesktopSystemFace(acrylic, this.options);
        }
        else
        {
            BuildLockGauges();
        }
        sampler.Prime();
        next = Environment.TickCount64 + 700;
    }

    private void BuildLockGauges()
    {
        var row = new UniformGrid { Columns = 3, Rows = 1 };
        string[] labels = ["CPU", "Memory", "Disk"];
        string[] colors = ["#64D2FF", "#BF5AF2", "#FFD60A"];
        for (int index = 0; index < 3; index++)
        {
            var value = Text("—", 15, Primary, FontWeights.SemiBold);
            value.HorizontalAlignment = HorizontalAlignment.Center;
            value.VerticalAlignment = VerticalAlignment.Center;
            var ring = new Ring(78, Theme.Brush(colors[index]), value) { HorizontalAlignment = HorizontalAlignment.Center };
            var label = Text(labels[index], 11.5, Secondary, FontWeights.SemiBold);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0, 9, 0, 0);
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(ring);
            stack.Children.Add(label);
            row.Children.Add(stack);
            gauges[index] = (ring, value);
            ring.Value = 0;
        }
        View.Content = Padded(row);
    }

    internal override async void Update(DateTime now)
    {
        if (stopped || reading || Environment.TickCount64 < next) return;
        next = Environment.TickCount64 + 2000;
        reading = true;
        try
        {
            var reading = await Task.Run(() => sampler.Read(options.Drive));
            if (stopped) return;
            double?[] values = [reading.Cpu, reading.Memory, reading.Disk];
            if (face is not null)
            {
                face.Update(values);
                Describe(string.Join(", ", options.VisibleMetrics.Select(metric =>
                    $"{(metric == PerformanceMetric.Disk ? "Disk " + reading.Drive : WidgetOptions.MetricName(metric))} {Percent(reading.Value(metric))}")));
                return;
            }
            for (int index = 0; index < 3; index++)
            {
                gauges[index].Ring.Value = values[index] ?? 0;
                gauges[index].Value.Text = values[index] is double value ? Math.Round(value * 100).ToString(CultureInfo.CurrentCulture) + "%" : "—";
            }
        }
        finally { reading = false; }
    }

    private static string Percent(double? value) => value is double amount ? $"{amount:P0}" : "unavailable";
    internal override void Stop() => stopped = true;
}

/// <summary>What's playing, with artwork and transport controls, like the media controls on the macOS lock screen.</summary>
internal sealed class GlassMedia : GlassWidget
{
    private readonly Border art = new() { Width = 92, Height = 92, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock title = Text("Not Playing", 15, Primary, FontWeights.SemiBold);
    private readonly TextBlock artist = Text("", 12.5, Secondary);
    private readonly Path play = new() { Fill = Brushes.White, Stretch = Stretch.Uniform, Height = 17 };
    private readonly StackPanel controls = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 10, 0, 0) };
    private readonly SolidColorBrush surface = new(Color.FromRgb(37, 32, 43));
    private readonly SolidColorBrush ink = new(Colors.White);
    private readonly SolidColorBrush transportFill = new(Colors.White) { Opacity = .17 };
    private readonly WidgetMeter? timeline;
    private readonly bool desktop;
    private readonly WidgetOptions options;
    private SessionManager? manager;
    private Session? session;
    private string key = "";
    private long next, nextTimeline;
    private bool reading, stopped, playing;
    // Windows reports changes on its own threads; the next update reads them. Asking for everything each time instead would
    // create several Windows media objects a second for as long as the widget exists.
    private volatile bool changed = true, sessionChanged = true, timelineChanged;
    private TimeSpan duration, position;
    private DateTimeOffset positionStamp;

    internal GlassMedia(bool desktop = false, bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.Media, solid: desktop && !acrylic)
    {
        this.desktop = desktop;
        this.options = options ?? WidgetOptions.Default;
        if (desktop)
        {
            if (!UsesBackdrop) View.Background = surface;
            art.Width = art.Height = 100;
            art.CornerRadius = new CornerRadius(14);
            title.FontSize = 19;
            title.LineHeight = 22;
            title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            title.TextWrapping = TextWrapping.Wrap;
            title.MaxHeight = 44;
            artist.Margin = new Thickness(0, 2, 0, 0);
            artist.Opacity = .82;
            WidgetChrome.BindInk(title, ink);
            WidgetChrome.BindInk(artist, ink);
            play.Fill = ink;
            timeline = new WidgetMeter(Theme.Brush("#50808080"), ink, perimeter: false)
            {
                Height = 4, Margin = new Thickness(0, 12, 0, 0), Radius = 2, Visibility = Visibility.Hidden
            };
        }
        ShowArt(null);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (!desktop) words.Children.Add(Text("NOW PLAYING", 10.5, Faint, FontWeights.Bold));
        if (!desktop) title.Margin = new Thickness(0, 3, 0, 0);
        words.Children.Add(title);
        words.Children.Add(artist);
        controls.Children.Add(Control(MediaWidget.Glyphs.Previous, 15, "Previous track", item => item.TrySkipPreviousAsync()));
        var toggle = Control(MediaWidget.Glyphs.Play, 17, "Play or pause", item => item.TryTogglePlayPauseAsync());
        ((Grid)toggle.Content).Children.Clear();
        ((Grid)toggle.Content).Children.Add(play);
        play.Data = MediaWidget.Glyphs.Play;
        controls.Children.Add(toggle);
        controls.Children.Add(Control(MediaWidget.Glyphs.Next, 15, "Next track", item => item.TrySkipNextAsync()));
        if (timeline is not null)
        {
            toggle.Background = transportFill;
            toggle.Margin = new Thickness(4, 0, 4, 0);
            View.Content = DesktopLayout(words, timeline);
        }
        else
        {
            words.Margin = new Thickness(16, 0, 0, 0);
            words.Children.Add(controls);
            var row = new DockPanel();
            row.Children.Add(art);
            row.Children.Add(words);
            View.Content = Padded(row);
        }
        _ = Connect();
    }

    private Grid DesktopLayout(StackPanel words, WidgetMeter progress)
    {
        var layout = new Grid { Margin = new Thickness(16, 12, 16, 14) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(art);

        var details = new Grid { Margin = new Thickness(14, 4, 0, 4) };
        details.RowDefinitions.Add(new RowDefinition());
        details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.Margin = new Thickness(0);
        Grid.SetRow(controls, 1);
        details.Children.Add(words);
        details.Children.Add(controls);
        Grid.SetColumn(details, 1);
        layout.Children.Add(details);
        if (options.Alternate)
        {
            layout.RowDefinitions[1].Height = new GridLength(0);
            progress.Margin = new Thickness(0, 7, 0, 0);
            words.Children.Add(progress);
        }
        else
        {
            Grid.SetRow(progress, 1);
            Grid.SetColumnSpan(progress, 2);
            layout.Children.Add(progress);
        }
        return layout;
    }

    private async Task Connect()
    {
        try { manager = await Task.Run(async () => await SessionManager.RequestAsync()); }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { }
        if (stopped || manager is null) return;
        manager.CurrentSessionChanged += SessionChanged;
        next = 0;
        Update(DateTime.Now);
    }

    private void SessionChanged(SessionManager sender, CurrentSessionChangedEventArgs args) => sessionChanged = true;
    private void PropertiesChanged(Session sender, MediaPropertiesChangedEventArgs args) => changed = true;
    private void PlaybackChanged(Session sender, PlaybackInfoChangedEventArgs args) => changed = true;
    private void TimelineChanged(Session sender, TimelinePropertiesChangedEventArgs args) => timelineChanged = true;

    private void Attach(Session? current)
    {
        if (session == current) return;
        if (session is { } old)
        {
            old.MediaPropertiesChanged -= PropertiesChanged;
            old.PlaybackInfoChanged -= PlaybackChanged;
            if (ShowsTimeline) old.TimelinePropertiesChanged -= TimelineChanged;
        }
        session = current;
        if (current is null) return;
        current.MediaPropertiesChanged += PropertiesChanged;
        current.PlaybackInfoChanged += PlaybackChanged;
        if (ShowsTimeline) current.TimelinePropertiesChanged += TimelineChanged;
    }

    private bool ShowsTimeline => timeline is not null && options.Content != "hidden";

    private Button Control(Geometry glyph, double height, string name, Func<Session, Windows.Foundation.IAsyncOperation<bool>> action)
    {
        var content = new Grid { Width = desktop ? 34 : 40, Height = 34 };
        content.Children.Add(new Path { Data = glyph, Fill = desktop ? ink : Brushes.White, Stretch = Stretch.Uniform, Height = height, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var button = Theme.Button(content, name, desktop ? ButtonLook.Pill : ButtonLook.Plain);
        button.Padding = new Thickness(0);
        if (desktop) button.Margin = new Thickness(0);
        button.Click += (_, _) =>
        {
            if (session is not { } current) return;
            _ = Task.Run(async () =>
            {
                try { await action(current); }
                catch (Exception error) when (error is COMException or InvalidOperationException) { }
            });
            next = Environment.TickCount64 + 350;
        };
        return button;
    }

    internal override async void Update(DateTime now)
    {
        if (stopped || reading || manager is null) return;
        // Look again now and then even without a report, in case one was missed.
        bool overdue = Environment.TickCount64 >= next;
        if (!changed && !sessionChanged && !overdue) { FollowTimeline(); return; }
        next = Environment.TickCount64 + 15_000;
        reading = true;
        try
        {
            if (sessionChanged || overdue)
            {
                sessionChanged = false;
                Attach(manager.GetCurrentSession());
            }
            changed = false;
            if (session is not { } current) { Show("Not Playing", "", null, false, ""); return; }
            var properties = await current.TryGetMediaPropertiesAsync();
            if (stopped) return;
            playing = current.GetPlaybackInfo()?.PlaybackStatus == PlaybackStatus.Playing;
            if (properties is null || string.IsNullOrWhiteSpace(properties.Title)) { Show("Not Playing", "", null, false, ""); return; }
            string name = properties.Title.Trim();
            string by = (string.IsNullOrWhiteSpace(properties.Artist) ? properties.AlbumTitle : properties.Artist)?.Trim() ?? "";
            string identity = current.SourceAppUserModelId + "\n" + name + "\n" + by + "\n" + properties.AlbumTitle;
            ImageSource? image = null;
            bool newArt = identity != key;
            if (newArt && properties.Thumbnail is { } thumbnail) image = await Load(thumbnail);
            Show(name, by, image, playing, identity, newArt);
            if (ShowsTimeline && !stopped) ReadTimeline(current);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { next = Environment.TickCount64 + 1500; }
        finally { reading = false; }
    }

    private void Show(string name, string by, ImageSource? image, bool playing, string identity, bool newArt = true)
    {
        if (stopped) return;
        title.Text = name;
        artist.Text = by;
        if (desktop) title.ToolTip = name;
        play.Data = playing ? MediaWidget.Glyphs.Pause : MediaWidget.Glyphs.Play;
        controls.IsEnabled = identity.Length > 0;
        if (identity.Length == 0 && timeline is not null) timeline.Visibility = Visibility.Hidden;
        if (newArt) ShowArt(image);
        key = identity;
    }

    private void FollowTimeline()
    {
        if (!ShowsTimeline || key.Length == 0 || session is not { } current || Environment.TickCount64 < nextTimeline) return;
        try
        {
            if (timelineChanged) ReadTimeline(current);
            else ShowTimeline();
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { next = 0; }
    }

    private void ReadTimeline(Session current)
    {
        timelineChanged = false;
        var value = current.GetTimelineProperties();
        duration = value.EndTime - value.StartTime;
        position = value.Position - value.StartTime;
        positionStamp = value.LastUpdatedTime;
        timeline!.Visibility = duration.TotalSeconds >= 1 ? Visibility.Visible : Visibility.Hidden;
        ShowTimeline();
    }

    /// <summary>Moves the timeline along from the position Windows last reported.</summary>
    private void ShowTimeline()
    {
        nextTimeline = Environment.TickCount64 + 1500;
        if (timeline is not { Visibility: Visibility.Visible }) return;
        TimeSpan now = position, age = DateTimeOffset.UtcNow - positionStamp;
        if (playing && age.TotalSeconds is > 0 and < 3600) now += age;
        timeline.Fraction = now.TotalSeconds / duration.TotalSeconds;
    }

    private void ShowArt(ImageSource? image)
    {
        if (!UsesBackdrop)
        {
            surface.Color = image is BitmapSource bitmap ? MediaWidget.CoverAccent(bitmap) : Color.FromRgb(37, 32, 43);
            ink.Color = MediaWidget.ContrastInk(surface.Color);
            transportFill.Color = ink.Color;
        }
        if (image is not null) { art.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill }; art.Child = null; return; }
        art.Background = desktop ? Theme.Brush("#443A4A") : new LinearGradientBrush(Color.FromRgb(255, 95, 120), Color.FromRgb(175, 60, 200), 45);
        art.Child = new Path { Data = MediaWidget.Glyphs.Note, Fill = Brushes.White, Stretch = Stretch.Uniform, Height = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    private static async Task<ImageSource?> Load(Windows.Storage.Streams.IRandomAccessStreamReference thumbnail)
    {
        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            using var input = stream.AsStream();
            var memory = new MemoryStream();
            await input.CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 256;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or COMException or FileFormatException) { return null; }
    }

    internal override void Stop()
    {
        stopped = true;
        if (manager is not null) manager.CurrentSessionChanged -= SessionChanged;
        Attach(null);
    }
}
