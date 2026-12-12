using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Midna;

/// <summary>
/// Clicking an empty part of a display's desktop picks that display for the next app window.
/// With GlazeWM, an empty workspace on that display takes focus right away so new windows tile there; the next new app
/// window that still opens elsewhere is moved onto the clicked display, by GlazeWM when it manages the window.
/// </summary>
internal sealed class DesktopDisplayTarget(Dispatcher ui, DesktopApps apps, GlazeLayout glaze, Func<bool> allowed) : IDisposable
{
    private const uint ForegroundEvent = 0x0003, ShowEvent = 0x8002;
    // Long enough for a slow app to open its first window, short enough that a stray window later is left alone.
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private DesktopClickHook? clicks;
    private DispatcherTimer? expiry;
    private WinEventProc? callback;
    private nint foregroundHook, showHook;
    private HashSet<nint> existing = [];
    private nint target;
    private int generation;

    internal void Enable(bool enabled)
    {
        if (enabled == (clicks is not null)) return;
        if (enabled)
            clicks = new DesktopClickHook(monitor => ui.BeginInvoke(DispatcherPriority.Input, new Action(() => Arm(monitor))));
        else
        {
            clicks!.Dispose();
            clicks = null;
            Disarm();
        }
    }

    private void Arm(nint monitor)
    {
        if (clicks is null || monitor == 0 || !allowed()) return;
        int armed = ++generation;
        target = monitor;
        // Every top-level window, hidden ones included: a tiling WM shows another workspace's windows by unhiding them.
        var handles = new HashSet<nint>();
        Native.EnumWindows((window, _) => { handles.Add(window); return true; }, 0);
        existing = handles;
        callback ??= OnEvent;
        if (foregroundHook == 0) foregroundHook = SetWinEventHook(ForegroundEvent, ForegroundEvent, 0, callback, 0, 0, 2);
        if (showHook == 0) showHook = SetWinEventHook(ShowEvent, ShowEvent, 0, callback, 0, 0, 2);
        if (expiry is null)
        {
            expiry = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = Lifetime };
            expiry.Tick += (_, _) => Disarm();
        }
        expiry.Stop();
        expiry.Start();
        if (glaze.IsRunning) _ = FocusEmptyWorkspace(monitor, armed);
    }

    private void Disarm()
    {
        target = 0;
        existing = [];
        expiry?.Stop();
        Unhook(ref foregroundHook);
        Unhook(ref showHook);
    }

    // Only an empty workspace is focused on click: focusing one with windows would pull focus off the desktop icons.
    private async Task FocusEmptyWorkspace(nint monitor, int armed)
    {
        var workspace = await glaze.ReadDisplayedWorkspace(monitor);
        if (armed != generation || target != monitor || workspace is not { Focused: false, Empty: true } shown) return;
        await glaze.FocusWorkspace(shown.Name);
    }

    private void OnEvent(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (target == 0 || window == 0 || objectId != 0 || childId != 0 || Native.GetAncestor(window, 2) != window) return;
        if (existing.Contains(window))
        {
            // Switching to an app that was already open means the click was not about opening something there.
            if (kind == ForegroundEvent && apps.Read(window) is not null) Disarm();
            return;
        }
        if (apps.Read(window) is null) return;
        var monitor = target;
        Disarm();
        _ = MoveTo(window, monitor);
    }

    private async Task MoveTo(nint window, nint monitor)
    {
        if (Native.MonitorFromWindow(window, 2) == monitor) return;
        if (glaze.IsRunning)
        {
            // GlazeWM may not have adopted a window that has only just appeared.
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (await glaze.MoveWindowToDisplay(window, monitor) || !Native.IsWindowVisible(window)) return;
                await Task.Delay(150);
                if (Native.MonitorFromWindow(window, 2) == monitor) return;
            }
        }
        MoveNatively(window, monitor);
    }

    /// <summary>Centres the window in the display's work area, keeping its size where it fits and maximizing it again there.</summary>
    private static void MoveNatively(nint window, nint monitor)
    {
        if (!Native.IsWindowVisible(window) || Native.IsIconic(window) || Native.MonitorFromWindow(window, 2) == monitor) return;
        var area = Native.WorkArea(monitor, default);
        if (area.Width <= 0 || area.Height <= 0) return;
        if (Native.IsZoomed(window))
        {
            var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(window, ref placement)) return;
            // The restored position is in workspace coordinates, which are offset by the primary display's reserved edges.
            var primary = Native.Displays().FirstOrDefault(display => display.IsPrimary);
            var primaryWork = primary is null ? default : Native.WorkArea(primary);
            int offsetX = primary is null ? 0 : primaryWork.Left - primary.Bounds.Left;
            int offsetY = primary is null ? 0 : primaryWork.Top - primary.Bounds.Top;
            placement.Normal = Centered(placement.Normal.Width, placement.Normal.Height, area).Offset(-offsetX, -offsetY);
            placement.ShowCommand = 9; // SW_RESTORE onto the target display, then maximize there.
            placement.Flags = 0;
            if (SetWindowPlacement(window, ref placement)) Native.ShowWindowAsync(window, 3);
            return;
        }
        if (!Native.GetWindowRect(window, out var bounds)) return;
        var moved = Centered(bounds.Width, bounds.Height, area);
        Native.SetWindowPos(window, 0, moved.Left, moved.Top, moved.Width, moved.Height, 0x0004 | 0x0010); // NOZORDER | NOACTIVATE
    }

    private static Native.Rect Centered(int width, int height, Native.Rect area)
    {
        width = Math.Clamp(width, 1, area.Width);
        height = Math.Clamp(height, 1, area.Height);
        int left = area.Left + (area.Width - width) / 2, top = area.Top + (area.Height - height) / 2;
        return new Native.Rect(left, top, left + width, top + height);
    }

    private static void Unhook(ref nint hook)
    {
        if (hook != 0) UnhookWinEvent(hook);
        hook = 0;
    }

    public void Dispose()
    {
        clicks?.Dispose();
        clicks = null;
        Disarm();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        internal uint Length, Flags, ShowCommand;
        internal Native.Point Minimized, Maximized;
        internal Native.Rect Normal;
    }

    private delegate void WinEventProc(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint window, ref WindowPlacement placement);
}

