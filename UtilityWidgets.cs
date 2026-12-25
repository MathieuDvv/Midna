using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Midna;

/// <summary>A dock card with an app-sized version and a panel for details and controls, both in the card's color.</summary>
internal abstract class UtilityWidget : IDockWidget
{
    private readonly Button button;
    private readonly DockCard card;
    private readonly ToolTip tip;
    private readonly TextBlock panelTitle, panelDetail;
    private string value = "", description = "";
    private WidgetPanel? panel;
    private bool compact, placed;

    /// <param name="art">Makes the picture for a tile with the given corner radius; true when it stands alone.</param>
    protected UtilityWidget(WidgetKind kind, double width, double titleSize, Func<double, bool, WidgetArt> art, bool controls = false)
    {
        Kind = kind;
        Colors = WidgetPalette.For(kind);
        (CardArt, TileArt, PanelArt) = (art(8, false), art(9, true), art(12, false));
        Controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, -4, -2) };
        card = new DockCard(Colors, width, titleSize, CardArt, TileArt, controls ? Controls : null);
        panelTitle = Text("", 22, true);
        panelDetail = Text("", 13);
        button = Theme.Button(card, kind.Name, ButtonLook.Plain);
        button.Focusable = true;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(4, 0, 4, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Click += (_, _) => TogglePanel();
        tip = Theme.Tip(button, kind.Name);
    }

    public WidgetKind Kind { get; }
    public FrameworkElement View => button;
    public bool Available => true;
    public event Action? AvailabilityChanged { add { } remove { } }
    public event Action<bool>? PopupChanged;
    protected WidgetPalette Colors { get; }
    protected WidgetArt CardArt { get; }
    protected WidgetArt TileArt { get; }
    protected WidgetArt PanelArt { get; }
    protected StackPanel Controls { get; }

    public bool Compact
    {
        get => compact;
        set { if (compact != value) { compact = value; card.Compact = value; } }
    }

    public bool Placed
    {
        get => placed;
        set
        {
            if (placed == value) return;
            placed = value;
            if (!value) panel?.Close();
            PlacementChanged();
        }
    }

    public abstract void Update(DateTime now);
    public virtual void Configure(WidgetOptions options) { }
    protected virtual void PlacementChanged() { }
    protected abstract StackPanel CreatePanel();
    protected virtual void PanelClosed() { }

    protected void Show(string value, string description)
    {
        if (this.value == value && this.description == description) return;
        (this.value, this.description) = (value, description);
        card.Show(value, description);
        panelTitle.Text = value;
        panelDetail.Text = description;
        tip.Content = $"{Kind.Name} · {value} · {description}";
        AutomationProperties.SetName(button, $"{Kind.Name}, {value}, {description}");
    }

    private void TogglePanel()
    {
        if (panel is not null) { panel.Close(); return; }
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        panelDetail.Margin = new Thickness(0, 3, 0, 0);
        words.Children.Add(panelTitle);
        words.Children.Add(panelDetail);
        var art = DockCard.Tile(Colors.Art, 76, 12, PanelArt);
        var header = new DockPanel();
        header.Children.Add(art);
        header.Children.Add(words);
        var body = new StackPanel { Margin = new Thickness(18) };
        body.Children.Add(header);
        var content = CreatePanel();
        content.Margin = new Thickness(0, 16, 0, 0);
        body.Children.Add(content);
        body.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != System.Windows.Input.Key.Escape) return;
            args.Handled = true;
            panel?.Close();
        };
        panel = new WidgetPanel(button, body, 320, Colors.Card);
        panel.Closed += () =>
        {
            panel = null;
            // The next panel shows the same title and picture again.
            words.Children.Clear();
            foreach (var layer in art.Children) if (layer is Border { Child: WidgetArt } tile) tile.Child = null;
            PanelClosed();
            PopupChanged?.Invoke(false);
        };
        PopupChanged?.Invoke(true);
        panel.Open();
    }

    protected TextBlock Text(string value, double size, bool bold = false) => new()
    {
        Text = value, FontSize = size, Foreground = Colors.Ink, FontFamily = Theme.UiFont, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    protected Button Control(object content, string name, Action action)
    {
        var control = Theme.Button(content, name, ButtonLook.Pill);
        control.Focusable = true;
        control.Height = 31;
        control.Background = Colors.Soft;
        control.ToolTip = name;
        control.Click += (_, _) => action();
        return control;
    }
}

internal sealed class CalendarWidget : UtilityWidget
{
    private DateTime today, month;
    private StackPanel? calendar;
    private TextBlock? heading;
    private WidgetOptions options = WidgetOptions.Default;

    internal CalendarWidget() : base(WidgetCatalog.Calendar, 150, 14, (corner, alone) => new DateArt { Corner = corner, Alone = alone }) => Update(DateTime.Now);

    public override void Configure(WidgetOptions value)
    {
        if (options == value) return;
        options = value;
        DrawDate();
        DrawMonth();
    }

