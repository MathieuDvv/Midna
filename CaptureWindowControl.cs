using System;
using System.Runtime.InteropServices;

namespace Midna;

[Flags]
internal enum CaptureRenderFeatures { None = 0, Fsr = 1, Reflex = 2, FrameGeneration = 4 }

/// <summary>Shares capture viewer controls and presentation state between Midna's processes.</summary>
internal static class CaptureWindowControl
{
    private const string VolumeProperty = "Midna.CaptureVolume";
    private const string FullscreenProperty = "Midna.CaptureFullscreen";
    private const string GraphicsProperty = "Midna.CaptureGraphics";
    internal static readonly uint SetVolumeMessage = RegisterWindowMessage("Midna.Capture.SetVolume");
    internal static readonly uint ToggleFullscreenMessage = RegisterWindowMessage("Midna.Capture.ToggleFullscreen");

    internal static int? ReadVolume(nint window)
    {
        nint value = GetProp(window, VolumeProperty);
        // A missing property means audio is unavailable. Encode mute as 1.
        return value is >= 1 and <= 101 ? (int)value - 1 : null;
    }

    internal static void PublishVolume(nint window, int volume) => SetProp(window, VolumeProperty, volume + 1);
    internal static void ClearVolume(nint window) => RemoveProp(window, VolumeProperty);

    internal static CaptureRenderFeatures Graphics(nint window) => (CaptureRenderFeatures)(int)GetProp(window, GraphicsProperty);

    internal static void SetGraphics(nint window, CaptureRenderFeatures features)
    {
        if (features == CaptureRenderFeatures.None) RemoveProp(window, GraphicsProperty);
        else SetProp(window, GraphicsProperty, (nint)(int)features);
    }

    internal static bool IsFullscreen(nint window) => window != 0 && GetProp(window, FullscreenProperty) != 0;
    internal static void SetFullscreen(nint window, bool fullscreen)
    {
        if (fullscreen) SetProp(window, FullscreenProperty, 1);
        else RemoveProp(window, FullscreenProperty);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint window, string name);
}
