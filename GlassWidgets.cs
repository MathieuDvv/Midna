using System;
using System.Collections.Generic;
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
            "calendar" => new GlassCalendar(!desktop || acrylic, selected),
            "clock" => new GlassClock(!desktop || acrylic, selected),
            "battery" => new GlassBattery(!desktop || acrylic, selected),
            "system" => new GlassSystem(!desktop || acrylic, selected),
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

    protected static Grid Padded(UIElement content)
    {
        var grid = new Grid { Margin = new Thickness(18, 15, 18, 15) };
        grid.Children.Add(content);
        return grid;
    }
}

/// <summary>
/// A widget laid out like the media widget: a large picture beside a title and a smaller line, with a slim meter along the
/// bottom in the wide layout.
/// </summary>
internal abstract class CardWidget : GlassWidget
{
    protected const double ArtSize = 100;
    private readonly WidgetPalette palette;
    private readonly Brush track;

    protected CardWidget(WidgetKind kind, bool acrylic) : base(kind, solid: !acrylic)
    {
        palette = WidgetPalette.For(kind);
        (Ink, track) = acrylic ? (Primary, WidgetPalette.GlassTrack) : (palette.Ink, palette.Track);
        if (!acrylic) View.Background = palette.Card;
    }

    protected Brush Ink { get; }

    protected TextBlock Title(double size = 19) => Text("", size, Ink, FontWeights.SemiBold);

    protected TextBlock Line(double size = 12.5)
    {
        var line = Text("", size, Ink);
        line.Opacity = .82;
        return line;
    }

    protected WidgetMeter Meter() => new(track, Ink, perimeter: false) { Height = 4, Radius = 2, FollowsInk = true };

    /// <param name="round">Shows the picture as a disc instead of a tile.</param>
    protected void Compose(WidgetArt? art, UIElement content, WidgetMeter? strip = null, bool round = false)
    {
        var layout = new Grid { Margin = new Thickness(16, 12, 16, 14) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (art is not null)
            layout.Children.Add(new Border
            {
                Width = ArtSize, Height = ArtSize, CornerRadius = new CornerRadius(round ? ArtSize / 2 : 14), Background = palette.Art, Child = art,
                VerticalAlignment = VerticalAlignment.Center
            });
        var words = new Grid { Margin = new Thickness(art is null ? 0 : 16, 0, 0, 0) };
        words.Children.Add(content);
        Grid.SetColumn(words, 1);
        layout.Children.Add(words);
        if (strip is not null)
        {
            strip.Margin = new Thickness(0, 12, 0, 0);
            Grid.SetRow(strip, 1);
            Grid.SetColumnSpan(strip, 2);
            layout.Children.Add(strip);
        }
        View.Content = layout;
    }

    protected static StackPanel Stack(params UIElement[] lines)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var line in lines) stack.Children.Add(line);
        return stack;
    }

    protected static string Capitalized(string text, CultureInfo culture) => text.Length > 0 ? char.ToUpper(text[0], culture) + text[1..] : text;
}

/// <summary>Today's date beside the month.</summary>
internal sealed class GlassCalendar : CardWidget
{
    private readonly DateArt art = new() { Corner = 14 };
    private readonly TextBlock month, weekday, date, note;
    private readonly UniformGrid days = new() { Columns = 7 };
    private readonly WidgetOptions options;
    private DateTime shown;

    internal GlassCalendar(bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.Calendar, acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        month = Title(13);
        month.Margin = new Thickness(5, 0, 0, 3);
        (weekday, date, note) = (Title(), Line(), Line());
        var grid = new DockPanel();
        DockPanel.SetDock(month, Dock.Top);
        grid.Children.Add(month);
        grid.Children.Add(days);
        if (this.options.Alternate)
        {
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            date.Margin = new Thickness(0, 2, 0, 0);
            layout.Children.Add(Stack(weekday, date, note));
            Grid.SetColumn(grid, 1);
            layout.Children.Add(grid);
            Compose(null, layout);
        }
        else Compose(art, grid);
        Update(DateTime.Now);
    }

