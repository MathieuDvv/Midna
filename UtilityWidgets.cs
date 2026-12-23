using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Midna;

/// <summary>A two-line dock card with an app-sized version and a panel for details and controls.</summary>
internal abstract class UtilityWidget : IDockWidget
{
    private readonly Button button;
    private readonly Border frame;
    private readonly StackPanel words = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock primary = Text("", 19, Brushes.White, true);
    private readonly TextBlock secondary = Text("", 11, Theme.Brush("#BDFFFFFF"));
    private readonly ToolTip tip;
    private readonly double width;
    private readonly WidgetMeter? progress;
    private readonly bool centered;
    private WidgetPanel? panel;
    private bool compact, placed;
    private bool roundTimer;

    protected UtilityWidget(WidgetKind kind, double width, bool centered = false)
    {
        Kind = kind;
        this.width = width;
        this.centered = centered;
        Accent = Theme.Brush(kind.Accent);
        frame = new Border
        {
            Background = Theme.Brush(WidgetCatalog.DockSurface), BorderBrush = Theme.Brush(WidgetCatalog.DockStroke), BorderThickness = new Thickness(1)
        };
        var layers = new Grid();
        if (centered)
        {
            frame.Background = Theme.Brush("#382119");
            frame.BorderThickness = new Thickness(0);
            progress = new WidgetMeter(Theme.Brush("#80523A"), Accent, perimeter: true);
            layers.Children.Add(progress);
            primary.Foreground = Theme.Brush("#FFF0D6");
            secondary.Foreground = Theme.Brush("#FFAD81");
            primary.HorizontalAlignment = secondary.HorizontalAlignment = HorizontalAlignment.Center;
            words.Children.Add(primary);
            words.Children.Add(secondary);
            layers.Children.Add(words);
        }
        WidgetChrome.BindLayer(frame, Border.BackgroundProperty, frame.Background);
        WidgetChrome.BindInk(primary, primary.Foreground);
        WidgetChrome.BindInk(secondary, secondary.Foreground);
        frame.Child = layers;
        primary.FontWeight = FontWeights.Bold;
        primary.LineHeight = 23;
        primary.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        button = Theme.Button(frame, kind.Name, ButtonLook.Plain);
        button.Focusable = true;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(3, 0, 3, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Click += (_, _) => TogglePanel();
        button.MouseEnter += (_, _) =>
        {
            if (!WidgetChrome.Appearance(frame).ReplacesOutline) frame.BorderBrush = Theme.Brush("#55FFFFFF");
        };
        button.MouseLeave += (_, _) => frame.BorderBrush = Theme.Brush(WidgetCatalog.DockStroke);
        tip = Theme.Tip(button, kind.Name);
        ApplyMode();
    }

    public WidgetKind Kind { get; }
    public FrameworkElement View => button;
    public bool Available => true;
    public event Action? AvailabilityChanged { add { } remove { } }
    public event Action<bool>? PopupChanged;
    protected Brush Accent { get; }

    public bool Compact
    {
        get => compact;
        set
        {
            if (compact == value) return;
            compact = value;
            ApplyMode();
        }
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
    protected void SetProgress(double value) { if (progress is not null) progress.Fraction = value; }

    private void ApplyMode()
    {
        frame.Width = compact ? Icons.DockIconSize : width;
        frame.Height = compact ? Icons.DockIconSize : 54;
        frame.CornerRadius = new CornerRadius(compact ? 11 : 15);
        secondary.Visibility = compact || roundTimer ? Visibility.Collapsed : Visibility.Visible;
        if (centered)
        {
            progress!.Radius = compact ? 11 : 15;
            primary.FontSize = compact ? 11.5 : roundTimer ? 15 : 25;
            primary.LineHeight = compact ? 16 : 27;
        }
    }

    protected void SetTimerRing(bool ring)
    {
        roundTimer = ring;
        progress!.Circular = ring;
        ApplyMode();
    }

    protected void SetFace(FrameworkElement face)
    {
        frame.Background = Brushes.Transparent;
        frame.BorderThickness = new Thickness(0);
        frame.Child = face;
    }

    protected void Show(string value, string description)
    {
        if (primary.Text == value && secondary.Text == description) return;
        primary.Text = value;
        secondary.Text = description;
        tip.Content = $"{Kind.Name} · {value} · {description}";
        AutomationProperties.SetName(button, $"{Kind.Name}, {value}, {description}");
    }

    private void TogglePanel()
    {
        if (panel is not null) { panel.Close(); return; }
        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
        body.Children.Add(Text(Kind.Name, 16, Brushes.White, true));
        var content = CreatePanel();
        content.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(content);
        body.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != System.Windows.Input.Key.Escape) return;
            args.Handled = true;
            panel?.Close();
        };
        panel = new WidgetPanel(button, body, 310);
        panel.Closed += () => { panel = null; PanelClosed(); PopupChanged?.Invoke(false); };
        PopupChanged?.Invoke(true);
        panel.Open();
    }

