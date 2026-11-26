using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Midna;

internal sealed class WindowThumbnail : IDisposable
{
    private nint handle;
    private Size sourceSize;

    internal bool Attach(nint destination, nint source)
    {
        if (!Native.IsWindowVisible(source) || Native.IsIconic(source) || Native.IsCloaked(source) ||
            GetWindowDisplayAffinity(source, out uint affinity) && affinity != 0 ||
            DwmRegisterThumbnail(destination, source, out handle) < 0) return false;
        if (DwmQueryThumbnailSourceSize(handle, out var size) < 0 || size.X <= 0 || size.Y <= 0)
        {
            Dispose();
            return false;
        }
        sourceSize = new Size(size.X, size.Y);
        return true;
    }

    internal static Native.Rect? Bounds(FrameworkElement area)
    {
        if (PresentationSource.FromVisual(area) is not HwndSource host || area.ActualWidth <= 0 || area.ActualHeight <= 0) return null;
        Native.Point origin = default;
        if (!ClientToScreen(host.Handle, ref origin)) return null;
        var start = area.PointToScreen(new Point());
        var end = area.PointToScreen(new Point(area.ActualWidth, area.ActualHeight));
        return new((int)Math.Round(start.X) - origin.X, (int)Math.Round(start.Y) - origin.Y,
            (int)Math.Round(end.X) - origin.X, (int)Math.Round(end.Y) - origin.Y);
    }

    internal bool Fit(Native.Rect bounds)
    {
        if (handle == 0 || bounds.Width <= 0 || bounds.Height <= 0) return false;
        const int gutter = 3;
        if (bounds.Width <= gutter * 2 || bounds.Height <= gutter * 2) return false;
        double scale = Math.Min((bounds.Width - gutter * 2) / sourceSize.Width, (bounds.Height - gutter * 2) / sourceSize.Height);
        int width = Math.Max(1, (int)(sourceSize.Width * scale));
        int height = Math.Max(1, (int)(sourceSize.Height * scale));
        int left = (bounds.Left + bounds.Right - width) / 2;
        int top = (bounds.Top + bounds.Bottom - height) / 2;
        var properties = new Properties
        {
            Flags = 0x01 | 0x04 | 0x08,
            Destination = new(left, top, left + width, top + height),
            Opacity = 255,
            Visible = 1
        };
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
        internal Native.Rect Destination, Source;
        internal byte Opacity;
        internal int Visible, ClientAreaOnly;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Native.Point point);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Native.Point size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