    internal override void Update(DateTime now)
    {
        if (now.Date == shown) return;
        shown = now.Date;
        art.Update(now);
        var culture = CultureInfo.CurrentCulture;
        weekday.Text = Capitalized(culture.DateTimeFormat.GetDayName(now.DayOfWeek), culture);
        date.Text = now.ToString("d MMMM", culture);
        note.Text = $"Week {ISOWeek.GetWeekOfYear(now)}";
        month.Text = Capitalized(now.ToString("MMMM yyyy", culture), culture);
        Describe(now.ToString("D", culture));
        days.Children.Clear();
        var first = options.WeekStart;
        for (int index = 0; index < 7; index++)
        {
            string name = culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)first + index) % 7)).ToUpper(culture);
            Cell(name[..1], 9.5, .6);
        }
        int offset = ((int)new DateTime(now.Year, now.Month, 1).DayOfWeek - (int)first + 7) % 7;
        for (int index = 0; index < offset; index++) days.Children.Add(new Border());
        int count = DateTime.DaysInMonth(now.Year, now.Month);
        days.Rows = 1 + (offset + count + 6) / 7;
        for (int number = 1; number <= count; number++)
        {
            bool weekend = new DateTime(now.Year, now.Month, number).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            Cell(number.ToString(culture), 10.5, weekend ? .62 : 1, number == now.Day);
        }

        void Cell(string value, double size, double opacity, bool today = false)
        {
            var label = today ? new TextBlock { Text = value, FontSize = size, FontFamily = Theme.UiFont, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
                : Text(value, size, Ink, FontWeights.Medium);
            label.Opacity = opacity;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            days.Children.Add(today ? new Border { Width = 20, Height = 17, CornerRadius = new CornerRadius(5), Background = Theme.Brush("#E23B32"), Child = label } : label);
        }
    }
}

/// <summary>A dial beside the time and date, with how much of the day has passed.</summary>
internal sealed class GlassClock : CardWidget
{
    private readonly ClockArt art;
    private readonly TextBlock time, date;
    private readonly WidgetMeter? day;
    private readonly WidgetOptions options;

    internal GlassClock(bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.Clock, acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        bool round = this.options.Alternate;
        art = new ClockArt { Corner = round ? ArtSize / 2 : 14 };
        time = Title(38);
        time.LineHeight = 44;
        time.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        date = Line(13);
        if (!round) day = Meter();
        Compose(art, Stack(time, date), day, round);
        Update(DateTime.Now);
    }

    internal override void Update(DateTime now)
    {
        now = options.ClockTime(now);
        var culture = CultureInfo.CurrentCulture;
        bool utc = options.Content == "utc";
        art.Update(now);
        time.Text = LockClock.Time(now);
        date.Text = Capitalized(now.ToString(utc ? "ddd d MMMM" : "dddd d MMMM", culture), culture) + (utc ? " · UTC" : "");
        // Steps of a minute, so the meter is not drawn again every second.
        if (day is not null) day.Fraction = Math.Floor(now.TimeOfDay.TotalMinutes) / 1440;
        Describe(now.ToString("t", culture) + " · " + now.ToString("D", culture) + (utc ? " · UTC" : ""));
    }
}

/// <summary>Charge level and power source.</summary>
internal sealed class GlassBattery : CardWidget
{
    private readonly BatteryArt art = new() { Corner = 14 };
    private readonly TextBlock percent, state;
    private readonly WidgetMeter? level;
    private readonly WidgetOptions options;
    private long next;

    internal GlassBattery(bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.Battery, acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        percent = Title(38);
        percent.LineHeight = 44;
        percent.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        state = Line(13);
        state.TextWrapping = TextWrapping.Wrap;
        if (!this.options.Alternate) level = Meter();
        Compose(art, Stack(percent, state), level);
        Update(DateTime.Now);
    }

