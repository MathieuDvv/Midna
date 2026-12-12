using System;
using System.Runtime.InteropServices;

namespace Midna;

internal sealed partial class WindowThumbnail : IDisposable
{
    private nint handle;
    private Point sourceSize;

    internal bool Attach(nint destination, nint source)
    {
        if (!IsWindowVisible(source) || IsIconic(source) ||
            DwmGetWindowAttribute(source, 14, out int cloaked, sizeof(int)) >= 0 && cloaked != 0 ||
            GetWindowDisplayAffinity(source, out uint affinity) && affinity != 0 ||
            DwmRegisterThumbnail(destination, source, out handle) < 0) return false;
        if (DwmQueryThumbnailSourceSize(handle, out var size) < 0 || size.X <= 0 || size.Y <= 0)
        {
            Dispose();
            return false;
        }
        sourceSize = size;
        return true;
    }

    internal bool Fit(int x, int y, int w, int h, byte opacity = 255)
    {
        if (handle == 0 || w <= 0 || h <= 0) return false;
        const int gutter = 3;
        if (w <= gutter * 2 || h <= gutter * 2) return false;
        double scale = Math.Min((double)(w - gutter * 2) / sourceSize.X, (double)(h - gutter * 2) / sourceSize.Y);
        int width = Math.Max(1, (int)(sourceSize.X * scale));
        int height = Math.Max(1, (int)(sourceSize.Y * scale));
        int left = x + (w - width) / 2;
        int top = y + (h - height) / 2;
        var properties = new Properties
        {
            Flags = 0x01 | 0x04 | 0x08,
            Destination = new(left, top, left + width, top + height),
            Opacity = opacity,
            Visible = 1
        };
        return DwmUpdateThumbnailProperties(handle, ref properties) >= 0;
    }

    /// <summary>Changes only the thumbnail's opacity, for fading it into a placed card.</summary>
    internal bool SetOpacity(byte opacity)
    {
        if (handle == 0) return false;
        var properties = new Properties { Flags = 0x04, Opacity = opacity };
        return DwmUpdateThumbnailProperties(handle, ref properties) >= 0;
    }

    public void Dispose()
    {
        if (handle == 0) return;
        DwmUnregisterThumbnail(handle);
        handle = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Properties
    {
        internal uint Flags;
        internal Rect Destination, Source;
        internal byte Opacity;
        internal int Visible, ClientAreaOnly;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Point(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Rect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Point size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
