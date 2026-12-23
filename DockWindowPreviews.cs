using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Midna;

internal sealed class DockWindowPreviews : Overlay
{
    private const double TravelMilliseconds = 170;
    private readonly DesktopApps apps;
    private readonly Border frame;
    private readonly StackPanel layout = new();
    private readonly List<(Button Button, Grid Preview, TextBlock Caption, nint Handle, TextBlock Status, Button Close)> cards = [];
    private readonly Dictionary<nint, WindowThumbnail> thumbnails = [];
    private readonly DispatcherTimer thumbnailRetry = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(90) };
    private CancellationTokenSource? thumbnailPage;
    private int thumbnailAttempts;
    private (DesktopWindow Window, bool Minimized)[] windows = [];
    private FrameworkElement? anchor;
    private string appName = "";
    private int pageSize;
    private int selection;
    private bool keyboard;
    private long leftAt;
    private int activation;
    private bool choosing;
    private Native.Rect hitArea;
    private readonly FrameMotion travel = new();

    internal DockWindowPreviews(DesktopApps apps) : base("Midna window previews", false)
    {
        this.apps = apps;
        frame = new Border { BorderBrush = Theme.PopupStroke, BorderThickness = new Thickness(1), Padding = new Thickness(9),
            CornerRadius = new CornerRadius(16), Child = layout };
        Content = frame;
        thumbnailRetry.Tick += (_, _) => RegisterThumbnails();
        Deactivated += (_, _) => { if (keyboard && !choosing) Dismiss(); };
        SourceInitialized += (_, _) => HwndSource.FromHwnd(Native.Handle(this))?.AddHook(ActivateOnClick);
        PreviewKeyDown += HandleKey;
        Closing += (_, args) =>
        {
            if (!IsVisible) return;
            args.Cancel = true;
            Dispatcher.BeginInvoke(Dismiss);
        };
        Closed += (_, _) => ClearThumbnails();
    }

    internal void Present(FrameworkElement target, string name, DesktopWindow[] members, bool takeFocus)
    {
        if (members.Length == 0 || PopupDismissal.ElementBounds(target) is not { } bounds) return;
        bool same = ReferenceEquals(target, anchor) && IsVisible;
        anchor = target;
        appName = name;
        leftAt = 0;
        if (!same) selection = 0;
        bool render = !same;
        var snapshot = Snapshot(members);
        if (same && !SameCards(windows, snapshot)) render = true;
        windows = snapshot;
        selection = Math.Min(selection, windows.Length - 1);
        keyboard = takeFocus;
        if (render) RenderPage(bounds);
        if (takeFocus)
        {
            Native.AllowActivation(Native.Handle(this), true);
            Activate();
            FocusSelection();
        }
    }

    internal void UpdateWindows(DesktopWindow[] members)
    {
        if (!IsVisible || choosing || Mouse.LeftButton == MouseButtonState.Pressed && IsMouseOver) return;
        if (members.Length == 0 || PopupDismissal.ElementBounds(anchor!) is null) { Dismiss(); return; }
        var next = Snapshot(members);
        if (SameCards(windows, next))
        {
            for (int i = 0; i < cards.Count; i++)
            {
                int indexOnPage = selection / pageSize * pageSize + i;
                string title = next[indexOnPage].Window.Title;
                var card = cards[i];
                if (card.Caption.Text == title) continue;
                card.Caption.Text = title;
                AutomationProperties.SetName(card.Button, title);
                AutomationProperties.SetName(card.Close, $"Close {title}");
                card.Button.ToolTip = title;
            }
            windows = next;
            return;
        }
        var chosen = windows[Math.Min(selection, windows.Length - 1)].Window.Handle;
        windows = next;
        int index = Array.FindIndex(windows, entry => entry.Window.Handle == chosen);
        selection = index >= 0 ? index : Math.Min(selection, windows.Length - 1);
        RenderPage();
        if (keyboard) FocusSelection();
    }

    private static (DesktopWindow Window, bool Minimized)[] Snapshot(IEnumerable<DesktopWindow> members) =>
        members.Select(window => (window, Native.IsIconic(window.Handle))).OrderBy(entry => entry.window.Handle).ToArray();

    private static bool SameCards((DesktopWindow Window, bool Minimized)[] left, (DesktopWindow Window, bool Minimized)[] right) =>
        left.Length == right.Length && left.Zip(right).All(pair =>
            pair.First.Window.Handle == pair.Second.Window.Handle && pair.First.Minimized == pair.Second.Minimized);

    private void RenderPage(Native.Rect? position = null)
    {
        if (anchor is null || (position ?? PopupDismissal.ElementBounds(anchor)) is not { } bounds) return;
        var monitor = Native.MonitorFromPoint(new Native.Point((bounds.Left + bounds.Right) / 2, bounds.Top), 2);
        var display = Native.Displays().FirstOrDefault(value => value.Handle == monitor);
        if (display is null) return;
        ClearThumbnails();
        cards.Clear();
        layout.Children.Clear();
        frame.BorderBrush = Theme.PopupStroke;
        Background = Theme.PopupSurface;
        double available = display.Dips(display.Bounds.Width) - 36;
        pageSize = Math.Clamp((int)((available - 20) / 172), 1, 3);
        int columns = Math.Min(windows.Length, pageSize);
        double cardWidth = Math.Min(columns == 1 ? 308 : 231, (available - 20) / columns);
        frame.Width = cardWidth * columns + 20;
        int start = selection / pageSize * pageSize;
        var header = new DockPanel { Margin = new Thickness(4, 0, 4, 7) };
        if (windows.Length > pageSize)
        {
            var next = PageButton("\uE76C", "Next windows", start + pageSize < windows.Length, 1);
            var previous = PageButton("\uE76B", "Previous windows", start > 0, -1);
            DockPanel.SetDock(next, System.Windows.Controls.Dock.Right);
            DockPanel.SetDock(previous, System.Windows.Controls.Dock.Right);
            header.Children.Add(next);
            header.Children.Add(previous);
        }
        var title = Theme.Label(windows.Length == 1 ? appName : $"{appName} · {windows.Length} windows", 14, true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        layout.Children.Add(header);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        layout.Children.Add(row);
        foreach (var (window, minimized) in windows.Skip(start).Take(pageSize))
        {
            var preview = new Grid { Height = columns == 1 ? 162 : 131, ClipToBounds = true };
            var placeholder = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var icon = apps.Icon(window.ShellLink) ?? apps.Icon(window.Executable);
            placeholder.Children.Add(icon is not null
                ? new Image { Source = icon, Width = 28, Height = 28 }
                : Theme.Symbol("\uE78B", 20, Theme.Muted));
            var statusLine = Theme.StatusLine(StatusKind.Info, minimized ? "Minimized" : "");
            statusLine.Margin = new Thickness(0, 6, 0, 0);
            var statusGlyph = (TextBlock)statusLine.Children[0];
            statusGlyph.Text = ""; // Minimize
            statusGlyph.Visibility = minimized ? Visibility.Visible : Visibility.Collapsed;
            var status = (TextBlock)statusLine.Children[1];
            placeholder.Children.Add(statusLine);
            preview.Children.Add(placeholder);
            var caption = Theme.Label(window.Title, 13, true);
            caption.Margin = new Thickness(2, 0, 29, 0);
            caption.Height = 30;
            caption.Padding = new Thickness(0, 6, 0, 0);
            var card = new StackPanel();
            card.Children.Add(caption);
            var well = new Border { Child = preview, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                Background = Theme.PopupItem, BorderBrush = Theme.PopupStroke };
            card.Children.Add(well);
            var button = Theme.Button(card, window.Title, ButtonLook.Rounded);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Background = Brushes.Transparent;
            button.Padding = new Thickness(6, 3, 6, 6);
            button.ToolTip = window.Title;
            button.Click += (_, _) => Choose(window);
            var close = Theme.Button(Theme.Symbol("\uE711", 10, Theme.Muted), $"Close {window.Title}", ButtonLook.Rounded);
            close.Width = close.Height = 25;
            close.Padding = new Thickness(0);
            close.Margin = new Thickness(0, 5, 6, 0);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.VerticalAlignment = VerticalAlignment.Top;
            close.ToolTip = "Close window";
            close.Click += (_, _) => Native.PostMessage(window.Handle, Native.WmClose, 0, 0);
            var tile = new Grid { Width = cardWidth, Background = Brushes.Transparent };
            tile.Children.Add(button);
            tile.Children.Add(close);
            void RefreshHighlight() => well.BorderBrush = tile.IsMouseOver || tile.IsKeyboardFocusWithin ? Theme.PopupFocus : Theme.PopupStroke;
            tile.MouseEnter += (_, _) => RefreshHighlight();
            tile.MouseLeave += (_, _) => RefreshHighlight();
            tile.IsKeyboardFocusWithinChanged += (_, _) => RefreshHighlight();
            row.Children.Add(tile);
            cards.Add((button, preview, caption, window.Handle, status, close));
        }
        frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        int width = display.Pixels(Math.Ceiling(frame.DesiredSize.Width));
        int height = display.Pixels(Math.Ceiling(frame.DesiredSize.Height));
        int left = Math.Clamp((bounds.Left + bounds.Right - width) / 2, display.Bounds.Left, Math.Max(display.Bounds.Left, display.Bounds.Right - width));
        int top = Math.Max(display.Bounds.Top, bounds.Top - height - display.Pixels(7));
        var area = new Native.Rect(left, top, left + width, top + height);
        hitArea = area;
        travel.Stop();
        // Travel from the previous app's icon. Hover tracking already uses the final position.
        int distance = position is not null && IsVisible && Motion.Enabled && Native.GetWindowRect(Native.Handle(this), out var before)
            ? (before.Left + before.Right - area.Left - area.Right) / 2 : 0;
        var origin = area.Offset(distance, 0);
        // Keep the host opaque. The DWM thumbnail is composed over this window.
        Place(origin);
        if (!IsVisible)
        {
            Show();
            Theme.Reveal(frame);
        }
        Place(origin);
        Native.RoundRegion(Native.Handle(this), width, height, display.Pixels(16));
        UpdateLayout();
        if (distance != 0)
        {
            nint handle = Native.Handle(this);
            travel.Start(TravelMilliseconds, elapsed => Native.MoveWithoutRestacking(handle,
                area.Offset((int)Math.Round(distance * Math.Pow(1 - elapsed / TravelMilliseconds, 3)), 0)));
        }
        thumbnailPage = new CancellationTokenSource();
        thumbnailRetry.Start();
    }

    private async void RegisterThumbnails()
    {
        thumbnailRetry.Stop();
        if (!IsVisible || thumbnailPage is not { } page) return;
        var cancellation = page.Token;
        nint destination = Native.Handle(this);
        thumbnailAttempts++;
        var pending = cards.Where(card => !thumbnails.ContainsKey(card.Handle) && !Native.IsIconic(card.Handle)).ToArray();
        bool fade = Motion.Enabled;
        var positions = pending.Select(card => (card.Handle, Area: WindowThumbnail.Bounds(card.Preview)))
            .Where(card => card.Area.HasValue).ToArray();
        var registered = await Task.Run(() =>
        {
            var live = new Dictionary<nint, WindowThumbnail>();
            foreach (var (handle, area) in positions)
            {
                if (cancellation.IsCancellationRequested) break;
                var thumbnail = new WindowThumbnail();
                if (thumbnail.Attach(destination, handle) && thumbnail.Fit(area!.Value, fade ? (byte)0 : (byte)255)) live.Add(handle, thumbnail);
                else thumbnail.Dispose();
            }
            return live;
        });
        if (cancellation.IsCancellationRequested)
        {
            Release(registered.Values);
            return;
        }
        bool retry = false;
        var arrived = new List<(WindowThumbnail Thumbnail, UIElement Placeholder)>();
        foreach (var card in pending)
        {
            if (registered.TryGetValue(card.Handle, out var thumbnail))
            {
                thumbnails.Add(card.Handle, thumbnail);
                if (fade) arrived.Add((thumbnail, card.Preview.Children[0]));
                else card.Preview.Children[0].Visibility = Visibility.Hidden;
            }
            else if (thumbnailAttempts < 5) retry = true;
            else
            {
                card.Status.Text = "Preview unavailable";
                if (card.Status.Parent is StackPanel { Children: [TextBlock glyph, ..] } line)
                {
                    glyph.Text = Theme.StatusGlyph(StatusKind.Unavailable);
                    glyph.Visibility = Visibility.Visible;
                    AutomationProperties.SetName(line, card.Status.Text);
                }
            }
        }
        if (retry) thumbnailRetry.Start();
        if (arrived.Count > 0) FadeIn(arrived, cancellation);
    }

    /// <summary>Fades live thumbnails over their placeholders; the cards themselves never move.</summary>
    private void FadeIn(List<(WindowThumbnail Thumbnail, UIElement Placeholder)> arrived, CancellationToken cancellation)
    {
        var fade = new FrameMotion();
        fade.Start(Motion.SurfaceMilliseconds, elapsed =>
        {
            if (cancellation.IsCancellationRequested) { fade.Stop(); return; }
            double eased = 1 - Math.Pow(1 - elapsed / Motion.SurfaceMilliseconds, 3);
            foreach (var (thumbnail, _) in arrived) thumbnail.SetOpacity((byte)Math.Round(255 * eased));
        }, () =>
        {
            if (cancellation.IsCancellationRequested) return;
            foreach (var (_, placeholder) in arrived) placeholder.Visibility = Visibility.Hidden;
        });
    }

    private Button PageButton(string glyph, string name, bool enabled, int direction)
    {
        var button = Theme.Button(Theme.Symbol(glyph, 12, Theme.Text), name, ButtonLook.Rounded);
        button.IsEnabled = enabled;
        button.Padding = new Thickness(6, 3, 6, 3);
        button.Click += (_, _) => Select(selection / pageSize * pageSize + direction * pageSize);
        return button;
    }

    private void HandleKey(object sender, KeyEventArgs args)
    {
        int focused = cards.FindIndex(card => card.Button.IsKeyboardFocusWithin);
        if (focused >= 0) selection = selection / pageSize * pageSize + focused;
        switch (args.Key)
        {
            case Key.Escape: Dismiss(); break;
            case Key.Left:
            case Key.Up: Select(selection - 1); break;
            case Key.Right:
            case Key.Down: Select(selection + 1); break;
            case Key.Home: Select(0); break;
            case Key.End: Select(windows.Length - 1); break;
            case Key.Enter when focused >= 0: Choose(windows[selection].Window); break;
            default: return;
        }
        args.Handled = true;
    }

    private void Select(int index)
    {
        int previousPage = selection / pageSize;
        selection = Math.Clamp(index, 0, windows.Length - 1);
        if (selection / pageSize != previousPage) RenderPage();
        if (keyboard) FocusSelection();
    }

    private void FocusSelection()
    {
        int index = selection % pageSize;
        if (index < cards.Count) cards[index].Button.Focus();
    }

    private nint ActivateOnClick(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021) return 0; // WM_MOUSEACTIVATE
        Native.AllowActivation(hwnd, true);
        handled = true;
        return 1; // MA_ACTIVATE, and keep the click that caused activation.
    }

    private async void Choose(DesktopWindow window)
    {
        if (!Native.IsWindow(window.Handle) || choosing) return;
        int attempt = ++activation;
        choosing = true;
        if (Native.IsIconic(window.Handle))
            Native.ShowWindowAsync(window.Handle, 9);
        for (int retry = 0; retry < 9 && attempt == activation && Native.IsWindow(window.Handle); retry++)
        {
            if (!Native.IsIconic(window.Handle))
            {
                if (Native.GetForegroundWindow() != window.Handle) Native.SetForegroundWindow(window.Handle);
                if (Native.GetForegroundWindow() == window.Handle)
                {
                    Dismiss();
                    return;
                }
            }
            await Task.Delay(40);
        }
        if (attempt == activation) choosing = false;
    }

    internal bool HitPanel(Native.Point cursor) => IsVisible && Contains(hitArea, cursor);

    internal void FollowPointer(Native.Point cursor, long now)
    {
        if (!IsVisible || keyboard || choosing) return;
        bool overPanel = HitPanel(cursor);
        bool overAnchor = anchor is { } element && PopupDismissal.ElementBounds(element) is { } bounds &&
            (Contains(bounds, cursor) || cursor.Y >= hitArea.Bottom && cursor.Y < bounds.Top &&
                cursor.X >= Math.Min(bounds.Left, hitArea.Left) && cursor.X < Math.Max(bounds.Right, hitArea.Right));
        bool inside = overPanel || overAnchor;
        if (inside) leftAt = 0;
        else if (leftAt == 0) leftAt = now;
        else if (now - leftAt >= 440) Dismiss();
    }

    internal static bool Contains(Native.Rect bounds, Native.Point cursor) =>
        cursor.X >= bounds.Left && cursor.X < bounds.Right && cursor.Y >= bounds.Top && cursor.Y < bounds.Bottom;

    private void ClearThumbnails()
    {
        thumbnailRetry.Stop();
        thumbnailAttempts = 0;
        thumbnailPage?.Cancel();
        thumbnailPage?.Dispose();
        thumbnailPage = null;
        if (thumbnails.Count > 0) Release(thumbnails.Values.ToArray());
        thumbnails.Clear();
    }

    private static void Release(IEnumerable<WindowThumbnail> items) => _ = Task.Run(() =>
    {
        foreach (var thumbnail in items) thumbnail.Dispose();
    });

    internal void Dismiss()
    {
        anchor = null;
        keyboard = false;
        choosing = false;
        activation++;
        travel.Stop();
        ClearThumbnails();
        if (IsVisible)
        {
            Hide();
            Native.AllowActivation(Native.Handle(this), false);
        }
    }
}
