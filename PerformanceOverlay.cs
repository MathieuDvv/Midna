using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;

namespace Midna;

internal readonly record struct OverlayReading(double? Cpu, ulong MemoryUsed, ulong MemoryTotal, double? Gpu, ulong? VramUsed, ulong? VramTotal,
    double? GpuTemperature, FrameRateReading? Frames, string FrameStatus);

/// <summary>
/// A small, click-through, always-on-top readout of frame rate and system load, like the Xbox Game Bar performance widget.
/// It stays above borderless and windowed games; games in exclusive fullscreen own the display and hide it.
/// </summary>
internal sealed class PerformanceOverlay : Window
{
    internal const double WidthDip = 184, RowDip = 19, PaddingDip = 9, MarginDip = 14;
    private static readonly Brush Background1 = Frozen(Color.FromArgb(0xD0, 0x0E, 0x10, 0x14));
    private static readonly Brush Stroke = Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly Brush LabelBrush = Frozen(Color.FromRgb(0x9A, 0xA4, 0xB2));
    private static readonly Brush ValueBrush = Frozen(Color.FromRgb(0xF2, 0xF4, 0xF8));
    private static readonly Brush Good = Frozen(Color.FromRgb(0x6E, 0xE7, 0x8C));
    private static readonly Brush Fair = Frozen(Color.FromRgb(0xF5, 0xC8, 0x4B));
    private static readonly Brush Poor = Frozen(Color.FromRgb(0xFF, 0x6B, 0x6B));
    private readonly TextBlock fps, frame, cpu, gpu, memory, vram;
    private Native.Rect placed;

    internal PerformanceOverlay()
    {
        Title = "Midna Performance Overlay";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Focusable = false;
        Width = WidthDip;
        Height = Rows * RowDip + 2 * PaddingDip;
        var grid = new Grid { Margin = new Thickness(12, PaddingDip, 12, PaddingDip) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fps = Add("FPS", 0, out frame);
        cpu = Add("CPU", 1, out _);
        gpu = Add("GPU", 2, out _);
        memory = Add("RAM", 3, out _);
        vram = Add("VRAM", 4, out _);
        fps.FontWeight = FontWeights.SemiBold;
        Content = new Border
        {
            Background = Background1, BorderBrush = Stroke, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Child = grid, IsHitTestVisible = false
        };
        SourceInitialized += (_, _) =>
        {
            nint handle = Native.Handle(this);
            Native.MakeToolWindow(handle);
            Native.IgnoreMouse(handle);
        };

        TextBlock Add(string name, int row, out TextBlock detail)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowDip) });
            var label = Text(name, LabelBrush);
            Grid.SetRow(label, row);
            grid.Children.Add(label);
            var value = Text("—", ValueBrush);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            detail = Text("", LabelBrush);
            detail.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(detail, row);
            Grid.SetColumn(detail, 2);
            grid.Children.Add(detail);
            return value;
        }
    }

    private const int Rows = 5;

    private static TextBlock Text(string text, Brush brush)
    {
        var block = new TextBlock
        {
            Text = text, FontFamily = Theme.UiFont, FontSize = 12, Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);
        return block;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Places the overlay in a corner of the display and keeps it above other topmost windows.</summary>
    internal void Present(Native.Display display, int corner, double topOffsetDip = 0)
    {
        var bounds = display.Bounds;
        int width = display.Pixels(WidthDip), height = display.Pixels(Height), margin = display.Pixels(MarginDip);
        int left = corner is 1 or 3 ? bounds.Right - width - margin : bounds.Left + margin;
        int top = corner is 2 or 3 ? bounds.Bottom - height - margin : bounds.Top + margin + display.Pixels(topOffsetDip);
        var area = new Native.Rect(left, top, left + width, top + height);
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible) Show();
        if (area != placed)
        {
            placed = area;
            Native.Place(handle, area);
        }
        // Games and the window manager raise their own windows; restack without activating or moving.
        else Native.SetWindowPos(handle, Native.Topmost, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);
    }

    internal void Dismiss()
    {
        placed = default;
        if (IsVisible) Hide();
    }

    internal void Update(OverlayReading reading)
    {
        if (reading.Frames is { } frames)
        {
            Set(fps, frames.Fps.ToString("0", CultureInfo.CurrentCulture));
            fps.Foreground = frames.Fps >= 58 ? Good : frames.Fps >= 30 ? Fair : Poor;
            Set(frame, string.Create(CultureInfo.CurrentCulture, $"{frames.FrameMs:0.0} ms"));
        }
        else
        {
            Set(fps, reading.FrameStatus);
            fps.Foreground = LabelBrush;
            Set(frame, "");
        }
        Set(cpu, Percent(reading.Cpu));
        string load = Percent(reading.Gpu);
        Set(gpu, reading.GpuTemperature is { } temperature
            ? string.Create(CultureInfo.CurrentCulture, $"{load}   {temperature:0}°C") : load);
        Set(memory, reading.MemoryTotal == 0 ? "—" : Gigabytes(reading.MemoryUsed, reading.MemoryTotal));
        Set(vram, reading.VramUsed is { } used ? Gigabytes(used, reading.VramTotal) : "—");

        static string Percent(double? value) => value is { } fraction
            ? (fraction * 100).ToString("0", CultureInfo.CurrentCulture) + "%" : "—";
        static string Gigabytes(ulong used, ulong? total) => total is { } capacity && capacity > 0
            ? string.Create(CultureInfo.CurrentCulture, $"{used / 1073741824.0:0.0} / {capacity / 1073741824.0:0} GB")
            : string.Create(CultureInfo.CurrentCulture, $"{used / 1073741824.0:0.0} GB");
    }

    private static void Set(TextBlock block, string text)
    {
        if (block.Text != text) block.Text = text;
    }
}

