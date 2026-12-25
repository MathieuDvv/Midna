using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Midna;

/// <summary>The calendar and, below it, the notifications Windows keeps, grouped by app.</summary>
internal sealed class NotificationsPanel : BarPanel
{
    private const double PanelWidth = 372;
    private const int ShownPerApp = 3;
    private readonly NotificationFeed? feed;
    private readonly StackPanel groups = new();
    private readonly HashSet<string> expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal };
    private Button? clear;

    internal NotificationsPanel(NotificationFeed? feed) : base("Midna notifications", PanelWidth)
    {
        this.feed = feed;
        if (feed is not null) feed.Changed += Draw;
        Closed += (_, _) => { if (feed is not null) feed.Changed -= Draw; };
    }

    protected override void Build()
    {
        var month = new MonthView();
        Card(month, new Thickness(14, 12, 14, 10));

        var header = new DockPanel { Margin = new Thickness(4, 0, 0, 6), MinHeight = 28 };
        clear = TextButton("Clear all", () => { if (feed is not null) _ = feed.Remove(feed.Items.Select(item => item.Id).ToArray()); }, "Clear all notifications");
        actions.Children.Add(clear);
        actions.Children.Add(GlyphButton("\uE713", "Notification settings", () => Open("ms-settings:notifications")));
        DockPanel.SetDock(actions, System.Windows.Controls.Dock.Right);
        header.Children.Add(actions);
        header.Children.Add(Theme.Label("Notifications", 14, true));

        var list = new DockPanel();
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
        list.Children.Add(header);
        var scroller = Scroller(groups);
        list.Children.Add(scroller);
        var card = Card(list, new Thickness(12, 9, 8, 10));
        month.SizeChanged += (_, _) => card.MaxHeight = Math.Max(160, Room - month.ActualHeight - 34);
        card.MaxHeight = Math.Max(160, Room - 330);
        Draw();
        if (feed is not null) _ = feed.Refresh();
    }

    protected override void Leaving() => feed?.MarkSeen();

    private void Open(string target)
    {
        Dismiss();
        DesktopApps.Launch(target);
    }

    private void Draw()
    {
        if (clear is null) return;
        groups.Children.Clear();
        clear.Visibility = feed is { Items.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (feed is null || !feed.Allowed)
        {
            var line = Theme.StatusLine(StatusKind.Unavailable, "Windows isn’t sharing notifications with Midna", 12);
            line.Margin = new Thickness(0, 14, 0, 6);
            groups.Children.Add(line);
            if (feed is null) return;
            var allow = TextButton("Allow access", async () => { Dismiss(); await NotificationFeed.RequestAccess(); });
            allow.HorizontalAlignment = HorizontalAlignment.Center;
            allow.Margin = new Thickness(0, 0, 0, 10);
            groups.Children.Add(allow);
            return;
        }
        if (feed.Items.Count == 0)
        {
            var none = Theme.Label("No notifications", 12.5);
            none.Foreground = Theme.Muted;
            none.HorizontalAlignment = HorizontalAlignment.Center;
            none.Margin = new Thickness(0, 14, 0, 18);
            groups.Children.Add(none);
            return;
        }
        foreach (var group in feed.Items.GroupBy(item => item.AppId.Length > 0 ? item.AppId : item.App)) groups.Children.Add(Group(group.Key, [.. group]));
    }

    private FrameworkElement Group(string key, DesktopNotification[] items)
    {
        var (name, icon) = feed!.App(items[0]);
        var stack = new StackPanel { Margin = new Thickness(0, 4, 4, 6) };
        var heading = new DockPanel { Margin = new Thickness(4, 0, 0, 3) };
        var dismiss = GlyphButton("\uE711", $"Clear notifications from {name}", () => _ = feed.Remove(items.Select(item => item.Id).ToArray()));
        DockPanel.SetDock(dismiss, System.Windows.Controls.Dock.Right);
        heading.Children.Add(dismiss);
        FrameworkElement picture = icon is null ? Theme.Symbol("\uEA8F", 13, Theme.Muted) : new Image { Source = icon, Height = 16 };
        picture.Width = 16;
        picture.VerticalAlignment = VerticalAlignment.Center;
        picture.Margin = new Thickness(0, 0, 7, 0);
        heading.Children.Add(picture);
        var label = Theme.Label(name, 12, true);
        label.Foreground = Theme.Muted;
        heading.Children.Add(label);
        stack.Children.Add(heading);
        bool all = expanded.Contains(key);
        foreach (var item in all ? items : items.Take(ShownPerApp)) stack.Children.Add(Row(item));
        if (items.Length > ShownPerApp)
        {
            var more = TextButton(all ? "Show less" : $"Show {items.Length - ShownPerApp} more", () =>
            {
                if (!expanded.Remove(key)) expanded.Add(key);
                Draw();
            });
            more.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(more);
        }
        return stack;
    }

    private Grid Row(DesktopNotification item)
    {
        var words = new StackPanel { Margin = new Thickness(11, 8, 11, 9) };
        var top = new DockPanel();
        var time = Theme.Label(Ago(item.Time, DateTimeOffset.Now), 11);
        time.Foreground = Theme.Muted;
        time.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(time, System.Windows.Controls.Dock.Right);
        top.Children.Add(time);
        top.Children.Add(Theme.Label(item.Title, 12.5, true));
        words.Children.Add(top);
        if (item.Body.Length > 0)
        {
            var body = Theme.Label(item.Body, 12);
            body.TextWrapping = TextWrapping.Wrap;
            body.MaxHeight = 50;
            body.Foreground = Theme.Muted;
            body.Margin = new Thickness(0, 2, 0, 0);
            words.Children.Add(body);
        }
        // Windows does not pass on what a notification links to, so a click can only open its app.
        var button = Surface(words, item.Body.Length > 0 ? $"{item.Title}, {item.Body}" : item.Title, () =>
        {
            if (item.AppId.Length > 0) Open("shell:AppsFolder\\" + item.AppId);
            _ = feed!.Remove([item.Id]);
        }, 12, Theme.PopupItem);
        button.Margin = new Thickness(0, 0, 0, 5);
        var row = new Grid();
        row.Children.Add(button);
        var close = GlyphButton("\uE711", $"Clear {item.Title}", () => _ = feed!.Remove([item.Id]));
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, 3, 4, 0);
        close.Opacity = 0;
        row.Children.Add(close);
        row.MouseEnter += (_, _) => Reveal(true);
        row.MouseLeave += (_, _) => Reveal(close.IsKeyboardFocused);
        close.GotKeyboardFocus += (_, _) => Reveal(true);
        close.LostKeyboardFocus += (_, _) => Reveal(row.IsMouseOver);
        return row;

        void Reveal(bool shown) => (close.Opacity, time.Opacity) = shown ? (1, 0) : (0, 1);
    }

    internal static string Ago(DateTimeOffset time, DateTimeOffset now)
    {
        var passed = now - time;
        if (passed.TotalMinutes < 1) return "now";
        if (passed.TotalHours < 1) return $"{(int)passed.TotalMinutes} min";
        var local = time.ToLocalTime();
        return local.Date == now.ToLocalTime().Date ? local.ToString("t", CultureInfo.CurrentCulture)
            : passed.TotalDays < 6 ? local.ToString("ddd", CultureInfo.CurrentCulture) : local.ToString("d MMM", CultureInfo.CurrentCulture);
    }
}

