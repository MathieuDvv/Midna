using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Devices.Enumeration;
using Windows.Graphics;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.Render;
using Windows.System;

namespace Midna.Settings;

/// <summary>
/// Shows a capture card (a console plugged into an HDMI capture dongle) in a borderless window. The Midna shell
/// recognises it by <see cref="ViewerProperty"/> and provides floating window controls.
/// </summary>
internal sealed class CaptureViewerWindow : Window
{
    private const string ViewerProperty = "Midna.StreamViewer";
    private const string ContainerProperty = "System.Devices.ContainerId";
    private readonly string deviceId;
    private readonly nint hwnd;
    private readonly ICaptureVideoRenderer renderer;
    private RectInt32 windowedBounds;
    private readonly TextBlock status = new()
    {
        Foreground = new SolidColorBrush(Colors.White), FontSize = 15, Opacity = .8, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32)
    };
    private MediaCapture? capture;
    private AudioGraph? audio;
    private AudioDeviceInputNode? sound;
    private readonly WindowProcedure controlProcedure;
    private readonly bool hasAudioControl;
    private int volume = 100;
    private int lastAudibleVolume = 100;
    private bool closed;

    internal CaptureViewerWindow(string deviceId, string name, string settingsFile)
    {
        this.deviceId = deviceId;
        Title = name;
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SetProp(hwnd, ViewerProperty, 1);
        ApplyWindowedFrame();
        controlProcedure = HandleControlMessage;
        bool hasControls = SetWindowSubclass(hwnd, controlProcedure, 1, 0);
        hasAudioControl = hasControls && CaptureWindowControl.SetVolumeMessage != 0;
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Midna.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        var root = new Grid
        {
            Background = new SolidColorBrush(Colors.Black),
            KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden
        };
        renderer = CaptureRendering.Create(settingsFile, DispatcherQueue, ShowStatus, features =>
        {
            if (!closed) CaptureWindowControl.SetGraphics(hwnd, features);
        });
        root.Children.Add(renderer.View);
        root.Children.Add(status);
        var mute = new KeyboardAccelerator { Key = VirtualKey.M };
        mute.Invoked += (_, args) => { args.Handled = true; ToggleMute(); };
        root.KeyboardAccelerators.Add(mute);
        var exitFullscreen = new KeyboardAccelerator { Key = VirtualKey.Escape };
        exitFullscreen.Invoked += (_, args) =>
        {
            if (AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen) return;
            args.Handled = true;
            ToggleFullscreen();
        };
        root.KeyboardAccelerators.Add(exitFullscreen);
        Content = root;
        Place();
        Closed += (_, _) =>
        {
            closed = true;
            Stop();
            Application.Current.Exit();
        };
        ShowStatus("Connecting to " + name + "…");
        Activate();
        _ = Start();
    }

    private void ApplyWindowedFrame()
    {
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        AppWindow.SetPresenter(presenter);
        // Keep the viewer in the dock and task switcher even without a native frame.
        SetWindowLongPtr(hwnd, -20, GetWindowLongPtr(hwnd, -20) | 0x00040000);
        WindowFrame.Remove(hwnd);
        WindowFrame.SetAttribute(hwnd, 33, 1); // DWMWCP_DONOTROUND.
    }

    private void ToggleFullscreen()
    {
        if (closed) return;
        try
        {
            if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                ApplyWindowedFrame();
                if (DisplayArea.GetFromRect(windowedBounds, DisplayAreaFallback.None) is null) Place();
                else AppWindow.MoveAndResize(windowedBounds);
            }
            else
            {
                windowedBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
                // Windows can report the transition before SetPresenter returns.
                CaptureWindowControl.SetFullscreen(hwnd, true);
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            ShowStatus("Midna couldn’t change the capture viewer’s fullscreen mode.");
        }
        CaptureWindowControl.SetFullscreen(hwnd, AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen);
    }

    /// <summary>Opens at 1280 × 720 on the display under the pointer, like a fresh Parsec stream.</summary>
    private void Place()
    {
        GetCursorPos(out var pointer);
        var display = DisplayArea.GetFromPoint(new PointInt32(pointer.X, pointer.Y), DisplayAreaFallback.Nearest);
        var work = display.WorkArea;
        double scale = Math.Max(96, GetDpiForWindow(hwnd)) / 96.0;
        int width = Math.Min(work.Width * 9 / 10, (int)Math.Round(1280 * scale));
        int height = Math.Min(work.Height * 9 / 10, width * 9 / 16);
        width = Math.Min(width, height * 16 / 9);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
    }

    private async Task Start()
    {
        try
        {
            bool exclusive = true;
            var media = new MediaCapture();
            capture = media;
            var settings = new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = renderer.MemoryPreference,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl
            };
            try { await media.InitializeAsync(settings); }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException && error.HResult != unchecked((int)0x80070005))
            {
                // Another app (OBS, Discord) already controls the card: watch it without changing its format.
                media.Dispose();
                media = new MediaCapture();
                capture = media;
                settings.SharingMode = MediaCaptureSharingMode.SharedReadOnly;
                exclusive = false;
                await media.InitializeAsync(settings);
            }
            if (closed) return;
            media.Failed += (_, args) => DispatcherQueue.TryEnqueue(() => ShowStatus("The capture card stopped: " + args.Message));
            var source = media.FrameSources.Values
                .Where(candidate => candidate.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderByDescending(candidate => candidate.Info.MediaStreamType == MediaStreamType.VideoPreview)
                .FirstOrDefault();
            if (source is null)
            {
                ShowStatus("This capture card doesn’t offer a video stream.");
                return;
            }
            if (exclusive && BestFormat(source) is { } format)
            {
                try { await source.SetFormatAsync(format); }
                catch (Exception error) when (error is COMException or InvalidOperationException) { }
            }
            if (closed) return;
            await renderer.StartAsync(media, source);
            if (closed) return;
            await StartAudio();
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070005) || error is UnauthorizedAccessException)
        {
            ShowStatus("Windows is blocking the capture card. Turn on “Let desktop apps access your camera” in " +
                "Settings › Privacy & security › Camera, then open it again.");
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
        {
            ShowStatus("Midna couldn’t open the capture card. Check that it’s plugged in and not used by another app.\n\n" + error.Message);
        }
    }

    /// <summary>Favours a smooth 60 fps picture over a higher resolution, and raw frames over MJPEG at the same size.</summary>
    private static MediaFrameFormat? BestFormat(MediaFrameSource source) => source.SupportedFormats
        .Where(format => format.VideoFormat is { Width: > 0, Height: > 0 } && format.FrameRate.Denominator > 0 && format.VideoFormat.Height <= 2160)
        .OrderByDescending(format => Rate(format) >= 50)
        .ThenByDescending(format => (long)format.VideoFormat.Width * format.VideoFormat.Height)
        .ThenByDescending(Rate)
        .ThenBy(format => format.Subtype.Equals("MJPG", StringComparison.OrdinalIgnoreCase))
        .FirstOrDefault();

    private static double Rate(MediaFrameFormat format) => (double)format.FrameRate.Numerator / format.FrameRate.Denominator;

    /// <summary>Plays the card's sound through the default output: it arrives as a microphone in the same USB device.</summary>
    private async Task StartAudio()
    {
        try
        {
            var camera = await DeviceInformation.CreateFromIdAsync(deviceId, [ContainerProperty]);
            if (camera.Properties.GetValueOrDefault(ContainerProperty) is not Guid container) return;
            var inputs = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioCaptureSelector(), [ContainerProperty]);
            var input = inputs.FirstOrDefault(device => device.Properties.GetValueOrDefault(ContainerProperty) is Guid id && id == container);
            if (input is null || closed) return;
            var created = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media)
            {
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency
            });
            if (created.Status != AudioGraphCreationStatus.Success || closed) { created.Graph?.Dispose(); return; }
            audio = created.Graph;
            var output = await audio.CreateDeviceOutputNodeAsync();
            var microphone = await audio.CreateDeviceInputNodeAsync(MediaCategory.Media, audio.EncodingProperties, input);
            if (output.Status != AudioDeviceNodeCreationStatus.Success || microphone.Status != AudioDeviceNodeCreationStatus.Success || closed) return;
            var inputNode = microphone.DeviceInputNode;
            inputNode.AddOutgoingConnection(output.DeviceOutputNode);
            audio.Start();
            sound = inputNode;
            if (hasAudioControl) CaptureWindowControl.PublishVolume(hwnd, volume);
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // Video still works without sound, for example when desktop apps can't use the microphone.
        }
    }

    private void ToggleMute()
    {
        SetVolume(volume > 0 ? 0 : lastAudibleVolume);
    }

    private void SetVolume(int level)
    {
        if (closed || sound is null || level == volume) return;
        try { sound.OutgoingGain = level / 100d; }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            CaptureWindowControl.ClearVolume(hwnd);
            return;
        }
        volume = level;
        if (level > 0) lastAudibleVolume = level;
        if (hasAudioControl) CaptureWindowControl.PublishVolume(hwnd, level);
    }

    private nint HandleControlMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message != 0 && message == CaptureWindowControl.SetVolumeMessage)
        {
            if (wParam <= 100) SetVolume((int)wParam);
            return 0;
        }
        if (message != 0 && message == CaptureWindowControl.ToggleFullscreenMessage)
        {
            ToggleFullscreen();
            return 0;
        }
        if (message == 0x0082) // WM_NCDESTROY
        {
            CaptureWindowControl.ClearVolume(window);
            CaptureWindowControl.SetGraphics(window, CaptureRenderFeatures.None);
            CaptureWindowControl.SetFullscreen(window, false);
            RemoveWindowSubclass(window, controlProcedure, id);
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void ShowStatus(string text)
    {
        if (closed) return;
        status.Text = text;
        status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Stop()
    {
        audio?.Stop();
        audio?.Dispose();
        audio = null;
        sound = null;
        renderer.Dispose();
        capture?.Dispose();
        capture = null;
    }

    private delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, WindowProcedure handler, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, WindowProcedure handler, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string name, nint data);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
