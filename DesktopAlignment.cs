using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Midna;

/// <summary>Moves a surface in physical screen pixels and displays guides for snapped center axes.</summary>
internal sealed class DesktopAlignment : IDisposable
{
    internal record struct Point(int X, int Y);
    internal record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
        internal int CenterX => Left + Width / 2;
        internal int CenterY => Top + Height / 2;
        internal Rect At(Point point) => new(point.X, point.Y, point.X + Width, point.Y + Height);
        internal bool Intersects(Rect other) =>
            Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Rect Bounds, Work;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string? Device;
    }

    private const string GuideClass = "Midna.DesktopAlignmentGuide";
    private static readonly WindowProcedure GuideProcedure = DefWindowProc;
    private static readonly Lazy<nint> GuideInstance = new(RegisterGuideClass);
    private readonly nint[] lines = new nint[4];
    private nint monitor;
    private int? alignedX, alignedY;

    internal static (Rect Bounds, Rect Work, int Dpi, string? Device) DisplayAt(Point pointer) =>
        ReadDisplay(MonitorFromPoint(pointer, 2));

    private static (Rect Bounds, Rect Work, int Dpi, string? Device) ReadDisplay(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(handle, ref info);
        int dpi = GetDpiForMonitor(handle, 0, out int x, out _) == 0 ? x : 96;
        return (info.Bounds, info.Work, dpi, info.Device);
    }

    internal Point Snap(Point pointer, Rect proposed, IEnumerable<Rect>? peers = null)
    {
        nint targetMonitor = MonitorFromPoint(pointer, 2);
        if (monitor != targetMonitor)
        {
            monitor = targetMonitor;
            alignedX = alignedY = null;
        }

        var (screen, _, dpi, _) = ReadDisplay(monitor);
        int threshold = Math.Max(1, (int)Math.Round(10 * dpi / 96.0));
        var x = new List<int> { screen.CenterX };
        var y = new List<int> { screen.CenterY };
        if (peers is not null)
        {
            foreach (var peer in peers)
            {
                if (!screen.Intersects(peer)) continue;
                x.Add(peer.CenterX);
                y.Add(peer.CenterY);
            }
        }

        alignedX = Closest(proposed.CenterX, alignedX, threshold, x);
        alignedY = Closest(proposed.CenterY, alignedY, threshold, y);
        var point = new Point(alignedX is int centerX ? centerX - proposed.Width / 2 : proposed.Left,
            alignedY is int centerY ? centerY - proposed.Height / 2 : proposed.Top);
        var snapped = proposed.At(point);
        int thickness = Math.Max(1, (int)Math.Round(1.5 * dpi / 96.0));
        int gap = Math.Max(1, (int)Math.Round(6 * dpi / 96.0));
        Draw(0, alignedX is int vx ? new(vx, screen.Top, vx + thickness, Math.Min(screen.Bottom, snapped.Top - gap)) : default);
        Draw(1, alignedX is int wx ? new(wx, Math.Max(screen.Top, snapped.Bottom + gap), wx + thickness, screen.Bottom) : default);
        Draw(2, alignedY is int hy ? new(screen.Left, hy, Math.Min(screen.Right, snapped.Left - gap), hy + thickness) : default);
        Draw(3, alignedY is int iy ? new(Math.Max(screen.Left, snapped.Right + gap), iy, screen.Right, iy + thickness) : default);
        return point;
    }

    internal static int? Closest(int center, int? previous, int threshold, IReadOnlyList<int> targets)
    {
        int? best = null;
        int distance = threshold + 1;
        foreach (int target in targets)
        {
            int delta = Math.Abs(center - target);
            if (target == previous && delta <= threshold * 3 / 2) return target;
            if (delta >= distance) continue;
            distance = delta;
            best = target;
        }
        return best;
    }

    private void Draw(int index, Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            if (lines[index] != 0) ShowWindow(lines[index], 0);
            return;
        }

        if (lines[index] == 0)
        {
            const uint layeredTool = 0x080800A8; // No activate, layered, tool window, click-through, topmost.
            const uint popup = 0x80000000;
            nint instance = GuideInstance.Value;
            if (instance == 0) return;
            lines[index] = CreateWindowEx(layeredTool, GuideClass, null, popup, 0, 0, 0, 0, 0, 0, instance, 0);
            if (lines[index] == 0) return;
            SetLayeredWindowAttributes(lines[index], 0, 215, 2);
        }
        SetWindowPos(lines[index], -1, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0050);
    }

    public void Dispose()
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i] != 0) DestroyWindow(lines[i]);
            lines[i] = 0;
        }
        monitor = 0;
        alignedX = alignedY = null;
    }

    private static nint RegisterGuideClass()
    {
        nint instance = GetModuleHandle(null);
        var window = new WindowClass
        {
            Procedure = Marshal.GetFunctionPointerForDelegate(GuideProcedure),
            Instance = instance, Background = GetSysColorBrush(13), Name = GuideClass
        };
        return RegisterClass(ref window) != 0 ? instance : 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        internal uint Style;
        internal nint Procedure;
        internal int ClassExtra, WindowExtra;
        internal nint Instance, Icon, Cursor, Background;
        internal string? MenuName;
        internal string Name;
    }

    private delegate nint WindowProcedure(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WindowClass window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint GetSysColorBrush(int index);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out int x, out int y);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint exStyle, string className,
        string? title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
}
