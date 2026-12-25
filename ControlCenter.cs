using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Devices.Radios;

namespace Midna;

/// <summary>Midna's own quick settings: connections, sound and the switches people reach for most.</summary>
internal sealed class ControlCenter : BarPanel
{
    private const double PanelWidth = 348;
    private readonly Preferences preferences;
    private readonly Action save;
    private readonly SystemVolume output = new(), microphone = new(microphone: true);
    private readonly DispatcherTimer follow = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly StackPanel devices = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
    private Tile? network, bluetooth, quiet, mic;
    private PanelSlider? volume;
    private TextBlock? level, deviceName, deviceChevron;
    private Radio? wifiRadio, bluetoothRadio;
    private string? shownDevice;

    internal ControlCenter(Preferences preferences, Action save) : base("Midna Control Center", PanelWidth)
    {
        this.preferences = preferences;
        this.save = save;
        follow.Tick += (_, _) => FollowSound();
        Closed += (_, _) =>
        {
            follow.Stop();
            foreach (var radio in new[] { wifiRadio, bluetoothRadio })
                if (radio is not null) radio.StateChanged -= RadioChanged;
            output.Dispose();
            microphone.Dispose();
        };
    }

    protected override void Build()
    {
        var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(-4) };
        network = Add(new Tile("\uE774", "Network", ToggleWifi, "network-status"));
        bluetooth = Add(new Tile("\uE702", "Bluetooth", () => Toggle(bluetoothRadio, "bluetooth"), "bluetooth"));
        quiet = Add(new Tile("\uE708", "Do not disturb", ToggleQuiet, "notifications"));
        mic = Add(new Tile("\uE720", "Microphone", ToggleMicrophone, "sound"));
        Tile? arrange = null, overlay = null;
        arrange = Add(new Tile("\uF5EF", "Tile windows", () =>
        {
            preferences.TileWindows = !preferences.TileWindows;
            save();
            arrange!.Set(preferences.TileWindows);
        }, null));
        overlay = Add(new Tile("\uE9D2", "Performance", () =>
        {
            preferences.PerformanceOverlay = !preferences.PerformanceOverlay;
            save();
            overlay!.Set(preferences.PerformanceOverlay);
        }, null));
        arrange.Set(preferences.TileWindows);
        overlay.Set(preferences.PerformanceOverlay);
        Card(tiles, new Thickness(12));

        var sound = new StackPanel();
        var heading = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
        level = Theme.Label("", 12);
        level.Foreground = Theme.Muted;
        DockPanel.SetDock(level, System.Windows.Controls.Dock.Right);
        heading.Children.Add(level);
        heading.Children.Add(Theme.Label("Sound", 13, true));
        sound.Children.Add(heading);
        volume = new PanelSlider("Volume");
        volume.Moved += value =>
        {
            if (output.ReadState() is { Muted: true } && value > 0) output.SetMuted(false);
            output.SetLevel(value);
            ShowVolume(value, muted: false);
        };
        sound.Children.Add(volume);
        var row = new DockPanel { Margin = new Thickness(9, 8, 9, 8) };
        deviceChevron = Theme.Symbol("\uE70D", 10, Theme.Muted);
        DockPanel.SetDock(deviceChevron, System.Windows.Controls.Dock.Right);
        row.Children.Add(deviceChevron);
        var speaker = Theme.Symbol("\uE7F5", 14, Theme.Text);
        speaker.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(speaker);
        deviceName = Theme.Label("Audio output", 12.5);
        row.Children.Add(deviceName);
        var picker = Surface(row, "Audio output", () =>
        {
            bool open = devices.Visibility != Visibility.Visible;
            devices.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            deviceChevron.Text = open ? "\uE70E" : "\uE70D";
        }, 10);
        picker.Margin = new Thickness(0, 6, 0, 0);
        sound.Children.Add(picker);
        sound.Children.Add(devices);
        Card(sound, new Thickness(12, 12, 12, 8));

