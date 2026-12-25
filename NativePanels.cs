using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Midna;

/// <summary>
/// Keeps Windows' quick settings and notification center from appearing while Midna has its own. The keyboard hook stops
/// their shortcuts; this catches every other way in, such as a link, a gesture or a click on the Windows taskbar. It has a
/// thread of its own, so a busy moment elsewhere in Midna never leaves their panel on screen.
/// </summary>
internal sealed class NativePanelGuard : IDisposable
{
    private const uint Foreground = 0x0003, Show = 0x8002, Hide = 0x8003, Uncloaked = 0x8018;
    private static long allowUntil;
    private readonly Action<BarPanelKind> replace;
    private readonly WinEventProc callback;
    private readonly Dispatcher owner;
    private readonly Thread thread;
    private Dispatcher? dispatcher;
    private ShellFlyouts.OpeningMask? mask;
    private volatile bool enabled;
    private nint closing, allowed;
    private (uint Process, bool Shell) lastOwner;

    internal NativePanelGuard(Action<BarPanelKind> replace)
    {
        this.replace = replace;
        callback = OnEvent;
        owner = Dispatcher.CurrentDispatcher;
        // Its timers belong to the main thread, whichever thread happens to use it first.
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(ShellFlyouts).TypeHandle);
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            nint[] hooks = [Hook(Foreground, Foreground), Hook(Show, Hide), Hook(Uncloaked, Uncloaked)];
            ready.Set();
            try { Dispatcher.Run(); }
            finally
            {
                foreach (nint hook in hooks)
                    if (hook != 0) UnhookWinEvent(hook);
                mask?.Dispose();
            }
        }) { IsBackground = true, Name = "Midna panel guard" };
        thread.Start();
        ready.Wait();
    }

    /// <summary>False while no menu bar is on screen, when there is nowhere to open Midna's panels.</summary>
    internal bool Enabled { set => enabled = value; }

    /// <summary>Cast, Project and sound output open in the quick settings window, and Midna has nothing to replace them.</summary>
    internal static void AllowBriefly() => Volatile.Write(ref allowUntil, Environment.TickCount64 + 2000);

    private nint Hook(uint first, uint last) => SetWinEventHook(first, last, 0, callback, 0, 0, 2);

    private void OnEvent(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (window == 0 || objectId != 0 || childId != 0) return;
        if (kind == Hide) { if (window == allowed) allowed = 0; return; }
        if (!enabled || window == closing || window == allowed || Identify(window) is not { } panel) return;
        if (panel == BarPanelKind.ControlCenter && Environment.TickCount64 < Volatile.Read(ref allowUntil))
        {
            allowed = window;
            return;
        }
        closing = window;
        _ = Replace(window, panel);
    }

    private BarPanelKind? Identify(nint window)
    {
        string name = Native.Class(window);
        if (name is not ("ControlCenterWindow" or "Windows.UI.Core.CoreWindow") || !IsOpen(window)) return null;
        if (name == "ControlCenterWindow") return BarPanelKind.ControlCenter;
        // Pop-up notifications have the same class and owner, but are never as tall as the screen.
        if (!Native.GetWindowRect(window, out var bounds) || !OwnedByShell(window)) return null;
        foreach (var display in Native.Displays())
            if (display.Handle == Native.MonitorFromWindow(window, 2))
                return bounds.Height >= display.Bounds.Height * .7 && bounds.Width < display.Bounds.Width * .7 ? BarPanelKind.Notifications : null;
        return null;
    }

    private bool OwnedByShell(nint window)
    {
        Native.GetWindowThreadProcessId(window, out uint owner);
        if (lastOwner.Process == owner) return lastOwner.Shell;
        try
        {
            using var process = Process.GetProcessById((int)owner);
            lastOwner = (owner, process.ProcessName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
        return lastOwner.Shell;
    }

    private async Task Replace(nint window, BarPanelKind panel)
    {
        mask = new ShellFlyouts.OpeningMask();
        try
        {
            mask.Hide(window);
            // Close Windows' panel first. It hands the focus back as it goes, which would close Midna's again.
            for (int attempt = 0; attempt < 50 && IsOpen(window); attempt++)
            {
                if (attempt is 0 or 16 && Native.GetForegroundWindow() == window) Native.Shortcut(0x1B);
                await Task.Delay(16);
            }
            if (enabled) _ = owner.BeginInvoke(DispatcherPriority.Input, new Action(() => replace(panel)));
        }
        finally
        {
            mask?.Dispose();
            mask = null;
            closing = 0;
        }
    }

    private static bool IsOpen(nint window) => Native.IsWindowVisible(window) && !Native.IsCloaked(window);

    public void Dispose()
    {
        enabled = false;
        dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        thread.Join(TimeSpan.FromMilliseconds(400));
    }

    private delegate void WinEventProc(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
}
