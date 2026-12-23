using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Midna;

/// <summary>
/// The Onbun island as a dock widget. It reads the same island state the floating island draws (from Onbun's local
/// server, with this PC's own Onbun key) and sends the same commands, so Onbun apps work unchanged.
/// </summary>
internal sealed class OnbunWidget : IDockWidget
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(1500);
    private static readonly OrCondition SettingsCategory = new(
        new PropertyCondition(AutomationElement.AutomationIdProperty, "settings-nav"),
        new PropertyCondition(AutomationElement.NameProperty, "Settings categories"));
    private static readonly Lazy<ImageBrush> AppIcon = new(() =>
    {
        var icon = new ImageBrush(new BitmapImage(new Uri("pack://application:,,,/Midna;component/Onbun.png"))) { Stretch = Stretch.UniformToFill };
        icon.Freeze();
        return icon;
    });
    private readonly Dispatcher dispatcher;
    private readonly OnbunClient client = new();
    private readonly DispatcherTimer poll;
    private readonly Grid root = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
    private readonly Border card, tile, cardCover, tileCover;
    private readonly ToolTip cardTip, tileTip;
    private readonly TextBlock title = Theme.Label("", 14, true);
    private readonly TextBlock subtitle = Theme.Label("", 11);
    private readonly Wave wave = new();
    private readonly Equalizer badge = new();
    private readonly Border cardNotice = NoticeDot(), tileNotice = NoticeDot();
    private IslandState state = IslandState.Empty;
    private bool available, compact, placed, polling;
    private WidgetPanel? panel;
    private StackPanel? panelBody;
    private ScrollViewer? panelScroll;
    private TextBlock? panelStatus;
    private string panelKey = "";
    private long panelClosedAt;
    private bool sliding;
    private nint hiddenIsland;
    private nint settingsIsland;
    private int settingsMisses;
    private bool openingSettings;
    private bool waitingForManualSettings;
    private string? settingsError;

    internal OnbunWidget(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        WidgetChrome.BindInk(title, Brushes.White);
        WidgetChrome.BindInk(subtitle, Theme.Brush("#B3FFFFFF"));
        subtitle.Margin = new Thickness(0, 1, 0, 0);

        // Card: the island's resting pill in the dock's widget style.
        cardCover = Cover(42, 10);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) };
        words.Children.Add(title);
        words.Children.Add(subtitle);
        wave.Margin = new Thickness(2, 0, 4, 0);
        DockPanel.SetDock(wave, System.Windows.Controls.Dock.Right);
        var layout = new DockPanel { LastChildFill = true };
        layout.Children.Add(CoverShadow(cardCover));
        var gear = SettingsButton(27);
        DockPanel.SetDock(gear, System.Windows.Controls.Dock.Right);
        layout.Children.Add(gear);
        layout.Children.Add(wave);
        layout.Children.Add(words);
        var layers = new Grid();
        layers.Children.Add(new Border { Padding = new Thickness(6, 6, 8, 6), Child = layout });
        cardNotice.HorizontalAlignment = HorizontalAlignment.Right;
        cardNotice.VerticalAlignment = VerticalAlignment.Top;
        cardNotice.Margin = new Thickness(0, 5, 6, 0);
        layers.Children.Add(cardNotice);
        card = new Border
        {
            Width = 232, Height = 54, CornerRadius = new CornerRadius(15), Background = Brushes.Black, Child = layers,
            BorderBrush = Theme.Brush(WidgetCatalog.DockStroke), BorderThickness = new Thickness(.8), Cursor = Cursors.Hand
        };
        WidgetChrome.BindLayer(card, Border.BackgroundProperty, Brushes.Black);
        WidgetChrome.BindLayer(card, Border.BorderBrushProperty, Theme.Brush(WidgetCatalog.DockStroke), outline: true);
        WidgetChrome.BindCorners(card, 15);
        card.MouseLeftButtonUp += (_, args) => { if (!args.Handled) TogglePanel(); };
        cardTip = Theme.Tip(card, "Onbun", PlacementMode.Top, 8);

        // Compact: current artwork with activity and notification badges.
        tileCover = Cover(Icons.DockIconSize, 10);
        var tileGrid = new Grid();
        tileGrid.Children.Add(CoverShadow(tileCover));
        badge.HorizontalAlignment = HorizontalAlignment.Right;
        badge.VerticalAlignment = VerticalAlignment.Bottom;
        badge.Margin = new Thickness(0, 0, -3, -3);
        tileGrid.Children.Add(badge);
        tileNotice.HorizontalAlignment = HorizontalAlignment.Right;
        tileNotice.VerticalAlignment = VerticalAlignment.Top;
        tileNotice.Margin = new Thickness(0, -2, -2, 0);
        tileGrid.Children.Add(tileNotice);
        tile = new Border { Child = tileGrid, Margin = new Thickness(5, 0, 5, 1), Cursor = Cursors.Hand };
        tile.MouseLeftButtonUp += (_, args) => { if (!args.Handled) TogglePanel(); };
        tileTip = Theme.Tip(tile, "Onbun", PlacementMode.Top, 8);

        root.Children.Add(WidgetChrome.Shadowed(card, Brushes.Black,
            new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = .3 }, card: true));
        root.Children.Add(tile);
        View = root;
        poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = Interval };
        poll.Tick += (_, _) => _ = Refresh();
        OnbunImages.Loaded += () => { panelKey = ""; Render(); };
        ApplyMode();
        Render();
    }

    public WidgetKind Kind => WidgetCatalog.Onbun;
    public FrameworkElement View { get; }
    public bool Available => available;
    public event Action? AvailabilityChanged;
    public event Action<bool>? PopupChanged;

    /// <summary>When true, Onbun's own floating island is hidden while the widget is in the dock.</summary>
    internal bool HideIsland { get; set; } = true;

    public bool Compact
    {
        get => compact;
        set { if (compact != value) { compact = value; ApplyMode(); } }
    }

    public bool Placed
    {
        get => placed;
        set
        {
            if (placed == value) return;
            placed = value;
            if (value) { poll.Start(); _ = Refresh(); }
            else
            {
                poll.Stop();
                panel?.Close();
                settingsIsland = 0;
                settingsMisses = 0;
                RestoreIsland();
                SetAvailable(false);
            }
        }
    }

    public void Update(DateTime now) { }

    /// <summary>Shows Onbun's floating island again, for when Midna quits.</summary>
    internal void RestoreIsland()
    {
        if (hiddenIsland != 0 && Native.IsWindow(hiddenIsland)) Native.ShowWindowAsync(hiddenIsland, 8);
        hiddenIsland = 0;
    }

    private void ApplyMode()
    {
        card.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        tile.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
    }

    #region State

    private async Task Refresh()
    {
        if (polling || !placed) return;
        polling = true;
        try
        {
            var next = await Task.Run(client.ReadIsland);
            if (!placed) return;
            if (next is null) { SetAvailable(false); return; }
            state = next;
            SetAvailable(true);
            Render();
            if (settingsIsland != 0)
            {
                nint window = settingsIsland;
                bool visible = Native.IsWindowVisible(window);
                bool open = visible && await Task.Run(() => HasSettings(window));
                if (settingsIsland == window)
                {
                    if (open) waitingForManualSettings = false;
                    settingsMisses = open || (waitingForManualSettings && visible) ? 0 : settingsMisses + 1;
                    if (settingsMisses >= 2) { settingsIsland = 0; waitingForManualSettings = false; }
                }
            }
            KeepIslandHidden();
        }
        finally { polling = false; }
    }

    private void SetAvailable(bool value)
    {
        if (available == value) return;
        available = value;
        if (!value) panel?.Close();
        AvailabilityChanged?.Invoke();
    }

    private void KeepIslandHidden()
    {
        if (!HideIsland) { RestoreIsland(); return; }
        if (!placed || openingSettings || settingsIsland != 0) return;
        var island = FindIsland();
        if (island == 0 || !Native.IsWindowVisible(island)) return;
        Native.ShowWindowAsync(island, 0);
        hiddenIsland = island;
    }

    private static nint FindIsland()
    {
        nint found = 0;
        Native.EnumWindows((window, _) =>
        {
            if (!Native.Class(window).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal)) return true;
            Native.GetWindowThreadProcessId(window, out uint id);
            // Reading a title in this process can block on another Midna thread.
            if (id == 0 || id == Environment.ProcessId || Native.Title(window) is not ("Onbun Island" or "Onbun")) return true;
            try
            {
                using var process = Process.GetProcessById((int)id);
                if (!process.ProcessName.Equals("Onbun", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (ArgumentException) { return true; }
            found = window;
            return false;
        }, 0);
        return found;
    }

    internal async void OpenSettings()
    {
        if (openingSettings) return;
        openingSettings = true;
        settingsMisses = 0;
        waitingForManualSettings = false;
        settingsError = null;

        try
        {
            nint window = FindIsland();
            if (window == 0) settingsError = "Onbun’s floating window is unavailable.";
            else
            {
                if (!Native.IsWindowVisible(window)) await RestoreForSettings(window);
                if (hiddenIsland == window) hiddenIsland = 0;
                Native.Activate(window);
                if (await Task.Run(() => RevealSettings(window)))
                {
                    if (placed) settingsIsland = window;
                    panel?.Close();
                    Native.Activate(window);
                    return;
                }
                if (Native.IsWindowVisible(window))
                {
                    if (placed) settingsIsland = window;
                    waitingForManualSettings = true;
                    settingsError = "Open Settings from Onbun’s floating window.";
                }
                else settingsError = "Couldn’t reopen Onbun’s floating window.";
            }
        }
        finally { openingSettings = false; }

        if (panel is null) TogglePanel();
        else FillPanel(true);
    }

    private static async Task RestoreForSettings(nint window)
    {
        Native.GetWindowThreadProcessId(window, out uint id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            string? executable = process.MainModule?.FileName;
            if (executable is not null)
            {
                // Onbun's second-instance handler restores its region and renderer state along with the HWND.
                using var request = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true });
                for (int i = 0; i < 12 && !Native.IsWindowVisible(window); i++) await Task.Delay(50);
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (!Native.IsWindowVisible(window)) Native.ShowWindowAsync(window, 8);
    }

    // The settings data and controls belong to Onbun's Electron window. Invoke its existing Settings button through UI Automation.
    private static async Task<bool> RevealSettings(nint window)
    {
        var elapsed = Stopwatch.StartNew();
        bool expanded = false, invoked = false, checkedTray = false;
        while (Native.IsWindow(window) && elapsed.ElapsedMilliseconds < 3500)
        {
            try
            {
                if (IsSettingsSurface(window)) return true;
                var view = IslandView(window);
                var root = AutomationElement.FromHandle(view);
                if (SettingsVisible(root)) return true;
                if (!invoked && Native.IsWindowVisible(window))
                {
                    if (Trigger(root, "settings-open", "Settings")) invoked = true;
                    else if (!expanded) expanded = Trigger(root, "rest-open", "Expand Onbun");
                }
                if (!checkedTray && !invoked && elapsed.ElapsedMilliseconds > 600)
                {
                    checkedTray = true;
                    invoked = await Tray.OpenOnbunSettings(window).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException) { }
            await Task.Delay(120);
        }
        return false;

        static bool Trigger(AutomationElement root, string id, string name)
        {
            var control = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, id), new PropertyCondition(AutomationElement.NameProperty, name))));
            if (control is null || !control.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)) return false;
            ((InvokePattern)pattern).Invoke();
            return true;
        }
    }

    private static bool HasSettings(nint window)
    {
        if (IsSettingsSurface(window)) return true;
        try
        {
            var view = IslandView(window);
            return SettingsVisible(AutomationElement.FromHandle(view));
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException) { return false; }
    }

    private static bool IsSettingsSurface(nint window)
    {
        if (!Native.IsWindowVisible(window) || GetWindowRgnBox(window, out var bounds) <= 1) return false;
        uint dpi = GetDpiForWindow(window);
        if (dpi == 0) return false;
        // The app gives each island mode a different hit region. Its Settings surface is 560 × 420 DIPs.
        return Math.Abs(bounds.Width * 96d / dpi - 560) < 4 && Math.Abs(bounds.Height * 96d / dpi - 420) < 4;
    }

    private static bool SettingsVisible(AutomationElement root) => root.FindFirst(TreeScope.Descendants,
        new AndCondition(SettingsCategory, new PropertyCondition(AutomationElement.IsOffscreenProperty, false))) is not null;

    private static nint IslandView(nint window)
    {
        nint view = window;
        Native.EnumChildWindows(window, (child, _) =>
        {
            if (Native.Class(child) != "Chrome_RenderWidgetHostHWND") return true;
            view = child;
            return false;
        }, 0);
        return view;
    }

    [DllImport("user32.dll")] private static extern int GetWindowRgnBox(nint window, out Native.Rect bounds);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);

    private void Send(string module, string action, JsonNode? value)
    {
        _ = Task.Run(async () =>
        {
            await client.Command(module, action, value);
            await dispatcher.InvokeAsync(() => _ = Refresh());
        });
    }

    #endregion

    #region Dock view

    private void Render()
    {
        var compactPart = state.Parts.Select(part => part.Compact).FirstOrDefault(part => part is not null);
        var owner = state.Parts.FirstOrDefault(part => part.Compact is not null);
        string heading = state.Overlay ?? compactPart?.Title ?? "Onbun";
        title.Text = heading;
        subtitle.Text = state.Overlay is not null ? "Clipboard" : owner?.Name ?? (state.Parts.Count == 0 ? "Nothing on the island" : "Island");
        bool active = compactPart?.Activity == true;
        wave.Playing = active;
        wave.Visibility = compactPart is null ? Visibility.Collapsed : Visibility.Visible;
        badge.Playing = active;
        wave.Color = compactPart?.Accent is { } hex ? Icons.Color(hex) : Color.FromRgb(229, 229, 234);
        cardNotice.Visibility = tileNotice.Visibility = state.Notices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowCover(cardCover, compactPart?.Image, null);
        ShowCover(tileCover, compactPart?.Image, null);
        cardTip.Content = tileTip.Content = owner is null ? "Onbun" : $"{heading} · {owner.Name}";
        if (panel is not null) FillPanel(false);
    }

    private static Border Cover(double size, double radius) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(radius), ClipToBounds = true
    };

    private static Grid CoverShadow(Border cover) => WidgetChrome.Shadowed(cover, Brushes.Black,
        new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = .35 });

    private static void ShowCover(Border cover, string? image, string? placeholder)
    {
        if (OnbunImages.Get(image) is { } source)
        {
            if (cover.Background is ImageBrush current && ReferenceEquals(current.ImageSource, source)) return;
            cover.Background = new ImageBrush(source) { Stretch = Stretch.UniformToFill };
            cover.BorderThickness = new Thickness(0);
            cover.Child = null;
            return;
        }
        if (cover.Child is not null && Equals(cover.Tag, placeholder)) return;
        cover.Tag = placeholder;
        cover.Background = placeholder is null ? Brushes.Black : Theme.Brush("#1B1B1B");
        cover.BorderBrush = Theme.Brush("#30FFFFFF");
        cover.BorderThickness = new Thickness(.6);
        cover.Child = placeholder is null ? new Border
        {
            Width = cover.Width * .53, Height = 8, CornerRadius = new CornerRadius(4), Background = Brushes.Black,
            BorderBrush = Theme.Brush("#60FFFFFF"), BorderThickness = new Thickness(.8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        } : Theme.Symbol(Symbol(placeholder), cover.Width * .42, Brushes.White);
    }

    private Button SettingsButton(double size)
    {
        var button = Round(Theme.Symbol(WidgetCatalog.Onbun.Glyph, 13, Brushes.White), "Onbun Settings", size);
        button.Background = Theme.Brush("#22FFFFFF");
        button.Focusable = true;
        Theme.Tip(button, "Onbun Settings", PlacementMode.Top, 6);
        button.Click += (_, _) => OpenSettings();
        return button;
    }

    private static Border NoticeDot() => new()
    {
        Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5), Background = Theme.Brush("#FF453A"), Visibility = Visibility.Collapsed,
        BorderBrush = Brushes.Black, BorderThickness = new Thickness(1.5), IsHitTestVisible = false
    };

    /// <summary>Island symbols drawn with Segoe Fluent Icons.</summary>
    private static string Symbol(string? name) => name switch
    {
        "play" => "", "pause" => "", "next" => "", "previous" => "", "speaker" => "", "open" => "",
        "mic" => "", "mic-off" => "", "headphones" => "", "bell" => "", _ => ""
    };

    #endregion

    #region Panel

    private void TogglePanel()
    {
        if (panel is not null) { panel.Close(); return; }
        if (!available || Environment.TickCount64 - panelClosedAt < 400) return;
        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
        var heading = new DockPanel { Margin = new Thickness(1, 0, 0, 11) };
        heading.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Background = AppIcon.Value, Margin = new Thickness(0, 0, 10, 0) });
        var settings = SettingsButton(32);
        DockPanel.SetDock(settings, System.Windows.Controls.Dock.Right);
        heading.Children.Add(settings);
        var name = Theme.Label("Onbun", 17, true);
        name.Foreground = Brushes.White;
        heading.Children.Add(name);
        body.Children.Add(heading);
        body.Children.Add(new Border { Height = 1, Background = Theme.Brush("#29FFFFFF"), Margin = new Thickness(0, 0, 0, 11) });

        panelStatus = Theme.Label("", 12);
        panelStatus.Foreground = Theme.Brush("#FFFFBEAE");
        panelStatus.Margin = new Thickness(2, 0, 0, 8);
        body.Children.Add(panelStatus);
        panelBody = new StackPanel();
        panelScroll = new ScrollViewer { Content = panelBody, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 345 };
        body.Children.Add(panelScroll);
        panel = new WidgetPanel(compact ? tile : card, body, 360, Brushes.Black);
        panel.Closing += () => panelClosedAt = Environment.TickCount64;
        panel.Closed += () =>
        {
            panel = null;
            panelBody = null;
            panelScroll = null;
            panelStatus = null;
            panelKey = "";
            panelClosedAt = Environment.TickCount64;
            PopupChanged?.Invoke(false);
        };
        FillPanel(true);
        PopupChanged?.Invoke(true);
        panel.Open();
    }

    private void FillPanel(bool force)
    {
        if (panel is null || panelBody is null || panelStatus is null || panelScroll is null || sliding) return;
        panelStatus.Text = settingsError ?? "";
        panelStatus.Visibility = settingsError is null ? Visibility.Collapsed : Visibility.Visible;
        string key = state.Key;
        if (!force && key == panelKey) return;
        panelKey = key;
        double offset = panelScroll.VerticalOffset;
        panelBody.Children.Clear();

        foreach (var notice in state.Notices) panelBody.Children.Add(NoticeRow(notice));
        var cards = state.Parts.Where(part => part.Expanded is not null).ToArray();
        foreach (var part in cards) panelBody.Children.Add(PartCard(part));
        if (cards.Length == 0)
        {
            var empty = Theme.Label(state.Parts.Count > 0 ? "Nothing to show right now." : "Add apps in Onbun Settings → Library.", 12.5);
            empty.Foreground = Theme.Brush("#99FFFFFF");
            empty.TextWrapping = TextWrapping.Wrap;
            empty.Margin = new Thickness(2, 4, 2, 6);
            panelBody.Children.Add(empty);
        }
        if (offset > 0) panelScroll.ScrollToVerticalOffset(offset);
    }

    private FrameworkElement NoticeRow(IslandNotice notice)
    {
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Theme.Brush("#FF453A"), Margin = new Thickness(4, 0, 10, 0) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = Theme.Label(notice.Count > 1 ? $"{notice.Name} · {notice.Count}" : notice.Name, 12.5, true);
        heading.Foreground = Brushes.White;
        text.Children.Add(heading);
        if (!string.IsNullOrEmpty(notice.Text))
        {
            var body = Theme.Label(notice.Text, 11.5);
            body.Foreground = Theme.Brush("#B3FFFFFF");
            body.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(body);
        }
        var clear = Round(Theme.Symbol("", 10, Brushes.White), $"Clear {notice.Name} notifications", 26);
        clear.Click += (_, _) => Send("notifications", "clear", JsonValue.Create(notice.App));
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(dot);
        DockPanel.SetDock(clear, System.Windows.Controls.Dock.Right);
        row.Children.Add(clear);
        row.Children.Add(text);
        return new Border { Child = row, Background = Theme.Brush("#14FFFFFF"), CornerRadius = new CornerRadius(12), Padding = new Thickness(6, 8, 8, 8), Margin = new Thickness(0, 0, 0, 8) };
    }

    private FrameworkElement PartCard(IslandPart part)
    {
        var expanded = part.Expanded!;
        var cover = Cover(52, 10);
        ShowCover(cover, expanded.Image, expanded.Placeholder);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        var heading = Theme.Label(expanded.Title, 14, true);
        heading.Foreground = Brushes.White;
        heading.ToolTip = expanded.Title;
        words.Children.Add(heading);
        if (!string.IsNullOrEmpty(expanded.Subtitle))
        {
            var line = Theme.Label(expanded.Subtitle, 12);
            line.Foreground = Theme.Brush("#B3FFFFFF");
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            line.Margin = new Thickness(0, 2, 0, 0);
            words.Children.Add(line);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var button in expanded.Buttons)
        {
            var control = Round(Theme.Symbol(Symbol(button.Symbol), button.Symbol is "play" or "pause" ? 17 : 14, Brushes.White), button.Label,
                button.Symbol is "play" or "pause" ? 40 : 34);
            control.Click += (_, _) => Send(part.App, button.Action, button.Value?.DeepClone());
            buttons.Children.Add(control);
        }
        var main = new DockPanel { LastChildFill = true };
        main.Children.Add(cover);
        DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
        main.Children.Add(buttons);
        main.Children.Add(words);
        var stack = new StackPanel();
        stack.Children.Add(main);
        if (expanded.Slider is { } slider) stack.Children.Add(SliderRow(part, slider));
        if (expanded.Footer is { } footer)
        {
            var link = Theme.Button(Theme.Label(footer.Label, 12, true), footer.Label, ButtonLook.Pill);
            ((TextBlock)link.Content).Foreground = Brushes.White;
            link.Padding = new Thickness(12, 5, 12, 5);
            link.Background = Theme.Brush("#24FFFFFF");
            link.Click += (_, _) => Send(part.App, footer.Action, footer.Value?.DeepClone());
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            row.Children.Add(link);
            if (!string.IsNullOrEmpty(footer.Note))
            {
                var note = Theme.Label(footer.Note, 11.5);
                note.Foreground = Theme.Brush("#80FFFFFF");
                note.HorizontalAlignment = HorizontalAlignment.Right;
                row.Children.Add(note);
            }
            stack.Children.Add(row);
        }
        Theme.Tip(cover, part.Name, PlacementMode.Top, 6);
        return new Border { Child = stack, Background = Theme.Brush("#14FFFFFF"), CornerRadius = new CornerRadius(14), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8) };
    }

    private FrameworkElement SliderRow(IslandPart part, IslandSlider slider)
    {
        var output = Theme.Label(slider.Display ?? $"{slider.Value}%", 11.5);
        output.Foreground = Theme.Brush("#A6FFFFFF");
        output.MinWidth = 38;
        output.TextAlignment = TextAlignment.Right;
        var level = new LevelBar(slider.Value) { IsEnabled = !slider.Disabled, Margin = new Thickness(10, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(level, slider.Label);
        level.Changing += value => { sliding = true; output.Text = $"{value}%"; };
        level.Changed += value =>
        {
            sliding = false;
            panelKey = "";
            Send(part.App, slider.Action, JsonValue.Create(value));
        };
        var row = new DockPanel { Margin = new Thickness(4, 10, 2, 0), Opacity = slider.Disabled ? .45 : 1 };
        row.Children.Add(Theme.Symbol(Symbol(slider.Symbol), 14, Theme.Brush("#CCFFFFFF")));
        DockPanel.SetDock(output, System.Windows.Controls.Dock.Right);
        row.Children.Add(output);
        row.Children.Add(level);
        return row;
    }

    private static Button Round(UIElement content, string name, double size)
    {
        var button = Theme.Button(content, name, ButtonLook.Pill);
        button.Width = button.Height = size;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(1, 0, 1, 0);
        return button;
    }

    #endregion

    /// <summary>A thin level bar the island uses for volume: drag or click to set it.</summary>
    private sealed class LevelBar : Grid
    {
        private readonly Border fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(3), Background = Brushes.White, Height = 6 };
        private bool dragging;
        private int value;

        internal event Action<int>? Changing;
        internal event Action<int>? Changed;

        internal LevelBar(int value)
        {
            this.value = value;
            Height = 18;
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Theme.Brush("#40FFFFFF"), Height = 6 });
            Children.Add(fill);
            SizeChanged += (_, _) => Draw();
            MouseLeftButtonDown += (_, args) => { if (!IsEnabled) return; dragging = true; CaptureMouse(); Move(args); args.Handled = true; };
            MouseMove += (_, args) => { if (dragging) Move(args); };
            MouseLeftButtonUp += (_, args) =>
            {
                if (!dragging) return;
                dragging = false;
                ReleaseMouseCapture();
                Changed?.Invoke(this.value);
                args.Handled = true;
            };
        }

        private void Move(MouseEventArgs args)
        {
            value = (int)Math.Round(Math.Clamp(args.GetPosition(this).X / Math.Max(1, ActualWidth), 0, 1) * 100);
            Draw();
            Changing?.Invoke(value);
        }

        private void Draw() => fill.Width = Math.Max(fill.Height, ActualWidth * value / 100);
    }

    /// <summary>The island's waveform: four bars in the part's accent colour that move while it is active.</summary>
    private sealed class Wave : StackPanel
    {
        private readonly ScaleTransform[] bars = new ScaleTransform[4];
        private readonly MotionLoop waving;
        private readonly SolidColorBrush brush = new(Color.FromRgb(229, 229, 234));
        private bool playing;

        internal Wave()
        {
            Orientation = Orientation.Horizontal;
            VerticalAlignment = VerticalAlignment.Center;
            Height = 18;
            waving = new MotionLoop(this, Move, () =>
            {
                foreach (var bar in bars) bar.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            });
            for (int index = 0; index < bars.Length; index++)
            {
                bars[index] = new ScaleTransform(1, .3);
                Children.Add(new Border
                {
                    Width = 3, Height = 16, Margin = new Thickness(1, 0, 1, 0), CornerRadius = new CornerRadius(1.5), Background = brush,
                    RenderTransformOrigin = new Point(.5, .5), RenderTransform = bars[index], VerticalAlignment = VerticalAlignment.Center
                });
            }
        }

        internal Color Color { set => brush.Color = value; }

        internal bool Playing
        {
            set
            {
                if (playing == value) return;
                playing = value;
                waving.Wanted = value;
            }
        }

        private void Move()
        {
            for (int index = 0; index < bars.Length; index++)
            {
                var bounce = new DoubleAnimation(.25, 1, TimeSpan.FromMilliseconds(360 + index * 95))
                {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                    BeginTime = TimeSpan.FromMilliseconds(index * 70)
                };
                Timeline.SetDesiredFrameRate(bounce, Motion.LevelFrameRate);
                bars[index].BeginAnimation(ScaleTransform.ScaleYProperty, bounce);
            }
        }
    }
}