    protected static TextBlock Text(string value, double size, Brush color, bool bold = false) => new()
    {
        Text = value, FontSize = size, Foreground = color, FontFamily = Theme.UiFont, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    protected static Button Control(object content, string name, Action action)
    {
        var control = Theme.Button(content, name, ButtonLook.Pill);
        control.Focusable = true;
        control.Height = 31;
        control.Background = Theme.Brush("#22FFFFFF");
        control.ToolTip = name;
        control.Click += (_, _) => action();
        return control;
    }
}

internal sealed class CalendarWidget : UtilityWidget
{
    private readonly DockDateFace face = new();
    private DateTime today, month;
    private StackPanel? calendar;
    private TextBlock? heading;
    private WidgetOptions options = WidgetOptions.Default;

    internal CalendarWidget() : base(WidgetCatalog.Calendar, 123)
    {
        SetFace(face);
        Update(DateTime.Now);
    }

    public override void Configure(WidgetOptions value)
    {
        if (options == value) return;
        options = value;
        face.Classic = value.Alternate;
        DrawMonth();
    }

    public override void Update(DateTime now)
    {
        if (today == now.Date) return;
        bool followToday = month.Year == today.Year && month.Month == today.Month;
        today = now.Date;
        face.Update(today);
        string weekday = today.ToString("dddd");
        Show(char.ToUpper(weekday[0], CultureInfo.CurrentCulture) + weekday[1..], today.ToString("MMM yyyy"));
        if (followToday) month = FirstOfMonth(today);
        DrawMonth();
    }

    protected override StackPanel CreatePanel()
    {
        month = FirstOfMonth(today);
        var content = new StackPanel();
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal };
        navigation.Children.Add(Control(Theme.Symbol("\uE76B", 11, Brushes.White), "Previous month", () => MoveMonth(-1)));
        navigation.Children.Add(Control(Theme.Symbol("\uE76C", 11, Brushes.White), "Next month", () => MoveMonth(1)));
        DockPanel.SetDock(navigation, System.Windows.Controls.Dock.Right);
        row.Children.Add(navigation);
        heading = Text("", 17, Accent, true);
        row.Children.Add(heading);
        content.Children.Add(row);
        calendar = new StackPanel();
        content.Children.Add(new Border { Child = calendar, Padding = new Thickness(6), CornerRadius = new CornerRadius(13), Background = Theme.Brush("#1BFFFFFF"), BorderBrush = Theme.Brush("#20FFFFFF"), BorderThickness = new Thickness(1) });
        var todayButton = Control(Text("Today", 12, Brushes.White, true), "Go to today", () => { month = FirstOfMonth(today); DrawMonth(); });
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
        heading.Text = month.ToString("Y", format);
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
            var label = Text(value, weekday ? 11 : 12, active ? Theme.Brush("#301417") : weekday ? Theme.Brush("#B9FFFFFF") : Brushes.White, active);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            grid.Children.Add(new Border { Height = 29, CornerRadius = new CornerRadius(8), Background = active ? Accent : null, Margin = new Thickness(2, 1, 2, 1), Child = label });
        }
    }
}

