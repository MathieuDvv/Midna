using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Midna;

internal sealed partial class WindowThumbnail
{
    internal static Native.Rect? Bounds(FrameworkElement area)
    {
        if (PresentationSource.FromVisual(area) is not HwndSource host || area.ActualWidth <= 0 || area.ActualHeight <= 0) return null;
        Native.Point origin = default;
        if (!ClientToScreen(host.Handle, ref origin)) return null;
        var start = area.PointToScreen(new System.Windows.Point());
        var end = area.PointToScreen(new System.Windows.Point(area.ActualWidth, area.ActualHeight));
        return new((int)Math.Round(start.X) - origin.X, (int)Math.Round(start.Y) - origin.Y,
            (int)Math.Round(end.X) - origin.X, (int)Math.Round(end.Y) - origin.Y);
    }

    internal bool Fit(Native.Rect bounds, byte opacity = 255) => Fit(bounds.Left, bounds.Top, bounds.Width, bounds.Height, opacity);

    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Native.Point point);
}
