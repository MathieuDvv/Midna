using System;
using System.Collections.Generic;
using System.Linq;

namespace Midna;

/// <summary>Requests the normal DWM rounding on desktop windows and restores any preference Midna changed.</summary>
internal sealed class WindowCorners : IDisposable
{
    private readonly Dictionary<nint, (uint Process, uint Thread, int? Original)> seen = [];

    internal void Update(IReadOnlyList<DesktopWindow> windows)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        foreach (nint handle in seen.Keys.Where(handle => !Native.IsWindow(handle)).ToArray()) seen.Remove(handle);
        foreach (var window in windows)
        {
            if (window.AppKey == StreamViewer.Key) continue;
            nint handle = window.Handle;
            uint thread = Native.GetWindowThreadProcessId(handle, out uint process);
            if (thread == 0 || seen.TryGetValue(handle, out var previous) && previous.Process == process && previous.Thread == thread) continue;
            int? restore = null;
            if (Native.TryGetCornerPreference(handle, out int original) && original != Native.RoundedCorners &&
                Native.SetCornerPreference(handle, Native.RoundedCorners)) restore = original;
            seen[handle] = (process, thread, restore);
        }
    }

    public void Dispose()
    {
        foreach (var (handle, window) in seen)
        {
            if (window.Original is not int original) continue;
            uint thread = Native.GetWindowThreadProcessId(handle, out uint process);
            if (thread == window.Thread && process == window.Process && Native.TryGetCornerPreference(handle, out int current) &&
                current == Native.RoundedCorners) Native.SetCornerPreference(handle, original);
        }
        seen.Clear();
    }
}