#region Island data

internal sealed record IslandCompact(string Title, string? Image, string? Accent, bool Activity);
internal sealed record IslandButton(string Symbol, string Action, JsonNode? Value, string Label);
internal sealed record IslandSlider(string Action, int Value, string Label, string Symbol, string? Display, bool Disabled);
internal sealed record IslandFooter(string Label, string Action, JsonNode? Value, string? Note);
internal sealed record IslandExpanded(string Title, string? Subtitle, string? Image, string Placeholder, IReadOnlyList<IslandButton> Buttons, IslandSlider? Slider, IslandFooter? Footer);
internal sealed record IslandPart(string App, string Name, IslandCompact? Compact, IslandExpanded? Expanded);
internal sealed record IslandNotice(string App, string Name, int Count, string? Text);

internal sealed record IslandState(IReadOnlyList<IslandPart> Parts, IReadOnlyList<IslandNotice> Notices, string? Overlay, string Key)
{
    internal static IslandState Empty { get; } = new([], [], null, "");

    internal static IslandState Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var parts = new List<IslandPart>();
        if (root.TryGetProperty("island", out var island) && island.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in island.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object) continue;
                IslandCompact? compact = null;
                if (part.TryGetProperty("compact", out var c) && c.ValueKind == JsonValueKind.Object && Text(c, "title") is { } compactTitle)
                    compact = new IslandCompact(compactTitle, Text(c, "image"), Text(c, "accent"), c.TryGetProperty("activity", out var a) && a.ValueKind == JsonValueKind.True);
                IslandExpanded? expanded = null;
                if (part.TryGetProperty("expanded", out var e) && e.ValueKind == JsonValueKind.Object && Text(e, "title") is { } expandedTitle)
                {
                    var buttons = new List<IslandButton>();
                    if (e.TryGetProperty("buttons", out var list) && list.ValueKind == JsonValueKind.Array)
                        foreach (var b in list.EnumerateArray())
                            if (Text(b, "action") is { } action) buttons.Add(new IslandButton(Text(b, "symbol") ?? "note", action, Value(b), Text(b, "label") ?? action));
                    IslandSlider? slider = null;
                    if (e.TryGetProperty("slider", out var s) && s.ValueKind == JsonValueKind.Object && Text(s, "action") is { } sliderAction)
                        slider = new IslandSlider(sliderAction, s.TryGetProperty("value", out var v) && v.TryGetInt32(out int level) ? Math.Clamp(level, 0, 100) : 0,
                            Text(s, "label") ?? "Level", Text(s, "symbol") ?? "speaker", Text(s, "display"), s.TryGetProperty("disabled", out var d) && d.ValueKind == JsonValueKind.True);
                    IslandFooter? footer = null;
                    if (e.TryGetProperty("footer", out var f) && f.ValueKind == JsonValueKind.Object && Text(f, "action") is { } footerAction && Text(f, "label") is { } footerLabel)
                        footer = new IslandFooter(footerLabel, footerAction, Value(f), Text(f, "note"));
                    expanded = new IslandExpanded(expandedTitle, Text(e, "subtitle"), Text(e, "image"), Text(e, "placeholder") ?? "note", buttons, slider, footer);
                }
                if (compact is null && expanded is null) continue;
                parts.Add(new IslandPart(Text(part, "app") ?? "", Text(part, "name") ?? Text(part, "app") ?? "App", compact, expanded));
            }
        }
        var notices = new List<IslandNotice>();
        if (root.TryGetProperty("notifications", out var notifications) && notifications.ValueKind == JsonValueKind.Array)
        {
            foreach (var notice in notifications.EnumerateArray())
            {
                if (Text(notice, "app") is not { } app) continue;
                string? latest = notice.TryGetProperty("latest", out var item) && item.ValueKind == JsonValueKind.Object ? Text(item, "title") ?? Text(item, "body") : null;
                notices.Add(new IslandNotice(app, Text(notice, "name") ?? app, notice.TryGetProperty("count", out var count) && count.TryGetInt32(out int number) ? number : 1, latest));
            }
        }
        string? overlay = root.TryGetProperty("islandOverlay", out var o) && o.ValueKind == JsonValueKind.Object ? Text(o, "title") : null;
        // The panel is rebuilt only when what it shows changes (images by identity, not by content).
        string key = JsonSerializer.Serialize(parts.Select(part => new object?[]
        {
            part.App, part.Expanded?.Title, part.Expanded?.Subtitle, part.Expanded?.Image?.Length, part.Expanded?.Image?.GetHashCode(),
            string.Join(',', part.Expanded?.Buttons.Select(button => button.Symbol + button.Action) ?? []), part.Expanded?.Slider?.Value,
            part.Expanded?.Slider?.Display, part.Expanded?.Footer?.Label
        })) + JsonSerializer.Serialize(notices);
        return new IslandState(parts, notices, overlay, key);

        static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { Length: > 0 } text ? text : null;

        static JsonNode? Value(JsonElement element) =>
            element.TryGetProperty("value", out var value) && value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ? JsonNode.Parse(value.GetRawText()) : null;
    }
}

