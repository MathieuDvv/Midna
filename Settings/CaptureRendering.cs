using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Capture.Frames;
using Windows.Media.Capture;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Midna.Settings;

internal interface ICaptureVideoRenderer : IDisposable
{
    FrameworkElement View { get; }
    MediaCaptureMemoryPreference MemoryPreference { get; }
    Task StartAsync(MediaCapture capture, MediaFrameSource source);
}

internal static class CaptureRendering
{
    internal const string FsrSetting = "CaptureFsrEnabled";
    internal const string ReflexSetting = "CaptureReflexEnabled";
    internal const string FrameGenerationSetting = "CaptureFrameGenerationEnabled";
    private static readonly Lazy<CaptureRenderFeatures> Capabilities = new(CaptureNative.Probe);

    internal static CaptureRenderFeatures SupportedFeatures => Capabilities.Value;

    internal static ICaptureVideoRenderer Create(string settingsFile, DispatcherQueue dispatcher, Action<string> status,
        Action<CaptureRenderFeatures> reportGraphics)
    {
        var requested = ReadRequestedFeatures(settingsFile);
        var enabled = requested == CaptureRenderFeatures.None ? requested : requested & SupportedFeatures;
        var fallback = new MediaPlayerRenderer(dispatcher, status);
        return enabled == CaptureRenderFeatures.None ? fallback : new GpuCaptureRenderer(enabled, dispatcher, status, reportGraphics, fallback);
    }

    private static CaptureRenderFeatures ReadRequestedFeatures(string path)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            if (json.RootElement.ValueKind != JsonValueKind.Object) return CaptureRenderFeatures.None;
            bool Enabled(string key) => json.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
            var features = CaptureRenderFeatures.None;
            if (Enabled(FsrSetting)) features |= CaptureRenderFeatures.Fsr;
            if (Enabled(ReflexSetting)) features |= CaptureRenderFeatures.Reflex;
            if (Enabled(FrameGenerationSetting)) features |= CaptureRenderFeatures.FrameGeneration;
            return features;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return CaptureRenderFeatures.None;
        }
    }

    private sealed class MediaPlayerRenderer(DispatcherQueue dispatcher, Action<string> status) : ICaptureVideoRenderer
    {
        private readonly MediaPlayerElement video = new() { Stretch = Stretch.Uniform, AreTransportControlsEnabled = false };
        private MediaPlayer? player;

        public FrameworkElement View => video;
        public MediaCaptureMemoryPreference MemoryPreference => MediaCaptureMemoryPreference.Auto;

        public Task StartAsync(MediaCapture capture, MediaFrameSource source)
        {
            var playback = new MediaPlayer { RealTimePlayback = true, AutoPlay = true, IsMuted = true };
            player = playback;
            playback.MediaFailed += (_, args) =>
            {
                string message = args.ErrorMessage;
                dispatcher.TryEnqueue(() => status("Windows couldn’t play the capture card: " + message));
            };
            playback.PlaybackSession.PlaybackStateChanged += (session, _) =>
            {
                if (session.PlaybackState == MediaPlaybackState.Playing)
                    dispatcher.TryEnqueue(() => status(""));
            };
            video.SetMediaPlayer(playback);
            playback.Source = MediaSource.CreateFromMediaFrameSource(source);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if (player is null) return;
            video.SetMediaPlayer(null);
            player.Dispose();
            player = null;
        }
    }
}
