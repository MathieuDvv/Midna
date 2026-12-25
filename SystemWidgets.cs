using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Midna;

internal sealed class SystemWidget : UtilityWidget
{
    private sealed record Reading(string Value, string Caption, double? Level, params Row[] Rows)
    {
        internal double? Upload { get; init; }
        internal bool Charging { get; init; }
    }
    private sealed record Row(string Label, string Value, double? Level = null);

    private static readonly Reading Unavailable = new("—", "Unavailable", null, new Row("Status", "Windows data is unavailable"));
    private readonly Func<WidgetOptions, Reading> read;
    private readonly int interval;
    private readonly Queue<double> samples = new(), upload = new();
    private StackPanel? details;
    private Reading current = Unavailable;
    private long nextRead;
    private int generation;
    private bool reading;
    private WidgetOptions options = WidgetOptions.Default;

    private SystemWidget(WidgetKind kind, Func<WidgetOptions, Reading> read, int interval, double width) : base(kind, width, kind == WidgetCatalog.Network ? 14 : kind == WidgetCatalog.Storage ? 16 : 18, (corner, alone) => Picture(kind, corner, alone))
    {
        this.read = read;
        this.interval = interval;
        Show("—", "Reading…");
    }

    private static WidgetArt Picture(WidgetKind kind, double corner, bool alone) => kind.Id switch
    {
        "system" => new UsageArt { Corner = corner, Alone = alone },
        "battery" => new BatteryArt { Corner = corner, Alone = alone },
        "network" => new TrafficArt { Corner = corner, Alone = alone },
        _ => new StorageArt { Corner = corner, Alone = alone }
    };

    internal static SystemWidget Monitor()
    {
        var sampler = new PerformanceSampler();
        return new SystemWidget(WidgetCatalog.System, options => ReadPerformance(sampler.Read(options.Drive), options), 1000, 134);
    }
    internal static SystemWidget Battery() => new(WidgetCatalog.Battery, ReadBattery, 2500, 146);
    internal static SystemWidget Network()
    {
        var sampler = new NetworkSampler();
        return new SystemWidget(WidgetCatalog.Network, _ => sampler.Read(), 1250, 156);
    }
    internal static SystemWidget Storage() => new(WidgetCatalog.Storage, ReadStorage, 20_000, 154);

    protected override void PlacementChanged()
    {
        generation++;
        nextRead = 0;
        if (Placed) return;
        samples.Clear();
        upload.Clear();
        Paint();
    }

    public override void Configure(WidgetOptions value)
    {
        if (options == value) return;
        var before = options;
        options = value;
        Paint();
        if (Kind == WidgetCatalog.Network || before.Primary == value.Primary && before.Drive == value.Drive && before.Content == value.Content) return;
        generation++;
        nextRead = 0;
        samples.Clear();
        Render(Unavailable);
    }

    public override void Update(DateTime now)
    {
        if (!Placed || reading || Environment.TickCount64 < nextRead) return;
        nextRead = Environment.TickCount64 + interval;
        _ = Refresh(generation, options);
    }

    private async Task Refresh(int requestedGeneration, WidgetOptions requestedOptions)
    {
        reading = true;
        try
        {
            Reading value = await Task.Run(() => read(requestedOptions));
            if (requestedGeneration != generation) return;
            Render(value);
        }
        catch (Exception error) when (error is IOException or NetworkInformationException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (requestedGeneration == generation) Render(Unavailable);
        }
        finally { reading = false; }
    }

    private void Render(Reading value)
    {
        if (Kind == WidgetCatalog.System && value.Level is double cpu) AddSample(samples, cpu);
        if (Kind == WidgetCatalog.Network)
        {
            if (value.Level is double down && value.Upload is double up)
            {
                AddSample(samples, down);
                AddSample(upload, up);
            }
            else
            {
                samples.Clear();
                upload.Clear();
            }
        }
        bool changed = !current.Rows.SequenceEqual(value.Rows);
        current = value;
        Paint();
        if (changed) DrawDetails();
    }

