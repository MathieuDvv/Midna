using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Midna.Settings;

internal sealed class LauncherIcons
{
    private readonly Dictionary<string, Task<ImageSource?>> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim workers = new(3, 3);

    internal async Task SetIcon(LauncherResult item)
    {
        if (item.IconRequested || (item.Kind is not LauncherKind.App && !item.IsFile)) return;
        item.IconRequested = true;
        if (!cache.TryGetValue(item.Target, out var pending))
        {
            if (cache.Count >= 256) cache.Clear();
            cache[item.Target] = pending = Load(item.Target);
        }
        item.SetIcon(await pending);
    }

    private async Task<ImageSource?> Load(string path)
    {
        await workers.WaitAsync();
        try
        {
            if (await Task.Run(() => Read(path)) is not { } icon) return null;
            var image = new WriteableBitmap(icon.Width, icon.Height);
            using var buffer = image.PixelBuffer.AsStream();
            buffer.Write(icon.Bytes);
            image.Invalidate();
            return image;
        }
        catch (Exception error) when (error is COMException or ArgumentException or InvalidOperationException) { return null; }
        finally { workers.Release(); }
    }

    private static Pixels? Read(string path)
    {
        nint bitmap = ShellItemImages.Icon(path, 48);
        if (bitmap == 0) return null;
        nint dc = GetDC(0);
        try
        {
            if (dc == 0 || GetObject(bitmap, Marshal.SizeOf<Bitmap>(), out var native) == 0 ||
                native.Width is <= 0 or > 256 || native.Height is <= 0 or > 256) return null;
            var header = new BitmapHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = native.Width, Height = -native.Height,
                Planes = 1, BitCount = 32
            };
            var bytes = new byte[native.Width * native.Height * 4];
            if (GetDIBits(dc, bitmap, 0, (uint)native.Height, bytes, ref header, 0) != native.Height) return null;
            for (int offset = 3; offset < bytes.Length; offset += 4)
                if (bytes[offset] != 0) return new(native.Width, native.Height, bytes);
            return null;
        }
        finally
        {
            if (dc != 0) ReleaseDC(0, dc);
            DeleteObject(bitmap);
        }
    }

    private sealed record Pixels(int Width, int Height, byte[] Bytes);

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        internal int Type, Width, Height, WidthBytes;
        internal ushort Planes, BitCount;
        internal nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, SizeImage;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(nint handle, int size, out Bitmap bitmap);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapHeader header, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
