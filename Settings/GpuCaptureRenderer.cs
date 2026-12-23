using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Midna.Settings;

internal sealed class GpuCaptureRenderer : ICaptureVideoRenderer
{
    private readonly CaptureRenderFeatures features;
    private readonly DispatcherQueue dispatcher;
    private readonly Action<string> status;
    private readonly Action<CaptureRenderFeatures> reportGraphics;
    private readonly ICaptureVideoRenderer fallback;
    private readonly Grid root = new();
    private readonly SwapChainPanel panel = new();
    private readonly object mailbox = new();
    private readonly AutoResetEvent frameAvailable = new(false);
    private readonly ManualResetEvent stopping = new(false);
    private Frame? pending;
    private Output? output;
    private MediaFrameReader? reader;
    private CaptureGraphicsHandle? graphics;
    private bool disposed, workerStarted, stopped;

    private sealed record Frame(SoftwareBitmap Bitmap, TimeSpan Time);
    private sealed record Output(int Width, int Height, float ScaleX, float ScaleY);

    internal GpuCaptureRenderer(CaptureRenderFeatures features, DispatcherQueue dispatcher, Action<string> status,
        Action<CaptureRenderFeatures> reportGraphics, ICaptureVideoRenderer fallback)
    {
        this.features = features;
        this.dispatcher = dispatcher;
        this.status = status;
        this.reportGraphics = reportGraphics;
        this.fallback = fallback;
        root.Children.Add(panel);
        panel.SizeChanged += (_, _) => ReadOutput();
        panel.CompositionScaleChanged += (_, _) => ReadOutput();
    }

    public FrameworkElement View => root;
    public MediaCaptureMemoryPreference MemoryPreference => MediaCaptureMemoryPreference.Cpu;

    public async Task StartAsync(MediaCapture capture, MediaFrameSource source)
    {
        try
        {
            graphics = CaptureNative.Open(panel, features);
            var input = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            if (disposed) { input.Dispose(); return; }
            reader = input;
            input.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            input.FrameArrived += ReadFrame;
            var started = await input.StartAsync();
            if (disposed) return;
            if (started != MediaFrameReaderStartStatus.Success)
                throw new InvalidOperationException($"Windows couldn’t read capture frames ({started}).");
            ReadOutput();
            var renderDevice = graphics;
            workerStarted = true;
            _ = Task.Run(() => PresentFrames(renderDevice, capture, source));
        }
        catch (Exception error) when (CanFallBack(error))
        {
            await UseFallback(capture, source, error.Message);
        }
    }

    private void ReadOutput()
    {
        float x = Math.Max(0.5f, panel.CompositionScaleX), y = Math.Max(0.5f, panel.CompositionScaleY);
        int width = (int)Math.Round(panel.ActualWidth * x), height = (int)Math.Round(panel.ActualHeight * y);
        if (width > 0 && height > 0) Volatile.Write(ref output, new(width, height, x, y));
    }

