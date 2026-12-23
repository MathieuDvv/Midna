using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Midna.Settings;

internal sealed class CaptureGraphicsHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private CaptureGraphicsHandle() : base(true) { }
    protected override bool ReleaseHandle() { CaptureNative.Destroy(handle); return true; }
}

internal static class CaptureNative
{
    private const string Library = "MidnaCapture.dll";

    internal static CaptureRenderFeatures Probe()
    {
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, Library))) return CaptureRenderFeatures.None;
        try { return Capabilities(); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return CaptureRenderFeatures.None;
        }
    }

    internal static CaptureGraphicsHandle Open(object panel, CaptureRenderFeatures features)
    {
        nint pointer = WinRT.MarshalInspectable<object>.FromManaged(panel);
        try
        {
            int result = Create(pointer, features, out var handle);
            if (result < 0)
            {
                handle.Dispose();
                Marshal.ThrowExceptionForHR(result);
            }
            return handle;
        }
        finally { WinRT.MarshalInspectable<object>.DisposeAbi(pointer); }
    }

    internal static void Detach(object panel)
    {
        nint pointer = WinRT.MarshalInspectable<object>.FromManaged(panel);
        try { DetachPanel(pointer); }
        finally { WinRT.MarshalInspectable<object>.DisposeAbi(pointer); }
    }

    internal static bool Upload(CaptureGraphicsHandle handle, object buffer, int width, int height, int stride, int offset, bool dropDuplicates)
    {
        nint pointer = WinRT.MarshalInspectable<object>.FromManaged(buffer);
        try
        {
            int result = UploadBuffer(handle, pointer, width, height, stride, offset, dropDuplicates ? 1 : 0);
            Marshal.ThrowExceptionForHR(result);
            return result == 0;
        }
        finally { WinRT.MarshalInspectable<object>.DisposeAbi(pointer); }
    }

    [DllImport(Library, EntryPoint = "MidnaCaptureCapabilities", ExactSpelling = true)]
    private static extern CaptureRenderFeatures Capabilities();
    [DllImport(Library, EntryPoint = "MidnaCaptureCreate", ExactSpelling = true)]
    private static extern int Create(nint panel, CaptureRenderFeatures features, out CaptureGraphicsHandle handle);
    [DllImport(Library, EntryPoint = "MidnaCaptureDetach", ExactSpelling = true)]
    private static extern int DetachPanel(nint panel);
    [DllImport(Library, EntryPoint = "MidnaCaptureUpload", ExactSpelling = true)]
    private static extern int UploadBuffer(CaptureGraphicsHandle handle, nint buffer, int width, int height, int stride, int offset, int dropDuplicates);
    [DllImport(Library, EntryPoint = "MidnaCapturePresent", ExactSpelling = true)]
    internal static extern int Present(CaptureGraphicsHandle handle, int width, int height, float scaleX, float scaleY, int generated);
    [DllImport(Library, EntryPoint = "MidnaCaptureActive", ExactSpelling = true)]
    internal static extern CaptureRenderFeatures Active(CaptureGraphicsHandle handle);
    [DllImport(Library, EntryPoint = "MidnaCaptureDestroy", ExactSpelling = true)]
    internal static extern void Destroy(nint handle);
}
