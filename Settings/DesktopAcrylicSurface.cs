using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Midna.Settings;

internal abstract class DesktopAcrylicSurface : Window
{
    private readonly DesktopAcrylicController acrylic = new();
    private readonly UISettings colors = new();
    private (int Left, int Top, int Right, int Bottom, int Diameter) clip;
    private (int Left, int Top, int Width, int Height)? surfaceBounds;
    private int tintOpacity;
    private bool closed;

    protected DesktopAcrylicSurface(string title, int opacity)
    {
        Title = title;
        Content = new Grid { IsHitTestVisible = false };
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        int styles = GetWindowLong(Handle, -20);
        SetWindowLong(Handle, -20, (styles | 0x08000000 | 0x80 | 0x20) & ~0x40000);
        const int frameStyles = 0x00C00000 | 0x00040000;
        SetWindowLong(Handle, -16, GetWindowLong(Handle, -16) & ~frameStyles);
        SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
        SetDwmAttribute(2, 1); // DWM should draw only the backdrop inside the clipped region.
        SetDwmAttribute(12, 1); // Keep this shell surface visible during desktop Peek.
        SetDwmAttribute(33, 1); // Clip both the backdrop and its corners with the same region.
        SetDwmAttribute(34, unchecked((int)0xFFFFFFFE));
        SetDwmAttribute(17, 1); // DWMWA_USE_HOSTBACKDROPBRUSH.
        acrylic.SetSystemBackdropConfiguration(new SystemBackdropConfiguration { IsInputActive = true });
        if (!acrylic.AddSystemBackdropTarget(WinRT.CastExtensions.As<ICompositionSupportsSystemBackdrop>(this)))
        {
            acrylic.Dispose();
            Close();
            throw new NotSupportedException("Desktop Acrylic is unavailable.");
        }
        SetOpacity(opacity);
        colors.ColorValuesChanged += ColorsChanged;
        acrylic.StateChanged += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!closed) OnMaterialChanged(); });
        Closed += (_, _) =>
        {
            closed = true;
            colors.ColorValuesChanged -= ColorsChanged;
            acrylic.Dispose();
        };
    }

    protected nint Handle { get; }
    protected bool IsAcrylicActive => acrylic.State == SystemBackdropState.Active;
    protected virtual void OnMaterialChanged() { }

    internal void SetOpacity(int value)
    {
        tintOpacity = Math.Clamp(value, 0, 100);
        UpdateMaterial();
    }

    private void ColorsChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(UpdateMaterial);

    private void UpdateMaterial()
    {
        if (closed) return;
        var accent = colors.GetColorValue(UIColorType.Accent);
        var background = colors.GetColorValue(UIColorType.Background);
        float strength = tintOpacity / 100f;
        acrylic.TintColor = accent;
        acrylic.TintOpacity = strength;
        acrylic.LuminosityOpacity = .28f;
        acrylic.FallbackColor = Color.FromArgb(255,
            (byte)(background.R + (accent.R - background.R) * strength * .22f),
            (byte)(background.G + (accent.G - background.G) * strength * .22f),
            (byte)(background.B + (accent.B - background.B) * strength * .22f));
    }

    protected bool PlaceBehind(nint anchor, int left, int top, int width, int height, int radius,
        int edgeInset = 0, bool spanAnchorWidth = false)
    {
        // Crop the edge of the native composition surface from inside its client area.
        double scale = GetDpiForWindow(anchor) / 96d;
        int inset = Math.Max(6, (int)Math.Ceiling(6 * scale));
        int surfaceLeft = left;
        int surfaceRight = left + width;
        if (spanAnchorWidth && GetWindowRect(anchor, out var anchorBounds))
        {
            // The dock HWND already reserves space for magnification. Keep the Acrylic
            // backing surface that wide and expose only the current plate through its clip.
            surfaceLeft = Math.Min(surfaceLeft, anchorBounds.Left);
            surfaceRight = Math.Max(surfaceRight, anchorBounds.Right);
        }
        var bounds = (Left: surfaceLeft - inset, Top: top - inset,
            Width: surfaceRight - surfaceLeft + inset * 2, Height: height + inset * 2);
        bool move = !spanAnchorWidth || surfaceBounds != bounds || !IsWindowVisible(Handle);
        int clipLeft = left - bounds.Left;
        var shape = (Left: clipLeft + edgeInset, Top: inset + edgeInset, Right: clipLeft + width - edgeInset,
            Bottom: inset + height - edgeInset, Diameter: Math.Max(0, radius - edgeInset) * 2);
        if (clip != shape)
        {
            nint region = CreateRoundRectRgn(shape.Left, shape.Top, shape.Right, shape.Bottom, shape.Diameter, shape.Diameter);
            if (region == 0) return false;
            if (SetWindowRgn(Handle, region, !move || !spanAnchorWidth) == 0)
            {
                DeleteObject(region);
                return false;
            }
            clip = shape;
        }
        if (!move) return true;
        if (!SetWindowPos(Handle, anchor, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0040 | 0x0010 | 0x0200))
            return false;
        surfaceBounds = bounds;
        return true;
    }

    protected void HideSurface() => ShowWindow(Handle, 0);

    private void SetDwmAttribute(int attribute, int value) => DwmSetWindowAttribute(Handle, attribute, ref value, sizeof(int));

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out WindowRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] protected static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [StructLayout(LayoutKind.Sequential)] private struct WindowRect { internal int Left, Top, Right, Bottom; }
}