    private void ReadFrame(MediaFrameReader input, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using var reference = input.TryAcquireLatestFrame();
            if (reference?.VideoMediaFrame?.SoftwareBitmap is not { } bitmap) return;
            lock (mailbox)
            {
                if (stopped) { bitmap.Dispose(); return; }
                pending?.Bitmap.Dispose();
                pending = new(bitmap, reference.SystemRelativeTime ?? Stopwatch.GetElapsedTime(0));
                frameAvailable.Set();
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { }
    }

    private void PresentFrames(CaptureGraphicsHandle device, MediaCapture capture, MediaFrameSource source)
    {
        var waits = new WaitHandle[] { stopping, frameAvailable };
        TimeSpan? previous = null, previousInput = null;
        Output? previousOutput = null;
        int width = 0, height = 0;
        bool presented = false;
        var reported = CaptureRenderFeatures.None;
        try
        {
            bool generate = CaptureNative.Active(device).HasFlag(CaptureRenderFeatures.FrameGeneration);
            while (WaitHandle.WaitAny(waits) == 1)
            {
                Frame? frame;
                lock (mailbox) { frame = pending; pending = null; }
                if (frame is null) continue;
                using var bitmap = frame.Bitmap;
                if (Volatile.Read(ref output) is not { } area) continue;
                var elapsed = previous is { } time && width == bitmap.PixelWidth && height == bitmap.PixelHeight
                    ? frame.Time - time : TimeSpan.Zero;
                width = bitmap.PixelWidth;
                height = bitmap.PixelHeight;
                // Some cards send 30 fps content as pairs of identical frames in a 60 Hz feed.
                bool dropDuplicates = generate && previousInput is { } lastInput &&
                    (frame.Time - lastInput).TotalMilliseconds is > 0 and < 24;
                previousInput = frame.Time;
                long started = Stopwatch.GetTimestamp();
                bool uploaded;
                using (var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read))
                using (var reference = buffer.CreateReference())
                {
                    var plane = buffer.GetPlaneDescription(0);
                    uploaded = CaptureNative.Upload(device, reference, width, height, plane.Stride, plane.StartIndex, dropDuplicates);
                }
                if (!uploaded && area == previousOutput) continue;
                if (uploaded) previous = frame.Time;
                // A 60 fps source already supplies all the frames. A gap means there isn't a reliable pair to interpolate.
                if (uploaded && generate && elapsed.TotalMilliseconds is >= 27 and <= 40 && Present(device, area, generated: true) == 0)
                {
                    var delay = elapsed / 2 - Stopwatch.GetElapsedTime(started);
                    if (delay > TimeSpan.Zero && stopping.WaitOne(delay)) return;
                }
                if (stopping.WaitOne(0)) return;
                Present(device, area, generated: false);
                previousOutput = area;
                var active = CaptureNative.Active(device);
                if (active != reported)
                {
                    reported = active;
                    dispatcher.TryEnqueue(() => reportGraphics(active));
                }
                if (!presented)
                {
                    presented = true;
                    dispatcher.TryEnqueue(() => status(""));
                }
            }
        }
        catch (Exception error) when (CanFallBack(error))
        {
            dispatcher.TryEnqueue(async () => await UseFallback(capture, source, error.Message));
        }
        finally
        {
            lock (mailbox)
            {
                stopped = true;
                pending?.Bitmap.Dispose();
                pending = null;
                frameAvailable.Dispose();
                stopping.Dispose();
            }
            device.Dispose();
        }
    }

    private static int Present(CaptureGraphicsHandle device, Output area, bool generated)
    {
        int result = CaptureNative.Present(device, area.Width, area.Height, area.ScaleX, area.ScaleY, generated ? 1 : 0);
        Marshal.ThrowExceptionForHR(result);
        return result;
    }

    private async Task UseFallback(MediaCapture capture, MediaFrameSource source, string reason)
    {
        if (disposed) return;
        reportGraphics(CaptureRenderFeatures.None);
        status("Capture graphics are unavailable. " + reason);
        StopGpu();
        if (reader is { } input)
        {
            reader = null;
            input.FrameArrived -= ReadFrame;
            try { await input.StopAsync(); }
            catch (Exception error) when (error is COMException or InvalidOperationException) { }
            finally { input.Dispose(); }
        }
        if (disposed) return;
        root.Children.Clear();
        root.Children.Add(fallback.View);
        try { await fallback.StartAsync(capture, source); }
        catch (Exception error) when (CanFallBack(error)) { status("Windows couldn’t play the capture card: " + error.Message); }
    }

    private static bool CanFallBack(Exception error) => error is ExternalException or InvalidOperationException or
        ArgumentException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private void StopGpu()
    {
        lock (mailbox)
        {
            if (!stopped)
            {
                stopped = true;
                pending?.Bitmap.Dispose();
                pending = null;
                if (workerStarted) stopping.Set();
                else { stopping.Dispose(); frameAvailable.Dispose(); }
            }
        }
        if (graphics is null) return;
        CaptureNative.Detach(panel);
        if (!workerStarted) graphics.Dispose();
        graphics = null;
    }

    public void Dispose()
    {
        disposed = true;
        StopGpu();
        if (reader is { } input)
        {
            input.FrameArrived -= ReadFrame;
            input.Dispose();
            reader = null;
        }
        fallback.Dispose();
    }
}
