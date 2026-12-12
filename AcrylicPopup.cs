using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Midna;

internal static class PopupMaterial
{
    internal static void Attach(ContextMenu menu, bool toggleAnchor)
    {
        Action? stopWatching = null;
        HwndSource? menuSource = null;
        menu.Opened += (_, _) =>
        {
            menu.Background = Theme.PopupSurface;
            if (PresentationSource.FromVisual(menu) is HwndSource source)
            {
                menuSource = source;
                source.AddHook(MenuCursor);
            }
            stopWatching = PopupDismissal.Watch(menu, toggleAnchor ? menu.PlacementTarget : null, () => menu.IsOpen = false);
        };
        menu.Closed += (_, _) =>
        {
            stopWatching?.Invoke(); stopWatching = null;
            if (menuSource is { IsDisposed: false } source) source.RemoveHook(MenuCursor);
            menuSource = null;
            menu.Background = Theme.PopupSurface;
        };
    }

    private static nint MenuCursor(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0020) return 0;
        Native.ShowArrowCursor();
        handled = true;
        return 1;
    }

    internal static void Attach(ToolTip tip)
    {
        tip.Opened += (_, _) =>
        {
            tip.Foreground = Theme.Text;
            tip.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (tip.IsOpen) tip.Background = Theme.Surface;
            });
            if (Motion.Enabled)
                tip.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Motion.SurfaceMilliseconds))
                    { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
        };
        tip.Closed += (_, _) => tip.Background = Theme.Surface;
    }

    internal static void Attach(Popup popup, Border frame, bool submenu = false)
    {
        Action? stopWatching = null;
        popup.Opened += (_, _) =>
        {
            frame.Background = Theme.PopupSurface;
            stopWatching = PopupDismissal.Watch(frame, popup.PlacementTarget, submenu ? null : () => popup.IsOpen = false);
        };
        popup.Closed += (_, _) =>
        {
            stopWatching?.Invoke(); stopWatching = null;
            frame.Background = Theme.PopupSurface;
        };
    }
}