internal sealed class FocusWidget : UtilityWidget
{
    private WidgetMeter? panelGauge;
    private TextBlock? clock, toggleText;
    private Button[] presetButtons = [];
    private static readonly int[] Presets = [5, 15, 25, 50];
    private int minutes = 25, shownSeconds = -1;
    private TimeSpan remaining = TimeSpan.FromMinutes(25);
    private readonly Stopwatch elapsed = new();
    private bool finished;
    private WidgetOptions options = WidgetOptions.Default;
    private int? pendingDuration;

    internal FocusWidget() : base(WidgetCatalog.Focus, 118, centered: true)
    {
        Redraw();
    }

    public override void Configure(WidgetOptions value)
    {
        if (options == value) return;
        bool durationChanged = options.FocusMinutes != value.FocusMinutes;
        options = value;
        SetTimerRing(value.Alternate);
        if (panelGauge is not null) panelGauge.Circular = value.Alternate;
        if (clock is not null) clock.FontSize = value.Alternate ? 27 : 43;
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
        SetProgress(portion);
        Show(value, finished ? "Time’s up" : elapsed.IsRunning ? "Focusing" : elapsed.Elapsed > TimeSpan.Zero ? "Paused" : "Ready");
        if (clock is not null) clock.Text = value;
        if (panelGauge is not null) panelGauge.Fraction = portion;
        if (toggleText is not null)
        {
            toggleText.Text = elapsed.IsRunning ? "Pause" : elapsed.Elapsed > TimeSpan.Zero ? "Resume" : "Start";
            if (toggleText.Parent is Button toggle)
            {
                string name = toggleText.Text + " focus timer";
                AutomationProperties.SetName(toggle, name);
                toggle.ToolTip = name;
            }
        }
        for (int i = 0; i < presetButtons.Length; i++) presetButtons[i].Background = Presets[i] == minutes ? Theme.Brush("#4DFFB465") : Theme.Brush("#22FFFFFF");
    }

    protected override StackPanel CreatePanel()
    {
        var body = new StackPanel();
        clock = Text("", options.Alternate ? 27 : 43, Theme.Brush("#FFF0D6"), true);
        clock.HorizontalAlignment = HorizontalAlignment.Center;
        panelGauge = new WidgetMeter(Theme.Brush("#80523A"), Accent, perimeter: true) { Radius = 15, Circular = options.Alternate };
        var dial = new Grid { Height = 86 };
        dial.Children.Add(panelGauge);
        dial.Children.Add(clock);
        body.Children.Add(new Border { CornerRadius = new CornerRadius(15), Background = Theme.Brush("#382119"),
            Child = dial, Margin = new Thickness(0, 0, 0, 12) });
        var presets = new System.Windows.Controls.Primitives.UniformGrid { Columns = Presets.Length };
        presetButtons = Array.ConvertAll(Presets, preset => Control(Text($"{preset} min", 11.5, Brushes.White), $"{preset} minute timer", () =>
        {
            if (minutes == preset && pendingDuration is null) return;
            pendingDuration = null;
            minutes = preset;
            Reset();
        }));
        foreach (var button in presetButtons) presets.Children.Add(button);
        body.Children.Add(presets);
        var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 7, 0, 0) };
        toggleText = Text("Start", 12, Brushes.White, true);
        var toggle = Control(toggleText, "Start focus timer", Toggle);
        toggle.Background = Theme.Brush("#53FFB465");
        actions.Children.Add(toggle);
        actions.Children.Add(Control(Text("Reset", 12, Brushes.White, true), "Reset focus timer", Reset));
        body.Children.Add(actions);
        Redraw(true);
        return body;
    }

    protected override void PanelClosed() { clock = null; panelGauge = null; toggleText = null; presetButtons = []; }

}