/// <summary>GPU load, video memory and temperature: NVML on NVIDIA drivers, Windows GPU performance counters elsewhere.</summary>
internal sealed class GpuSampler : IDisposable
{
    private bool nvmlTried, nvml;
    private nint device;
    private nint query, engines, adapterMemory;
    private bool pdhTried, pdhPrimed;

    internal (double? Load, ulong? VramUsed, ulong? VramTotal, double? Temperature) Read()
    {
        if (!nvmlTried)
        {
            nvmlTried = true;
            try { nvml = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out device) == 0; }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { nvml = false; }
        }
        if (nvml)
        {
            double? load = nvmlDeviceGetUtilizationRates(device, out var rates) == 0 ? rates.Gpu / 100.0 : null;
            ulong? used = null, total = null;
            if (nvmlDeviceGetMemoryInfo(device, out var memory) == 0) { used = memory.Used; total = memory.Total; }
            double? temperature = nvmlDeviceGetTemperature(device, 0, out uint degrees) == 0 ? degrees : null;
            if (load is not null) return (load, used, total, temperature);
        }
        return ReadCounters();
    }

    private (double?, ulong?, ulong?, double?) ReadCounters()
    {
        if (!pdhTried)
        {
            pdhTried = true;
            if (PdhOpenQueryW(null, 0, out query) != 0) { query = 0; return default; }
            PdhAddEnglishCounterW(query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", 0, out engines);
            PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out adapterMemory);
        }
        if (query == 0 || PdhCollectQueryData(query) != 0) return default;
        // Utilization is a rate: the first collection only primes it.
        if (!pdhPrimed) { pdhPrimed = true; return default; }
        double? load = engines == 0 ? null : Math.Clamp(Values(engines, sum: true) / 100, 0, 1);
        double vram = adapterMemory == 0 ? 0 : Values(adapterMemory, sum: false);
        return (load, vram > 0 ? (ulong)vram : null, null, null);
    }

    private static double Values(nint counter, bool sum)
    {
        const uint format = 0x200 | 0x8000; // PDH_FMT_DOUBLE | PDH_FMT_NOCAP100
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, format, ref size, out uint count, 0) != 0x800007D2 || size == 0) return 0;
        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, format, ref size, out count, buffer) != 0) return 0;
            double result = 0;
            for (int i = 0; i < count; i++)
            {
                // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, then { CStatus, padding, double }.
                nint item = buffer + i * 24;
                if (Marshal.ReadInt32(item, 8) is not (0 or 1)) continue;
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                result = sum ? result + value : Math.Max(result, value);
            }
            return result;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (nvml) { nvmlShutdown(); nvml = false; }
        if (query != 0) { PdhCloseQuery(query); query = 0; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct Memory { public ulong Total, Free, Used; }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(nint device, out Utilization utilization);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(nint device, out Memory memory);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(nint device, int sensor, out uint temperature);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, nint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint items);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
}

/// <summary>A system-wide shortcut registered with RegisterHotKey.</summary>
internal sealed class GlobalHotkey : IDisposable
{
    private readonly HwndSource source;
    private readonly Action invoke;
    internal bool Installed { get; }

    internal GlobalHotkey(string name, uint modifiers, uint key, Action invoke)
    {
        this.invoke = invoke;
        source = new HwndSource(new HwndSourceParameters(name) { ParentWindow = (nint)(-3) });
        source.AddHook(Receive);
        Installed = RegisterHotKey(source.Handle, 1, modifiers | 0x4000, key);
    }

    private nint Receive(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == 1)
        {
            handled = true;
            invoke();
        }
        return 0;
    }

    public void Dispose()
    {
        if (Installed) UnregisterHotKey(source.Handle, 1);
        source.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}