    public override void Update(DateTime now)
    {
        if (today == now.Date) return;
        bool followToday = month.Year == today.Year && month.Month == today.Month;
        today = now.Date;
        DrawDate();
        string weekday = today.ToString("dddd");
        Show(char.ToUpper(weekday[0], CultureInfo.CurrentCulture) + weekday[1..], today.ToString("MMM yyyy"));
        if (followToday) month = FirstOfMonth(today);
        DrawMonth();
    }

    private void DrawDate()
    {
        foreach (var art in new[] { CardArt, TileArt, PanelArt }) ((DateArt)art).Update(today, page: options.Alternate);
    }

    protected override StackPanel CreatePanel()
    {
        month = FirstOfMonth(today);
        var content = new StackPanel();
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal };
        navigation.Children.Add(Control(Theme.Symbol("\uE76B", 11, Colors.Ink), "Previous month", () => MoveMonth(-1)));
        navigation.Children.Add(Control(Theme.Symbol("\uE76C", 11, Colors.Ink), "Next month", () => MoveMonth(1)));
        DockPanel.SetDock(navigation, System.Windows.Controls.Dock.Right);
        row.Children.Add(navigation);
        heading = Text("", 14, true);
        row.Children.Add(heading);
        content.Children.Add(row);
        calendar = new StackPanel();
        content.Children.Add(calendar);
        var todayButton = Control(Text("Today", 12, true), "Go to today", () => { month = FirstOfMonth(today); DrawMonth(); });
        todayButton.HorizontalAlignment = HorizontalAlignment.Left;
        todayButton.Margin = new Thickness(0, 9, 0, 0);
        content.Children.Add(todayButton);
        DrawMonth();
        return content;
    }

    protected override void PanelClosed() { calendar = null; heading = null; }

    private static DateTime FirstOfMonth(DateTime date) => new(date.Year, date.Month, 1);

    private void MoveMonth(int offset)
    {
        if (offset < 0 && month == DateTime.MinValue || offset > 0 && month.Year == 9999 && month.Month == 12) return;
        month = month.AddMonths(offset);
        DrawMonth();
    }

    private void DrawMonth()
    {
        if (calendar is null || heading is null) return;
        var format = (DateTimeFormatInfo)CultureInfo.CurrentCulture.DateTimeFormat.Clone();
        // This grid uses Gregorian dates, with localized names and first day of the week.
        if (format.Calendar is not GregorianCalendar) format = CultureInfo.InvariantCulture.DateTimeFormat;
        string name = month.ToString("Y", format);
        heading.Text = char.ToUpper(name[0], CultureInfo.CurrentCulture) + name[1..];
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7 };
        int first = (int)options.WeekStart;
        int indent = (7 + (int)month.DayOfWeek - first) % 7;
        for (int i = 0; i < 7; i++) Cell(format.GetShortestDayName((DayOfWeek)((first + i) % 7)), false, true);
        int days = DateTime.DaysInMonth(month.Year, month.Month);
        for (int i = 0; i < 42; i++)
        {
            int number = i - indent + 1;
            bool inMonth = number >= 1 && number <= days;
            Cell(inMonth ? number.ToString(CultureInfo.CurrentCulture) : "", inMonth && month.AddDays(number - 1) == today, false);
        }
        calendar.Children.Clear();
        calendar.Children.Add(grid);

        void Cell(string value, bool active, bool weekday)
        {
            var label = Text(value, weekday ? 11 : 12, active);
            if (active) label.Foreground = Brushes.White;
            if (weekday) label.Opacity = .6;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            grid.Children.Add(new Border { Height = 29, CornerRadius = new CornerRadius(8), Background = active ? Colors.Art : null, Margin = new Thickness(2, 1, 2, 1), Child = label });
        }
    }
}

internal sealed class FocusWidget : UtilityWidget
{
    private static readonly Geometry Restart = RestartGlyph();
    private readonly Button play;
    private WidgetMeter? timeline;
    private Button? panelPlay;
    private Button[] presetButtons = [];
    private static readonly int[] Presets = [5, 15, 25, 50];
    private int minutes = 25, shownSeconds = -1;
    private TimeSpan remaining = TimeSpan.FromMinutes(25);
    private readonly Stopwatch elapsed = new();
    private bool finished;
    private WidgetOptions options = WidgetOptions.Default;
    private int? pendingDuration;

    internal FocusWidget() : base(WidgetCatalog.Focus, 178, 18, (corner, alone) => new TimerArt { Corner = corner, Alone = alone }, controls: true)
    {
        play = DockCard.Transport(MediaWidget.Glyphs.Play, 12, 26, "Start focus timer", Colors.Ink, Toggle);
        Controls.Children.Add(DockCard.Transport(Restart, 11, 26, "Reset focus timer", Colors.Ink, Reset));
        Controls.Children.Add(play);
        Redraw();
    }