/// <summary>Decodes island artwork (data URLs or https images) once and shares it.</summary>
internal static class OnbunImages
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    internal static event Action? Loaded;

    internal static ImageSource? Get(string? source)
    {
        if (string.IsNullOrEmpty(source)) return null;
        if (Cache.TryGetValue(source, out var image)) return image;
        if (source.StartsWith("data:", StringComparison.Ordinal))
        {
            int comma = source.IndexOf(',');
            try { return Cache[source] = comma < 0 ? null : Decode(Convert.FromBase64String(source[(comma + 1)..])); }
            catch (FormatException) { return Cache[source] = null; }
        }
        if (!source.StartsWith("https://", StringComparison.Ordinal)) return null;
        Cache[source] = null;
        if (Cache.Count > 64) foreach (var key in Cache.Keys.Take(16)) Cache.TryRemove(key, out _);
        _ = Task.Run(async () =>
        {
            try { Cache[source] = Decode(await Http.GetByteArrayAsync(source)); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { return; }
            Application.Current?.Dispatcher.BeginInvoke(() => Loaded?.Invoke());
        });
        return null;
    }

    private static ImageSource? Decode(byte[] data)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 160;
            image.StreamSource = new MemoryStream(data);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is NotSupportedException or FileFormatException or ArgumentException or IOException) { return null; }
    }
}

