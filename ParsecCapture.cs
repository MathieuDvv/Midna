using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;

namespace Midna;

internal static class ParsecCapture
{
    private static readonly Lazy<IDirect3DDevice> Device = new(CreateDevice);

    internal static async Task<BitmapSource?> Preview(nint window)
    {
        try
        {
            if (!GraphicsCaptureSession.IsSupported() || Native.IsIconic(window) || Native.IsCloaked(window) ||
                !Native.IsWindowVisible(window) || GetWindowDisplayAffinity(window, out uint affinity) && affinity != 0 ||
                !Native.GetClientRect(window, out var client) || !Native.TryVisibleBounds(window, out var frame)) return null;
            Native.Point clientOrigin = default;
            if (!Native.ClientToScreen(window, ref clientOrigin)) return null;

            var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem").AsInterface<ICaptureItemInterop>();
            var id = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
            Marshal.ThrowExceptionForHR(factory.CreateForWindow(window, ref id, out nint pointer));
            GraphicsCaptureItem item;
            try { item = MarshalInterface<GraphicsCaptureItem>.FromAbi(pointer); }
            finally { Marshal.Release(pointer); }
            if (item.Size.Width <= 0 || item.Size.Height <= 0) return null;
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(Device.Value, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pool.FrameArrived += (_, _) => first.TrySetResult();
            session.StartCapture();
            await first.Task.WaitAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false);
            using var captured = pool.TryGetNextFrame();
            if (captured is null) return null;
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(captured.Surface, BitmapAlphaMode.Ignore)
                .AsTask().WaitAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false);
            int width = Math.Min(bitmap.PixelWidth, captured.ContentSize.Width);
            int height = Math.Min(bitmap.PixelHeight, captured.ContentSize.Height);
            if (width < 2 || height < 2) return null;
            int left = Math.Clamp(clientOrigin.X - frame.Left, 0, width - 1);
            int top = Math.Clamp(clientOrigin.Y - frame.Top, 0, height - 1);
            int contentWidth = Math.Min(client.Width, width - left), contentHeight = Math.Min(client.Height, height - top);
            if (contentWidth < 2 || contentHeight < 2) return null;

            int stride = bitmap.PixelWidth * 4;
            var buffer = new Windows.Storage.Streams.Buffer((uint)(stride * bitmap.PixelHeight));
            bitmap.CopyToBuffer(buffer);
            using var reader = DataReader.FromBuffer(buffer);
            var pixels = new byte[buffer.Length];
            reader.ReadBytes(pixels);
            var source = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            var cropped = new CroppedBitmap(source, new Int32Rect(left, top, contentWidth, contentHeight));
            double scale = Math.Min(1, Math.Min(240.0 / contentWidth, 144.0 / contentHeight));
            var thumbnail = new TransformedBitmap(cropped, new ScaleTransform(scale, scale));
            int thumbnailStride = thumbnail.PixelWidth * 4;
            var thumbnailPixels = new byte[thumbnailStride * thumbnail.PixelHeight];
            thumbnail.CopyPixels(thumbnailPixels, thumbnailStride, 0);
            var result = BitmapSource.Create(thumbnail.PixelWidth, thumbnail.PixelHeight, 96, 96, PixelFormats.Bgr32, null,
                thumbnailPixels, thumbnailStride);
            result.Freeze();
            return result;
        }
        catch (Exception error) when (error is COMException or TimeoutException or InvalidOperationException or ArgumentException or
            UnauthorizedAccessException or NotSupportedException or TypeLoadException or OperationCanceledException or InvalidCastException)
        {
            return null;
        }
    }

    private static IDirect3DDevice CreateDevice()
    {
        try { return CreateDevice(1); } // Hardware
        catch (COMException) { return CreateDevice(5); } // WARP
    }

    private static IDirect3DDevice CreateDevice(int driver)
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, driver, 0, 0x20, 0, 0, 7, out nint device, 0, 0));
        try
        {
            var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref dxgiId, out nint dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out nint inspectable));
                try { return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
                finally { Marshal.Release(inspectable); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally { Marshal.Release(device); }
    }

    [ComImport, Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(nint window, ref Guid iid, out nint result);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, nint featureLevels,
        uint featureLevelCount, uint sdkVersion, out nint device, nint selectedFeatureLevel, nint context);
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint device, out nint result);
    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
}