    private void Paint()
    {
        string? only = Kind == WidgetCatalog.Network && options.Content is "download" or "upload" ? options.Content : null;
        bool offline = current.Value == "Offline";
        if (only is null || offline) Show(current.Value, current.Caption);
        else if (only == "download") Show(current.Value.TrimStart('↓', ' '), "Download");
        else Show(current.Caption.TrimStart('↑', ' '), "Upload");
        double[] history = samples.ToArray(), sent = upload.ToArray();
        foreach (var picture in new[] { CardArt, TileArt, PanelArt })
        {
            if (picture is UsageArt usage) usage.Update(current.Level, current.Value, history, ring: options.Alternate);
            else if (picture is BatteryArt battery) battery.Update(current.Level, current.Value, current.Charging, ring: options.Alternate);
            else if (picture is TrafficArt traffic) traffic.Update(history, sent, offline, arrows: options.Alternate, only);
            else if (picture is StorageArt storage) storage.Update(current.Level, current.Value, solid: options.Alternate);
        }
    }

    private static void AddSample(Queue<double> history, double sample)
    {
        if (history.Count == 24) history.Dequeue();
        history.Enqueue(sample);
    }

    protected override StackPanel CreatePanel()
    {
        var body = new StackPanel();
        details = new StackPanel();
        body.Children.Add(new ScrollViewer { MaxHeight = 300, Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        string target = Kind.Id switch
        {
            "system" => "taskmgr.exe", "battery" => "ms-settings:powersleep", "network" => "ms-settings:network-status", _ => "ms-settings:storagesense"
        };
        string label = Kind.Id switch
        {
            "system" => "Open Task Manager", "battery" => "Power & battery settings", "network" => "Network settings", _ => "Storage settings"
        };
        var settings = Control(Text(label, 12, true), label, () => DesktopApps.Launch(target));
        settings.HorizontalAlignment = HorizontalAlignment.Left;
        settings.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(settings);
        nextRead = 0;
        DrawDetails();
        return body;
    }

    protected override void PanelClosed() => details = null;

    private void DrawDetails()
    {
        if (details is null) return;
        details.Children.Clear();
        foreach (var row in current.Rows)
        {
            var body = new StackPanel();
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 167 });
            var label = Text(row.Label, 12, true);
            label.Margin = new Thickness(0, 0, 7, 0);
            line.Children.Add(label);
            var value = Text(row.Value, 12);
            value.TextWrapping = TextWrapping.Wrap;
            Grid.SetColumn(value, 1);
            line.Children.Add(value);
            body.Children.Add(line);
            if (row.Level is double level)
                body.Children.Add(new WidgetMeter(Colors.Track, Colors.Ink, perimeter: false) { Height = 4, Radius = 2, Fraction = level, Margin = new Thickness(0, 8, 0, 0) });
            details.Children.Add(new Border { Child = body, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 5), CornerRadius = new CornerRadius(9), Background = Colors.Soft });
        }
    }

    private static Reading ReadBattery(WidgetOptions options)
    {
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        var status = power.BatteryChargeStatus;
        double charge = power.BatteryLifePercent;
        if (status == System.Windows.Forms.BatteryChargeStatus.Unknown) return Unavailable;
        if (status.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery))
            return new Reading("AC", "No battery", null, new Row("Battery", "No battery detected"), new Row("Power source", "Plugged in"));
        if (charge < 0 || charge > 1) return Unavailable;
        bool plugged = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        bool charging = status.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging);
        string caption = charging ? "Charging" : plugged ? "Plugged in" : power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline ? "On battery" : "Power unknown";
        if (plugged && charge >= .995) caption = "Fully charged";
        var rows = new List<Row> { new("Battery charge", Percentage(charge), charge), new("Power source", caption) };
        if (!plugged && power.BatteryLifeRemaining is int seconds and >= 0)
        {
            var remaining = TimeSpan.FromSeconds(seconds);
            string estimate = remaining.TotalHours >= 1 ? $"{(int)remaining.TotalHours} h {remaining.Minutes} min" : $"{Math.Ceiling(remaining.TotalMinutes)} min";
            rows.Add(new("Time remaining", estimate));
            if (options.Content == "remaining") caption = estimate + " left";
        }
        return new Reading(Percentage(charge), caption, charge, rows.ToArray()) { Charging = plugged };
    }

    private static Reading ReadStorage(WidgetOptions options)
    {
        var drives = new List<(string Name, long Free, long Capacity)>();
        foreach (var drive in WidgetDrives.Fixed())
            if (WidgetDrives.Space(drive) is { } space) drives.Add((WidgetDrives.Display(drive.Name), space.Free, space.Capacity));
        string selected = WidgetDrives.Selection(options.Drive);
        var rows = drives.Select(drive => new Row(drive.Name, $"{Bytes(drive.Free)} free of {Bytes(drive.Capacity)}",
            Used(drive.Free, drive.Capacity))).ToList();
        var active = drives.FirstOrDefault(drive => drive.Name.Equals(selected, StringComparison.OrdinalIgnoreCase));
        if (active.Capacity == 0)
        {
            rows.Insert(0, new Row(selected, "Drive unavailable"));
            return new Reading("—", $"{selected} unavailable", null, rows.ToArray());
        }
        bool showUsed = options.Content == "used";
        return new Reading(Bytes(showUsed ? active.Capacity - active.Free : active.Free),
            $"{(showUsed ? "Used" : "Free")} on {active.Name}", Used(active.Free, active.Capacity), rows.ToArray());
    }

    private static Reading ReadPerformance(PerformanceReading reading, WidgetOptions options)
    {
        double? main = reading.Value(options.Primary);
        string Label(double? value) => value is double amount ? Percentage(amount) : "—";
        return new Reading(Label(main), options.Primary == PerformanceMetric.Disk ? $"Disk {reading.Drive}" : WidgetOptions.MetricName(options.Primary), main,
            new Row("CPU", Label(reading.Cpu), reading.Cpu),
            new Row("Memory", reading.Memory is null ? "—" : $"{Bytes(reading.MemoryUsed)} of {Bytes(reading.MemoryTotal)}", reading.Memory),
            new Row($"Disk space · {reading.Drive}", Label(reading.Disk), reading.Disk));
    }

    private static double Used(long free, long total) => Math.Clamp(1 - (double)free / total, 0, 1);
    private static string Percentage(double part) => $"{Math.Round(part * 100)}%";

    private static string Bytes(double amount)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        int unit = 0;
        while (amount >= 1024 && unit < units.Length - 1) { amount /= 1024; unit++; }
        return $"{amount:0.#} {units[unit]}";
    }

    private sealed class NetworkSampler
    {
        private Dictionary<string, (long Received, long Sent)> previous = new();
        private long timestamp;

        internal Reading Read()
        {
            long now = Stopwatch.GetTimestamp();
            double seconds = Stopwatch.GetElapsedTime(timestamp, now).TotalSeconds;
            var current = new Dictionary<string, (long Received, long Sent)>();
            var rows = new List<Row>();
            double down = 0, up = 0;
            bool measured = false;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                rows.Add(new Row(adapter.Name, adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Connected"));
                try
                {
                    var counters = adapter.GetIPStatistics();
                    var pair = (Received: counters.BytesReceived, Sent: counters.BytesSent);
                    current[adapter.Id] = pair;
                    if (seconds <= 0 || seconds > 10 || !previous.TryGetValue(adapter.Id, out var old)) continue;
                    down += Math.Max(0, pair.Received - old.Received) / seconds;
                    up += Math.Max(0, pair.Sent - old.Sent) / seconds;
                    measured = true;
                }
                catch (NetworkInformationException) { }
            }
            previous = current;
            timestamp = now;
            if (rows.Count == 0) return new Reading("Offline", "No connection", null, new Row("Status", "No active connection"));
            string download = measured ? Bytes(down) + "/s" : "—";
            string upload = measured ? Bytes(up) + "/s" : "—";
            rows.Insert(0, new Row("Upload", upload));
            rows.Insert(0, new Row("Download", download));
            return new Reading("↓ " + download, "↑ " + upload, measured ? TrafficScale(down) : null, rows.ToArray())
            { Upload = measured ? TrafficScale(up) : null };
        }

        private static double TrafficScale(double rate) => Math.Clamp(Math.Log10(1 + rate) / 7, 0, 1);
    }
}
