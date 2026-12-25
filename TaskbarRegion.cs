using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Midna;

internal static class TaskbarRegion
{
    private const string OwnerProperty = "WinOS.TaskbarClipOwner";
    private const string LayerOwnerProperty = "WinOS.TaskbarLayerOwner";
    private const int ExtendedStyle = -20;
    private const int Layered = 0x00080000;
    private const uint Alpha = 0x00000002;
    private static readonly HashSet<nint> Hidden = [];
    private static readonly Dictionary<nint, nint> OriginalRegions = [];
    private static bool guardStarted;

    [MethodImpl(MethodImplOptions.Synchronized)]
    internal static bool Hide(nint taskbar)
    {
        ReclaimTaskbar(taskbar);
        if (!Clip(taskbar, default, replaceNativeRegion: true)) return false;
        Hidden.Add(taskbar);
        MakeTransparent(taskbar);
        return true;
    }

    internal static bool IsTaskbarHidden(nint taskbar) => IsBlank(taskbar) &&
        (GetProp(taskbar, LayerOwnerProperty) != Environment.ProcessId || IsTransparent(taskbar));

    // Explorer can replace the region during a notification reveal. Keep an independent
    // opacity mask without hiding the HWND that Midna uses for tray automation.
    private static void MakeTransparent(nint taskbar)
    {
        int style = Native.WindowStyle(taskbar);
        nint owner = GetProp(taskbar, LayerOwnerProperty);
        if (owner == 0)
        {
            // Leave layering owned by Explorer or another app in place.
            if ((style & Layered) != 0 || !SetProp(taskbar, LayerOwnerProperty, Environment.ProcessId)) return;
        }
        else if (owner != Environment.ProcessId) return;

        if ((style & Layered) == 0) Native.SetWindowLong(taskbar, ExtendedStyle, style | Layered);
        if (!IsTransparent(taskbar) && !SetLayeredWindowAttributes(taskbar, 0, 0, Alpha))
            RestoreOpacity(taskbar, Environment.ProcessId);
    }

    private static bool IsTransparent(nint taskbar) =>
        GetLayeredWindowAttributes(taskbar, out _, out byte opacity, out uint flags) && (flags & Alpha) != 0 && opacity == 0;

    private static void RestoreOpacity(nint taskbar, int owner)
    {
        if (GetProp(taskbar, LayerOwnerProperty) != owner) return;
        int style = Native.WindowStyle(taskbar);
        if ((style & Layered) != 0)
        {
            Native.SetWindowLong(taskbar, ExtendedStyle, style & ~Layered);
            if ((Native.WindowStyle(taskbar) & Layered) != 0) return;
            RedrawWindow(taskbar, 0, 0, 0x0485); // Invalidate, erase and redraw the frame and children.
        }
        RemoveProp(taskbar, LayerOwnerProperty);
    }

    // Explorer can rebuild a taskbar's region without clearing this property. Recover a dead
    // shell's marker and keep any non-empty region that Explorer has already put back.
    private static void ReclaimTaskbar(nint taskbar)
    {
        long owner = GetProp(taskbar, OwnerProperty).ToInt64();
        if (owner <= 0 || owner > int.MaxValue || owner == Environment.ProcessId) return;
        try
        {
            using var process = Process.GetProcessById((int)owner);
            if (!process.HasExited && process.ProcessName is "Midna" or "WinOS" or "dotnet") return;
        }
        catch (ArgumentException) { }
        catch (System.ComponentModel.Win32Exception) { return; }
        if (GetProp(taskbar, OwnerProperty).ToInt64() != owner) return;
        RestoreOpacity(taskbar, (int)owner);
        if (RegionType(taskbar) != 1 || SetWindowRgn(taskbar, 0, true) != 0)
            RemoveProp(taskbar, OwnerProperty);
    }

    internal static IEnumerable<nint> Taskbars()
    {
        foreach (string name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            for (nint window = 0; (window = Native.FindWindowEx(0, window, name, null)) != 0;)
                yield return window;
    }

    internal static void RecoverTaskbars()
    {
        foreach (nint taskbar in Taskbars()) ReclaimTaskbar(taskbar);
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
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

    [MethodImpl(MethodImplOptions.Synchronized)]
    internal static void Release(nint window) => Restore(window, Environment.ProcessId);

    internal static bool IsBlank(nint window) => GetProp(window, OwnerProperty) == Environment.ProcessId && RegionType(window) == 1;

    [MethodImpl(MethodImplOptions.Synchronized)]
    internal static void RestoreAll()
    {
        foreach (var taskbar in Hidden)
        {
            RestoreOpacity(taskbar, Environment.ProcessId);
            Restore(taskbar, Environment.ProcessId);
        }
        Hidden.Clear();
    }

    internal static int Guard(int owner)
    {
        try { using var process = Process.GetProcessById(owner); process.WaitForExit(); }
        catch (ArgumentException) { }
        foreach (nint taskbar in Taskbars())
        {
            RestoreOpacity(taskbar, owner);
            // The guard has no copy of Explorer's previous HRGN. If Explorer has already
            // restored a drawable region, keep it and clear just the ownership marker.
            if (GetProp(taskbar, OwnerProperty) != owner) continue;
            if (RegionType(taskbar) == 1) Restore(taskbar, owner);
            else RemoveProp(taskbar, OwnerProperty);
        }
        Native.EnumWindows((window, _) =>
        {
            if (GetProp(window, OwnerProperty) == owner) Restore(window, owner);
            return true;
        }, 0);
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
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte opacity, uint flags);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(nint hwnd, out uint colorKey, out byte opacity, out uint flags);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(nint hwnd, nint rect, nint region, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint hwnd, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint hwnd, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint hwnd, string name);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
