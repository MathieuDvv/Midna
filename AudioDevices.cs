using System;
using System.Runtime.InteropServices;

namespace Midna;

/// <summary>
/// Opens Windows' audio device list. Windows hands out one shared object per process, and .NET would give every caller the same
/// wrapper for it: a feature could then receive the wrapper another one declared, or lose it while the other releases it.
/// Each caller gets a wrapper of its own here, so releasing it is safe.
/// </summary>
internal static class AudioDevices
{
    internal static object Open()
    {
        Guid enumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), unknown = new("00000000-0000-0000-C000-000000000046");
        Marshal.ThrowExceptionForHR(CoCreateInstance(ref enumerator, 0, 23, ref unknown, out nint created));
        try { return Marshal.GetUniqueObjectForIUnknown(created); }
        finally { Marshal.Release(created); }
    }

    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid type, nint outer, uint context, ref Guid id, out nint created);
}