/// <summary>A month at a time. The date heading returns to today.</summary>
internal sealed class MonthView : StackPanel
{
    private readonly TextBlock heading = Theme.Label("", 14, true);
    private readonly UniformGrid grid = new() { Columns = 7 };
    private readonly DateTime today = DateTime.Today;
    private DateTime month;

    internal MonthView()
    {
        var weekday = today.ToString("dddd", CultureInfo.CurrentCulture);
        var day = Theme.Label(char.ToUpper(weekday[0], CultureInfo.CurrentCulture) + weekday[1..] + " " + today.ToString("m", CultureInfo.CurrentCulture), 19, true);
        day.Margin = new Thickness(5, 0, 0, 8);
        Children.Add(day);
        var row = new DockPanel { Margin = new Thickness(5, 0, 0, 4) };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal };
        navigation.Children.Add(Step("\uE76B", "Previous month", -1));
        navigation.Children.Add(Step("\uE76C", "Next month", 1));
        DockPanel.SetDock(navigation, System.Windows.Controls.Dock.Right);
        row.Children.Add(navigation);
        heading.Foreground = Theme.Muted;
        heading.FontSize = 12.5;
        row.Children.Add(heading);
        Children.Add(row);
        Children.Add(grid);
        month = new DateTime(today.Year, today.Month, 1);
        Draw();
    }

    private Button Step(string glyph, string name, int offset)
    {
        var button = Theme.Button(Theme.Symbol(glyph, 11, Theme.Text), name);
        button.Width = button.Height = 28;
        button.Padding = new Thickness(0);
        button.Click += (_, _) => { month = month.AddMonths(offset); Draw(); };
        return button;
    }

    private void Draw()
    {
        // The grid is Gregorian, with localized names and first day of the week.
        var format = CultureInfo.CurrentCulture.DateTimeFormat.Calendar is GregorianCalendar
            ? CultureInfo.CurrentCulture.DateTimeFormat : CultureInfo.InvariantCulture.DateTimeFormat;
        string name = month.ToString("Y", format);
        heading.Text = char.ToUpper(name[0], CultureInfo.CurrentCulture) + name[1..];
        grid.Children.Clear();
        int first = (int)format.FirstDayOfWeek, indent = ((int)month.DayOfWeek - first + 7) % 7;
        for (int index = 0; index < 7; index++) Cell(format.GetShortestDayName((DayOfWeek)((first + index) % 7)), Theme.Muted, 11, null);
        // Six weeks every time, so the notifications below stay where they are.
        for (int index = 0; index < 42; index++)
        {
            var date = month.AddDays(index - indent);
            bool current = date == today;
            Cell(date.Day.ToString(CultureInfo.CurrentCulture), current ? Theme.PopupSurface : date.Month == month.Month ? Theme.Text : Theme.PopupStroke,
                12.5, current ? Theme.PopupFocus : null);
        }

        void Cell(string text, Brush ink, double size, Brush? fill)
        {
            var label = Theme.Label(text, size, fill is not null);
            label.Foreground = ink;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            grid.Children.Add(new Border
            {
                Width = 28, Height = 28, Margin = new Thickness(0, 1, 0, 1), CornerRadius = new CornerRadius(14), Background = fill, Child = label
            });
        }
    }
}
