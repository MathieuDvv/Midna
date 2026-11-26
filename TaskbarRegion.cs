using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Midna;

internal static class TaskbarRegion
{
    private const string OwnerProperty = "WinOS.TaskbarClipOwner";
    private static readonly HashSet<nint> Hidden = [];
    private static readonly Dictionary<nint, nint> OriginalRegions = [];
    private static bool guardStarted;

    internal static bool Applied => Hidden.Count != 0;

    internal static bool Hide(nint taskbar)
    {
        if (GetProp(taskbar, OwnerProperty) == Environment.ProcessId && RegionType(taskbar) == 1) return true;
        if (!Clip(taskbar, default)) return false;
        Hidden.Add(taskbar);
        return true;
    }

    internal static bool Clip(nint window, Native.Rect bounds, bool replaceNativeRegion = false)
    {
        bool ownsRegion = GetProp(window, OwnerProperty) == Environment.ProcessId;
        if (!ownsRegion)
        {
            if (GetProp(window, OwnerProperty) != 0 || !EnsureGuard()) return false;
            var original = CreateRectRgn(0, 0, 0, 0);
            if (original == 0) return false;
            int type = GetWindowRgn(window, original);
            if (type == 0) { DeleteObject(original); original = 0; }
            if ((!replaceNativeRegion && original != 0) || !SetProp(window, OwnerProperty, Environment.ProcessId))
            {
                if (original != 0) DeleteObject(original);
                return false;
            }
            OriginalRegions[window] = original;
        }
        var region = CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        if (region != 0 && SetWindowRgn(window, region, true) != 0) return true;
        if (region != 0) DeleteObject(region);
        if (!ownsRegion) Release(window);
        return false;
    }

    internal static void Release(nint window) => Restore(window, Environment.ProcessId);

    internal static bool IsBlank(nint window) => GetProp(window, OwnerProperty) == Environment.ProcessId && RegionType(window) == 1;

    internal static void RestoreAll()
    {
        foreach (var taskbar in Hidden) Restore(taskbar, Environment.ProcessId);
        Hidden.Clear();
    }

    internal static int Guard(int owner)
    {
        try { using var process = Process.GetProcessById(owner); process.WaitForExit(); }
        catch (ArgumentException) { }
        foreach (string type in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "TopLevelWindowForOverflowXamlIsland",
            "NotifyIconOverflowWindow", "ControlCenterWindow", "Windows.UI.Core.CoreWindow" })
        {
            var window = Native.FindWindowEx(0, 0, type, null);
            for (int count = 0; window != 0 && count < 32; count++)
            {
                Restore(window, owner);
                window = Native.FindWindowEx(0, window, type, null);
            }
        }
        return 0;
    }

    private static bool EnsureGuard()
    {
        if (guardStarted) return true;
        if (Environment.ProcessPath is not { } executable) return false;
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            if (System.IO.Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--taskbar-region-guard");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var guard = Process.Start(start);
            guardStarted = guard is not null;
            return guardStarted;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static void Restore(nint taskbar, int owner)
    {
        bool recorded = OriginalRegions.Remove(taskbar, out nint original);
        if (GetProp(taskbar, OwnerProperty) != owner)
        {
            if (recorded && original != 0) DeleteObject(original);
            return;
        }
        if ((original == 0 && RegionType(taskbar) == 0) || SetWindowRgn(taskbar, original, true) != 0)
        {
            RemoveProp(taskbar, OwnerProperty);
            return;
        }
        if (recorded && original != 0) DeleteObject(original);
    }

    private static int RegionType(nint taskbar)
    {
        var probe = CreateRectRgn(0, 0, 0, 0);
        if (probe == 0) return -1;
        try { return GetWindowRgn(taskbar, probe); }
        finally { DeleteObject(probe); }
    }

    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint hwnd, nint region);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint hwnd, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint hwnd, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint hwnd, string name);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