#endregion

/// <summary>
/// Talks to the Onbun app running on this PC the way its own island does: plain HTTP on the loopback address,
/// authorized with this PC's Onbun key, which Onbun keeps encrypted for the signed-in Windows user.
/// </summary>
internal sealed class OnbunClient
{
    private const string Base = "http://127.0.0.1:4317";
    private static readonly string[] ProfileNames = ["winmore", "WinMore", "Onbun", "ashinaga"];
    private readonly HttpClient http = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };
    private string? token;
    private long nextKeyRead;
    private EntityTagHeaderValue? islandTag;
    private IslandState? cachedIsland;

    internal IslandState? ReadIsland()
    {
        var running = Process.GetProcessesByName("Onbun");
        foreach (var process in running) process.Dispose();
        if (running.Length == 0) { ClearIsland(); return null; }
        if (Key() is not { } key) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Base + "/api/state?view=island");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (islandTag is not null) request.Headers.IfNoneMatch.Add(islandTag);
            using var response = http.Send(request);
            if (response.StatusCode == System.Net.HttpStatusCode.NotModified) return cachedIsland;
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                token = null;
                nextKeyRead = 0;
                ClearIsland();
                return null;
            }
            if (!response.IsSuccessStatusCode) return null;
            using var reader = new StreamReader(response.Content.ReadAsStream());
            var next = IslandState.Parse(reader.ReadToEnd());
            islandTag = next is null ? null : response.Headers.ETag;
            cachedIsland = islandTag is null ? null : next;
            return next;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidOperationException) { return null; }
    }

    private void ClearIsland()
    {
        islandTag = null;
        cachedIsland = null;
    }

    internal async Task Command(string module, string action, JsonNode? value)
    {
        if (Key() is not { } key) return;
        var body = new JsonObject { ["module"] = module, ["action"] = action };
        if (value is not null) body["value"] = value;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Base + "/api/command")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await http.SendAsync(request);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { }
    }

    private string? Key()
    {
        if (token is not null) return token;
        if (Environment.TickCount64 < nextKeyRead) return null;
        nextKeyRead = Environment.TickCount64 + 10_000;
        string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var name in ProfileNames)
        {
            var profile = Path.Combine(data, name);
            if (ReadKey(profile) is { } key) return token = key;
        }
        return null;
    }

    private static string? ReadKey(string profile)
    {
        try
        {
            var pairing = Path.Combine(profile, "pairing.json");
            if (!File.Exists(pairing)) return null;
            using var saved = JsonDocument.Parse(File.ReadAllText(pairing));
            string? key = null;
            if (saved.RootElement.TryGetProperty("plain", out var plain)) key = plain.GetString();
            else if (saved.RootElement.TryGetProperty("secret", out var secret) && secret.GetString() is { } sealedKey)
                key = Unseal(Convert.FromBase64String(sealedKey), Path.Combine(profile, "Local State"));
            return key is { Length: 48 } && key.All(Uri.IsHexDigit) ? key : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException or CryptographicException or InvalidOperationException) { return null; }
    }

    /// <summary>Electron's safeStorage on Windows: AES-256-GCM ("v10") with a key that DPAPI protects for this user.</summary>
    private static string? Unseal(byte[] data, string localState)
    {
        if (data.Length > 3 + 12 + 16 && data[0] == 'v' && data[1] == '1' && data[2] == '0')
        {
            using var state = JsonDocument.Parse(File.ReadAllText(localState));
            var protectedKey = Convert.FromBase64String(state.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString() ?? "");
            if (protectedKey.Length < 6 || Encoding.ASCII.GetString(protectedKey, 0, 5) != "DPAPI") return null;
            var key = Unprotect(protectedKey[5..]);
            if (key is not { Length: 32 }) return null;
            var nonce = data[3..15];
            var cipher = data[15..^16];
            var tag = data[^16..];
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        return Unprotect(data) is { } legacy ? Encoding.UTF8.GetString(legacy) : null;
    }

    private static byte[]? Unprotect(byte[] data)
    {
        var input = new DataBlob { Size = data.Length, Data = Marshal.AllocHGlobal(data.Length) };
        try
        {
            Marshal.Copy(data, 0, input.Data, data.Length);
            if (!CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out var output)) return null;
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public nint Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out DataBlob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}
