using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace Midna;

internal sealed record PerformanceReading(double? Cpu, double? Memory, double? Disk, ulong MemoryUsed, ulong MemoryTotal, string Drive)
{
    internal double? Value(PerformanceMetric metric) => metric switch
    {
        PerformanceMetric.Memory => Memory, PerformanceMetric.Disk => Disk, _ => Cpu
    };
}

internal sealed class PerformanceSampler
{
    private (ulong Idle, ulong Total, long Tick)? previous;

    internal PerformanceReading Read(string? selectedDrive)
    {
        double? cpu = ReadCpu(), memory = null, disk = null;
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        ulong used = 0, capacity = 0;
        if (GlobalMemoryStatusEx(ref status) && status.PhysicalTotal > 0 && status.PhysicalAvailable <= status.PhysicalTotal)
        {
            capacity = status.PhysicalTotal;
            used = capacity - status.PhysicalAvailable;
            memory = (double)used / capacity;
        }
        string name = WidgetDrives.Selection(selectedDrive);
        var drive = WidgetDrives.Fixed().FirstOrDefault(drive => string.Equals(WidgetDrives.Display(drive.Name), name, StringComparison.OrdinalIgnoreCase));
        if (drive is not null && WidgetDrives.Space(drive) is { } space)
            disk = 1 - (double)space.Free / space.Capacity;
        return new PerformanceReading(cpu, memory, disk, used, capacity, name);
    }

    internal void Prime() => ReadCpu();

    /// <summary>Processor load and physical memory, without the drive scan <see cref="Read"/> makes.</summary>
    internal (double? Cpu, ulong Used, ulong Total) ReadLoad()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        bool memory = GlobalMemoryStatusEx(ref status) && status.PhysicalAvailable <= status.PhysicalTotal;
        return (ReadCpu(), memory ? status.PhysicalTotal - status.PhysicalAvailable : 0, memory ? status.PhysicalTotal : 0);
    }

    private double? ReadCpu()
    {
        if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user)) return null;
        ulong total = kernel + user;
        long tick = Environment.TickCount64;
        double? result = previous is { } old && tick - old.Tick < 10_000 && total > old.Total && idle >= old.Idle
            ? Math.Clamp(1 - (double)(idle - old.Idle) / (total - old.Total), 0, 1) : null;
        previous = (idle, total, tick);
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong PhysicalTotal, PhysicalAvailable, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