    internal override void Update(DateTime now)
    {
        if (Environment.TickCount64 < next) return;
        next = Environment.TickCount64 + 5000;
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        var status = power.BatteryChargeStatus;
        bool plugged = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        if (status == System.Windows.Forms.BatteryChargeStatus.Unknown) { Show(0, "—", "Battery reading unavailable", false); return; }
        if (status.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)) { Show(null, "AC", "Running on wall power", true); return; }
        double charge = Math.Clamp(power.BatteryLifePercent, 0, 1);
        Show(charge, Math.Round(charge * 100).ToString(CultureInfo.CurrentCulture) + "%",
            status.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging) ? "Charging" : plugged ? "Plugged in" :
            options.Content != "state" && power.BatteryLifeRemaining is int seconds and > 0 ? $"{Duration(seconds)} remaining" : "On battery", plugged);
    }

    private void Show(double? charge, string amount, string description, bool plugged)
    {
        art.Update(charge, amount, plugged, ring: options.Alternate);
        percent.Text = amount;
        state.Text = description;
        if (level is not null) level.Fraction = charge ?? 1;
        Describe(charge is null || amount == "—" ? description : $"Battery {amount}, {description}");
    }

    private static string Duration(int seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{span.Minutes} min";
    }
}

/// <summary>The main reading as a graph or ring, with the other readings beside it.</summary>
internal sealed class GlassSystem : CardWidget
{
    private const int Samples = 30;
    private readonly UsageArt art = new(Samples) { Corner = 14 };
    private readonly TextBlock title, detail;
    private readonly WidgetMeter? main;
    private readonly (PerformanceMetric Metric, TextBlock Value, WidgetMeter Meter)[] others;
    private readonly Queue<double> history = new();
    private readonly PerformanceSampler sampler = new();
    private readonly WidgetOptions options;
    private long next;
    private bool reading, stopped;

    internal GlassSystem(bool acrylic = true, WidgetOptions? options = null) : base(WidgetCatalog.System, acrylic)
    {
        this.options = options ?? WidgetOptions.Default;
        title = Title();
        title.Text = Name(this.options.Primary);
        detail = Line();
        detail.Text = "Reading…";
        var words = Stack(title, detail);
        others = this.options.VisibleMetrics.Skip(1).Select(metric =>
        {
            var name = Text(Name(metric), 12, Ink);
            var value = Text("—", 12, Ink, FontWeights.SemiBold);
            var meter = Meter();
            meter.Margin = new Thickness(0, 3, 0, 0);
            DockPanel.SetDock(value, Dock.Right);
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(value);
            row.Children.Add(name);
            words.Children.Add(row);
            words.Children.Add(meter);
            return (metric, value, meter);
        }).ToArray();
        if (!this.options.Alternate) main = Meter();
        Compose(art, words, main);
        sampler.Prime();
        next = Environment.TickCount64 + 700;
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
            Show(reading);
        }
        finally { reading = false; }
    }

    private void Show(PerformanceReading reading)
    {
        double? level = reading.Value(options.Primary);
        if (level is double sample)
        {
            if (history.Count == Samples) history.Dequeue();
            history.Enqueue(sample);
        }
        art.Update(level, Percent(level), history.ToArray(), ring: options.Alternate);
        detail.Text = level is null ? "Unavailable" : options.Primary == PerformanceMetric.Memory && reading.MemoryTotal > 0
            ? $"{reading.MemoryUsed / Gigabyte:0.0} of {reading.MemoryTotal / Gigabyte:0} GB" : Percent(level) + (options.Primary == PerformanceMetric.Disk ? " used" : " in use");
        if (main is not null) main.Fraction = level ?? 0;
        foreach (var (metric, value, meter) in others)
        {
            value.Text = Percent(reading.Value(metric));
            meter.Fraction = reading.Value(metric) ?? 0;
        }
        Describe(string.Join(", ", options.VisibleMetrics.Select(metric =>
            $"{Name(metric)} {(reading.Value(metric) is null ? "unavailable" : Percent(reading.Value(metric)))}")));
    }

    private const double Gigabyte = 1 << 30;
    private string Name(PerformanceMetric metric) => metric == PerformanceMetric.Disk ? "Disk " + WidgetDrives.Selection(options.Drive) : WidgetOptions.MetricName(metric);
    private static string Percent(double? value) => value is double amount ? Math.Round(amount * 100).ToString(CultureInfo.CurrentCulture) + "%" : "—";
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