    public override void Configure(WidgetOptions value)
    {
        if (options == value) return;
        bool durationChanged = options.FocusMinutes != value.FocusMinutes;
        options = value;
        Redraw(true);
        if (durationChanged)
        {
            pendingDuration = options.FocusMinutes;
            if (!elapsed.IsRunning && elapsed.Elapsed == TimeSpan.Zero) Reset();
        }
    }

    public override void Update(DateTime now)
    {
        if (!elapsed.IsRunning) return;
        if (Left <= TimeSpan.Zero)
        {
            elapsed.Reset();
            remaining = TimeSpan.Zero;
            finished = true;
        }
        Redraw();
    }

    protected override void PlacementChanged()
    {
        if (!Placed) { minutes = options.FocusMinutes; Reset(); }
    }

    private TimeSpan Left => remaining - elapsed.Elapsed;

    /// <summary>How much of the timer has passed, from 0 to 1, or null while it waits to be started.</summary>
    internal double? Passed => finished ? 1 : elapsed.Elapsed == TimeSpan.Zero ? null : Math.Clamp(elapsed.Elapsed / remaining, 0, 1);

    internal void Start(int duration)
    {
        pendingDuration = duration;
        Reset();
        elapsed.Start();
        Redraw(true);
    }

    private static Geometry RestartGlyph()
    {
        // Three quarters of a circle that ends in an arrowhead.
        var arc = Geometry.Parse("M13.6,8.4 A6.1,6.1 0 1 1 7.5,2.3 L9,2.3").GetWidenedPathGeometry(new Pen(Brushes.Black, .7) { StartLineCap = PenLineCap.Round });
        var glyph = new GeometryGroup { FillRule = FillRule.Nonzero, Children = { arc, Geometry.Parse("M8.8,-.6 L12.4,2.3 L8.8,5.2 Z") } };
        glyph.Freeze();
        return glyph;
    }

    private void Reset()
    {
        if (pendingDuration is int next)
        {
            minutes = next;
            pendingDuration = null;
        }
        elapsed.Reset();
        remaining = TimeSpan.FromMinutes(minutes);
        finished = false;
        Redraw(true);
    }

    private void Toggle()
    {
        if (elapsed.IsRunning)
        {
            elapsed.Stop();
        }
        else
        {
            if (finished) Reset();
            elapsed.Start();
        }
        Redraw(true);
    }

    private void Redraw(bool force = false)
    {
        int seconds = (int)Math.Max(0, Math.Ceiling(Left.TotalSeconds));
        if (!force && seconds == shownSeconds) return;
        shownSeconds = seconds;
        string value = $"{seconds / 60:00}:{seconds % 60:00}";
        double portion = seconds / (minutes * 60.0);
        bool running = elapsed.IsRunning;
        Show(value, finished ? "Time’s up" : running ? "Focusing" : elapsed.Elapsed > TimeSpan.Zero ? "Paused" : "Ready");
        foreach (var art in new[] { CardArt, TileArt, PanelArt }) ((TimerArt)art).Update(portion, value, running, options.Alternate);
        if (timeline is not null) timeline.Fraction = portion;
        string action = (running ? "Pause" : elapsed.Elapsed > TimeSpan.Zero ? "Resume" : "Start") + " focus timer";
        foreach (var button in new[] { play, panelPlay })
        {
            if (button is null || AutomationProperties.GetName(button) == action) continue;
            ((Path)button.Content).Data = running ? MediaWidget.Glyphs.Pause : MediaWidget.Glyphs.Play;
            AutomationProperties.SetName(button, action);
        }
        for (int i = 0; i < presetButtons.Length; i++) presetButtons[i].Background = Presets[i] == minutes ? Colors.Track : Colors.Soft;
    }

    protected override StackPanel CreatePanel()
    {
        var body = new StackPanel();
        timeline = new WidgetMeter(Colors.Track, Colors.Ink, perimeter: false) { Height = 5, Radius = 2.5 };
        body.Children.Add(timeline);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 12) };
        transport.Children.Add(DockCard.Transport(Restart, 21, 52, "Reset focus timer", Colors.Ink, Reset));
        panelPlay = DockCard.Transport(MediaWidget.Glyphs.Play, 24, 60, "Start focus timer", Colors.Ink, Toggle);
        transport.Children.Add(panelPlay);
        foreach (Button button in transport.Children) { button.Height = 46; button.Margin = new Thickness(6, 0, 6, 0); button.Focusable = true; }
        body.Children.Add(transport);
        var presets = new System.Windows.Controls.Primitives.UniformGrid { Columns = Presets.Length };
        presetButtons = Array.ConvertAll(Presets, preset => Control(Text($"{preset} min", 11.5), $"{preset} minute timer", () =>
        {
            if (minutes == preset && pendingDuration is null) return;
            pendingDuration = null;
            minutes = preset;
            Reset();
        }));
        foreach (var button in presetButtons) presets.Children.Add(button);
        body.Children.Add(presets);
        Redraw(true);
        return body;
    }

    protected override void PanelClosed() { timeline = null; panelPlay = null; presetButtons = []; }

}