        var links = new DockPanel { LastChildFill = false };
        var settings = GlyphButton("\uE713", "Windows settings", () => Open("ms-settings:"));
        DockPanel.SetDock(settings, System.Windows.Controls.Dock.Right);
        links.Children.Add(settings);
        links.Children.Add(TextButton("Volume mixer", () => Open("ms-settings:apps-volume")));
        links.Children.Add(TextButton("Night light", () => Open("ms-settings:nightlight")));
        links.Children.Add(TextButton("Cast", () => { NativePanelGuard.AllowBriefly(); Open("ms-settings-connectabledevices:devicediscovery"); }));
        Card(links, new Thickness(6));

        FollowSound();
        follow.Start();
        ReadSwitches();
        ReadDevices();

        Tile Add(Tile tile)
        {
            tiles.Children.Add(tile.View);
            return tile;
        }
    }

    private void Open(string target)
    {
        Dismiss();
        DesktopApps.Launch(target);
    }

    private void FollowSound()
    {
        if (output.ReadState() is { } state)
        {
            volume!.IsEnabled = true;
            if (!volume.Dragging) ShowVolume(state.Level, state.Muted);
            if (shownDevice is not null && shownDevice != state.Device) ReadDevices();
        }
        else
        {
            volume!.IsEnabled = false;
            volume.Glyph = "\uE74F";
            level!.Text = "No output";
        }
        if (microphone.ReadState() is { } input) mic!.Set(!input.Muted, input.Muted ? "Muted" : "On", input.Muted ? "\uF781" : "\uE720");
        else mic!.Unavailable("Not connected");
    }

    private void ShowVolume(double value, bool muted)
    {
        volume!.Follow(value);
        volume.Glyph = muted ? "\uE74F" : DesktopFeedback.VolumeGlyph(value);
        level!.Text = muted ? "Muted" : $"{Math.Round(value * 100)}%";
    }

    private async void ReadDevices()
    {
        var found = await Task.Run(MicrophoneActivity.PlaybackDevices);
        if (!IsOpen) return;
        devices.Children.Clear();
        foreach (var device in found)
        {
            bool current = device.Detail == "Current audio output";
            if (current) (shownDevice, deviceName!.Text) = (device.Target, device.Name);
            var row = new DockPanel { Margin = new Thickness(9, 6, 9, 7) };
            var check = Theme.Symbol(current ? "\uE73E" : "", 12, Theme.PopupFocus);
            check.Width = 14;
            check.Margin = new Thickness(0, 0, 9, 0);
            row.Children.Add(check);
            row.Children.Add(Theme.Label(device.Name, 12.5, current));
            devices.Children.Add(Surface(row, current ? device.Name + ", current" : device.Name, async () =>
            {
                await Task.Run(() => MicrophoneActivity.SetPlaybackDevice(device.Target));
                ReadDevices();
            }, 10));
        }
    }

    private void ToggleMicrophone()
    {
        if (microphone.ReadState() is { } state) microphone.SetMuted(!state.Muted);
        FollowSound();
    }

    private async void ToggleQuiet()
    {
        bool changed = await Task.Run(DoNotDisturb.Toggle);
        if (!changed) { Open("ms-settings:notifications"); return; }
        ReadQuiet();
    }

    private async void ReadQuiet()
    {
        var on = await Task.Run(DoNotDisturb.Read);
        if (on is { } value) quiet!.Set(value);
        else quiet!.Set(false, "Open settings");
    }

    private async void ReadSwitches()
    {
        ReadQuiet();
        var connection = Task.Run(DesktopConnectivity.Read);
        try
        {
            if (await Radio.RequestAccessAsync() == RadioAccessStatus.Allowed)
            {
                var radios = await Radio.GetRadiosAsync();
                if (!IsOpen) return;
                wifiRadio = radios.FirstOrDefault(radio => radio.Kind == RadioKind.WiFi);
                bluetoothRadio = radios.FirstOrDefault(radio => radio.Kind == RadioKind.Bluetooth);
                foreach (var radio in new[] { wifiRadio, bluetoothRadio })
                    if (radio is not null) radio.StateChanged += RadioChanged;
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException) { }
        ShowRadios(await connection);
    }

    private void RadioChanged(Radio sender, object args) => Dispatcher.BeginInvoke(async () =>
    {
        // Windows takes a moment to notice that the connection went with the radio.
        await Task.Delay(300);
        if (IsOpen) ShowRadios(await Task.Run(DesktopConnectivity.Read));
    });

    private void ShowRadios(DesktopNetwork connection)
    {
        if (!IsOpen) return;
        if (wifiRadio is { } wifi && connection != DesktopNetwork.Ethernet)
            network!.Set(wifi.State == RadioState.On, wifi.State != RadioState.On ? "Off" : connection == DesktopNetwork.Wifi ? "Connected" : "Not connected",
                "\uE701", "Wi-Fi");
        else
            network!.Set(connection != DesktopNetwork.Offline, connection == DesktopNetwork.Offline ? "No internet" : "Connected",
                connection == DesktopNetwork.Ethernet ? "\uE839" : "\uE774", connection == DesktopNetwork.Ethernet ? "Ethernet" : "Network");
        if (bluetoothRadio is { } radio) bluetooth!.Set(radio.State == RadioState.On);
        else bluetooth!.Unavailable("Not available");
    }

    private void ToggleWifi()
    {
        // A cable has no switch, so the tile leads to its settings instead.
        if (wifiRadio is not null && network!.Title == "Wi-Fi") Toggle(wifiRadio, "network-wifi");
        else Open("ms-settings:network-status");
    }

    private async void Toggle(Radio? radio, string page)
    {
        try
        {
            if (radio is not null && await radio.SetStateAsync(radio.State == RadioState.On ? RadioState.Off : RadioState.On) == RadioAccessStatus.Allowed) return;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException) { }
        Open("ms-settings:" + page);
    }

    /// <summary>A switch with its icon, name and state. Right-click opens its page in Windows Settings.</summary>
    private sealed class Tile
    {
        private readonly TextBlock glyph, title = Theme.Label("", 12.5, true), state = Theme.Label("", 11);
        private readonly Border disc;

        internal Tile(string symbol, string name, Action click, string? page)
        {
            glyph = Theme.Symbol(symbol, 15, Theme.Text);
            disc = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Child = glyph, Margin = new Thickness(0, 0, 9, 0) };
            title.Text = name;
            state.Foreground = Theme.Muted;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(title);
            words.Children.Add(state);
            var row = new DockPanel { Margin = new Thickness(9, 9, 8, 9) };
            row.Children.Add(disc);
            row.Children.Add(words);
            View = Surface(row, name, click, 13, Theme.PopupItem);
            View.Margin = new Thickness(4);
            if (page is not null)
            {
                View.PreviewMouseRightButtonUp += (_, args) =>
                {
                    args.Handled = true;
                    if (Window.GetWindow(View) is ControlCenter panel) panel.Open("ms-settings:" + page);
                };
            }
            Set(false, "");
        }

        internal Button View { get; }
        internal string Title => title.Text;

        internal void Set(bool on, string? detail = null, string? symbol = null, string? name = null)
        {
            if (symbol is not null) glyph.Text = symbol;
            if (name is not null) title.Text = name;
            state.Text = detail ?? (on ? "On" : "Off");
            disc.Background = on ? Theme.PopupFocus : Theme.PopupStroke;
            glyph.Foreground = on ? Theme.PopupSurface : Theme.Text;
            View.IsEnabled = true;
            AutomationProperties.SetName(View, state.Text.Length > 0 ? $"{title.Text}, {state.Text}" : title.Text);
        }

        internal void Unavailable(string detail)
        {
            Set(false, detail);
            View.IsEnabled = false;
        }
    }
}