/// <summary>Reports mouse presses on the Explorer desktop (no window under the pointer) with the display they landed on.</summary>
internal sealed class DesktopClickHook : IDisposable
{
    private readonly Action<nint> clicked;
    private readonly MouseProcedure procedure;
    private readonly Thread thread;
    private Dispatcher? dispatcher;
    private nint hook;

    internal DesktopClickHook(Action<nint> clicked)
    {
        this.clicked = clicked;
        procedure = MouseInput;
        using var ready = new ManualResetEventSlim();
        // The hook has its own thread so a busy shell UI never delays the pointer.
        thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            hook = SetWindowsHookEx(14, procedure, GetModuleHandle(null), 0);
            ready.Set();
            if (hook == 0) return;
            try { Dispatcher.Run(); }
            finally { UnhookWindowsHookEx(hook); hook = 0; }
        }) { IsBackground = true, Name = "Midna desktop clicks" };
        thread.Start();
        ready.Wait();
    }

    private nint MouseInput(int code, nint message, nint data)
    {
        // Left or right button down; the window under the pointer is read after the hook returns.
        if (code >= 0 && message is 0x0201 or 0x0204 && dispatcher is { } own)
        {
            var point = Marshal.PtrToStructure<Native.Point>(data);
            own.BeginInvoke(DispatcherPriority.Input, new Action(() => Inspect(point)));
        }
        return CallNextHookEx(0, code, message, data);
    }

    private void Inspect(Native.Point point)
    {
        nint root = Native.RootWindowAt(point);
        if (root == 0 || root != Native.GetShellWindow() && Native.Class(root) is not ("Progman" or "WorkerW")) return;
        clicked(Native.MonitorFromPoint(point, 2));
    }

    public void Dispose()
    {
        dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        thread.Join(TimeSpan.FromMilliseconds(400));
    }

    private delegate nint MouseProcedure(int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")] private static extern nint SetWindowsHookEx(int kind, MouseProcedure callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? module);
}
