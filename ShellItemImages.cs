using System;
using System.Runtime.InteropServices;

namespace Midna;

internal static class ShellItemImages
{
    // The caller owns the returned bitmap and releases it with DeleteObject.
    internal static nint Icon(string item, int size)
    {
        var id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(item, 0, ref id, out var factory) < 0 || factory is null) return 0;
        try { return factory.GetImage(new(size, size), 4, out var bitmap) >= 0 ? bitmap : 0; }
        finally { Marshal.ReleaseComObject(factory); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Size(int Width, int Height);

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, uint flags, out nint bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bind, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? factory);
}
