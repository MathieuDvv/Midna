using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace Midna;

/// <summary>Briefly reads tiny frames without taking exclusive control of a capture card.</summary>
internal sealed class CaptureSignalMonitor : IDisposable
{
    private enum Signal { Unknown, Missing, Present }
    private const int Width = 96, Height = 54;
    private readonly DispatcherTimer timer;
    private readonly Dictionary<string, Device> devices = new(StringComparer.OrdinalIgnoreCase);
    internal event Action? Changed;

    private sealed class Device(string id)
    {
        internal string Id { get; } = id;
        internal CancellationTokenSource? Cancellation { get; set; }
        internal Task? Probe { get; set; }
        internal long ResumeAt { get; set; }
        internal bool Live { get; set; }
        internal int Misses { get; set; }
    }

    internal CaptureSignalMonitor(Dispatcher dispatcher)
    {
        timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) => ProbeDevices();
    }

    internal void Configure(IEnumerable<string> sourceIds)
    {
        var ids = sourceIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in devices.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            devices[id].Cancellation?.Cancel();
            devices.Remove(id);
        }
        foreach (string id in ids)
            if (!devices.ContainsKey(id)) devices.Add(id, new Device(id));
        if (devices.Count == 0) timer.Stop();
        else if (!timer.IsEnabled)
        {
            timer.Start();
            ProbeDevices();
        }
    }

    internal bool IsLive(string id) => devices.TryGetValue(id, out var device) && device.Live;

    internal Task ReleaseForViewer(string id)
    {
        if (!devices.TryGetValue(id, out var device)) return Task.CompletedTask;
        device.ResumeAt = Environment.TickCount64 + 3500;
        device.Cancellation?.Cancel();
        return device.Probe ?? Task.CompletedTask;
    }

    private void ProbeDevices()
    {
        long now = Environment.TickCount64;
        foreach (var device in devices.Values)
        {
            if (device.Probe is { IsCompleted: false } || device.ResumeAt > now) continue;
            device.Probe = Probe(device);
        }
    }

    private async Task Probe(Device device)
    {
        using var request = new CancellationTokenSource();
        device.Cancellation = request;
        Signal signal;
        try { signal = await Task.Run(() => Sample(device.Id, request.Token)); }
        finally { device.Cancellation = null; }
        if (request.IsCancellationRequested || !devices.TryGetValue(device.Id, out var current) || current != device) return;
        device.Misses = signal == Signal.Present ? 0 : device.Misses + 1;
        // Keep the shortcut through short handshakes or a missed probe while another app uses the device.
        bool live = signal == Signal.Present || device.Live && device.Misses < (signal == Signal.Unknown ? 3 : 2);
        if (device.Live == live) return;
        device.Live = live;
        Changed?.Invoke();
    }

    private static async Task<Signal> Sample(string id, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var media = new MediaCapture();
            await media.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = id,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu
            }).AsTask(deadline.Token).ConfigureAwait(false);
            var source = media.FrameSources.Values.Where(frame => frame.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderByDescending(frame => frame.Info.MediaStreamType == MediaStreamType.VideoPreview).FirstOrDefault();
            if (source is null) return Signal.Unknown;
            using var reader = await media.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8,
                new BitmapSize { Width = Width, Height = Height }).AsTask(deadline.Token).ConfigureAwait(false);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            var result = new TaskCompletionSource<Signal>(TaskCreationOptions.RunContinuationsAsynchronously);
            int seen = 0;
            reader.FrameArrived += ReadFrame;
            try
            {
                if (await reader.StartAsync().AsTask(deadline.Token).ConfigureAwait(false) != MediaFrameReaderStartStatus.Success)
                    return Signal.Unknown;
                try { return await result.Task.WaitAsync(TimeSpan.FromMilliseconds(850), deadline.Token).ConfigureAwait(false); }
                catch (TimeoutException) { return Signal.Missing; }
            }
            finally { reader.FrameArrived -= ReadFrame; }

            void ReadFrame(MediaFrameReader input, MediaFrameArrivedEventArgs args)
            {
                if (result.Task.IsCompleted || deadline.IsCancellationRequested) return;
                try
                {
                    using var reference = input.TryAcquireLatestFrame();
                    using var bitmap = reference?.VideoMediaFrame?.SoftwareBitmap;
                    if (bitmap is null || Interlocked.Increment(ref seen) < 3) return;
                    if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8 || bitmap.PixelWidth != Width || bitmap.PixelHeight != Height)
                    {
                        result.TrySetResult(Signal.Unknown);
                        return;
                    }
                    var pixels = new byte[Width * Height * 4];
                    var buffer = new Windows.Storage.Streams.Buffer((uint)pixels.Length);
                    bitmap.CopyToBuffer(buffer);
                    using var data = DataReader.FromBuffer(buffer);
                    data.ReadBytes(pixels);
                    result.TrySetResult(HasPicture(pixels) ? Signal.Present : Signal.Missing);
                }
                catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException)
                {
                    result.TrySetResult(Signal.Unknown);
                }
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            return Signal.Unknown;
        }
    }

    // Many USB cards send a flat background or a small centered message when HDMI is asleep.
    // Use detail in the picture, so a paused game can still count as a live signal.
    internal static bool HasPicture(ReadOnlySpan<byte> pixels)
    {
        if (pixels.Length < Width * Height * 4) return false;
        int topRight = (Width - 1) * 4, bottomLeft = (Height - 1) * Width * 4, bottomRight = (Width * Height - 1) * 4;
        int blue = (pixels[0] + pixels[topRight] + pixels[bottomLeft] + pixels[bottomRight]) / 4;
        int green = (pixels[1] + pixels[topRight + 1] + pixels[bottomLeft + 1] + pixels[bottomRight + 1]) / 4;
        int red = (pixels[2] + pixels[topRight + 2] + pixels[bottomLeft + 2] + pixels[bottomRight + 2]) / 4;
        int detail = 0, outside = 0;
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            int index = (y * Width + x) * 4;
            if (Math.Abs(pixels[index] - blue) < 40 && Math.Abs(pixels[index + 1] - green) < 40 &&
                Math.Abs(pixels[index + 2] - red) < 40) continue;
            detail++;
            if (x < Width * .32 || x > Width * .68 || y < Height * .35 || y > Height * .65) outside++;
            if (detail > Width * Height / 50 || outside > 6) return true;
        }
        return false;
    }

    public void Dispose() => Configure([]);
}
