using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Midna;

internal readonly record struct FlyoutAnchor(Native.Display Display, int X, int Y, bool Center)
{
    internal Native.Rect? Trigger { get; init; }

    internal static FlyoutAnchor Under(FrameworkElement button, Native.Display display, bool center = true)
    {
        var point = button.PointToScreen(new Point(center ? button.ActualWidth / 2 : 0, button.ActualHeight + 9));
        return new FlyoutAnchor(display, (int)point.X, (int)point.Y, center) { Trigger = PopupDismissal.ElementBounds(button) };
    }

    internal Native.Rect Position(Native.Rect window, int topInset = 0)
    {
        var screen = Display.Bounds;
        int margin = Display.Pixels(8);
        int left = Math.Clamp(Center ? X - window.Width / 2 : X, screen.Left + margin, Math.Max(screen.Left + margin, screen.Right - window.Width - margin));
        int top = Math.Clamp(Y - topInset, screen.Top, Math.Max(screen.Top, screen.Bottom - window.Height));
        return new Native.Rect(left, top, left + window.Width, top + window.Height);
    }

}

internal static class ShellFlyouts
{
    private sealed record Alignment(Native.Rect Original, Native.Rect Target, bool Restore, nint ReturnFocus = 0)
    {
        internal Native.Rect? Clip { get; init; }
        internal FrameMotion Reveal { get; } = new();
        internal int Slide { get; init; }
        internal Action? Unwatch { get; set; }
        internal Native.Rect? LastFrame { get; set; }
        internal string? Surface { get; init; }
        internal long Timing { get; init; }
    }
    private static readonly Dictionary<nint, Alignment> Anchors = [];
    private static readonly List<Func<bool>> LocalPanels = [];
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private static long suppressUntil;
    private static bool initialized;
    private static readonly DispatcherTimer Enforcer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private static WinEventProc? taskbarEvent;
    private static nint taskbarHook;
    private static uint taskbarProcess;
    private static bool taskbarCheckQueued;
    private static bool keepTaskbarHidden;

    /// <summary>
    /// Keep the native taskbar invisible and out of hit testing across Explorer redraws and restarts.
    /// </summary>
    internal static bool KeepTaskbarHidden
    {
        get => keepTaskbarHidden;
        set
        {
            if (keepTaskbarHidden == value) return;
            keepTaskbarHidden = value;
            if (value) StartBlocking();
            else StopBlocking();
        }
    }

    private static void StartBlocking()
    {
        if (Enforcer.Tag is null)
        {
            Enforcer.Tag = true;
            Enforcer.Tick += (_, _) =>
            {
                WatchTaskbars();
                BlockTaskbars();
            };
        }
        BlockTaskbars();
        WatchTaskbars();
        Enforcer.Start();
    }

    private static void WatchTaskbars()
    {
        Native.GetWindowThreadProcessId(Native.FindWindow("Shell_TrayWnd", null), out uint process);
        if (taskbarHook != 0 && taskbarProcess == process) return;
        if (taskbarHook != 0) UnhookWinEvent(taskbarHook);
        taskbarHook = 0;
        taskbarProcess = process;
        var dispatcher = Dispatcher.CurrentDispatcher;
        taskbarEvent ??= (_, _, window, objectId, childId, _, _) =>
        {
            if (taskbarCheckQueued || objectId != 0 || childId != 0 || window == 0 ||
                Native.Class(window) is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return;
            taskbarCheckQueued = true;
            dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                taskbarCheckQueued = false;
                BlockTaskbars();
            }));
        };
        if (process != 0) taskbarHook = SetWinEventHook(ObjectCreate, ObjectLocationChange, 0, taskbarEvent, process, 0, SkipOwnProcess);
        var fallbackInterval = TimeSpan.FromMilliseconds(taskbarHook == 0 ? 400 : 1500);
        if (Enforcer.Interval != fallbackInterval) Enforcer.Interval = fallbackInterval;
    }

    private static void StopBlocking()
    {
        Enforcer.Stop();
        if (taskbarHook != 0) UnhookWinEvent(taskbarHook);
        taskbarHook = 0;
        taskbarProcess = 0;
        taskbarEvent = null;
        TaskbarRegion.RestoreAll();
    }

    private static void BlockTaskbars()
    {
        if (!keepTaskbarHidden) return;
        foreach (var shell in TaskbarRegion.Taskbars())
            if (!TaskbarRegion.IsTaskbarHidden(shell)) TaskbarRegion.Hide(shell);
    }

    private const uint ObjectCreate = 0x8000;
    private const uint ObjectShow = 0x8002;
    private const uint ObjectLocationChange = 0x800B;
    private const uint SkipOwnProcess = 0x0002;

    /// <summary>Opens Windows' own Start menu, below the button when it is a popup of its own.</summary>
    internal static async Task OpenStart(FlyoutAnchor anchor)
    {
        long timing = ResponsivenessTrace.Log.Begin();
        const string surface = "Windows Start";
        var before = VisibleStart().ToHashSet();
        Native.WindowsShortcut();
        for (int attempt = 0; attempt < 43; attempt++)
        {
            await Task.Delay(14);
            var handle = VisibleStart().FirstOrDefault(window => !before.Contains(window));
            if (handle == 0) continue;
            if (Anchors.ContainsKey(handle)) return;
            if (!Native.GetWindowRect(handle, out var window)) continue;
            ResponsivenessTrace.Log.Mark(surface, "Detected", timing);
            // Start menu shells may span the desktop, so move only independent popups.
            if (window.Height > anchor.Display.Bounds.Bottom - anchor.Y || window.Width > anchor.Display.Bounds.Width * .8)
            {
                ResponsivenessTrace.Log.Mark(surface, "NativePlacement", timing);
                return;
            }
            var target = anchor.Position(window);
            if (!Move(handle, target)) continue;
            Register(handle, anchor, new Alignment(window, target, Restore: false), close: null);
            ResponsivenessTrace.Log.Mark(surface, "Positioned", timing);
            return;
        }
    }

    internal static async Task<bool> RevealTray(nint handle, FlyoutAnchor anchor, nint returnFocus, OpeningMask mask, long timing)
    {
        if (Anchors.ContainsKey(handle)) return true;
        ResponsivenessTrace.Log.Mark("Tray overflow", "Detected", timing);
        mask.Hide(handle);
        Native.Rect? previous = null;
        for (int attempt = 0; attempt < 8 && IsOpen(handle); attempt++)
        {
            if (Native.GetWindowRect(handle, out var bounds) && bounds.Width >= 30 && bounds.Height >= 25)
            {
                if (previous == bounds) break;
                previous = bounds;
            }
            else previous = null;
            await Task.Delay(23);
        }
        if (!IsOpen(handle) || !Native.GetWindowRect(handle, out var window) || window.Width < 30 || window.Height < 25) return false;
        return ShowAnchored(handle, anchor, window, anchor.Position(window), new Native.Rect(0, 0, window.Width, window.Height), mask,
            close: () => CloseTray(handle), returnFocus, "Tray overflow", timing);
    }

    private static bool ShowAnchored(nint handle, FlyoutAnchor anchor, Native.Rect window, Native.Rect target, Native.Rect clip,
        OpeningMask mask, Action close, nint returnFocus, string surface, long timing)
    {
        if (Anchors.ContainsKey(handle)) return true;
        bool ownClip = mask.Hide(handle);
        bool animate = ownClip && Motion.Enabled;
        int slide = animate ? anchor.Display.Pixels(11) : 0;
        if (!Move(handle, target.Offset(0, -slide))) return false;
        if (ownClip && !animate) TaskbarRegion.Clip(handle, clip);
        if (animate) mask.Keep(handle);
        var alignment = new Alignment(window, target, Restore: false, ReturnFocus: returnFocus)
        {
            Clip = animate ? clip : null, Slide = slide,
            Surface = surface, Timing = timing
        };
        Register(handle, anchor, alignment, close);
        if (animate) alignment.Reveal.Start(RevealMilliseconds, elapsed => AdvanceReveal(handle, alignment, elapsed), () => FinishReveal(handle, alignment));
        else ResponsivenessTrace.Log.Mark(surface, "Revealed", timing);
        return true;
    }

    private static void Register(nint handle, FlyoutAnchor anchor, Alignment alignment, Action? close)
    {
        Anchors[handle] = alignment;
        Action? stopDismissal = null;
        if (close is not null)
            stopDismissal = PopupDismissal.Watch(() => alignment.Clip is { } clip
                ? clip.Offset(alignment.Target.Left, alignment.Target.Top) : alignment.Target, () => anchor.Trigger, close);
        alignment.Unwatch = stopDismissal;
        EnsureTimer();
    }

    private static async void CloseTray(nint handle)
    {
        await Task.Delay(125);
        if (Anchors.ContainsKey(handle) && IsOpen(handle)) await Tray.ToggleOverflow();
    }

    internal sealed class OpeningMask : IDisposable
    {
        private readonly HashSet<nint> windows = [];
        private readonly DispatcherTimer refresh = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(8) };
        private readonly WinEventProc onWindowEvent;
        private nint eventHook;

        internal OpeningMask(Func<nint, bool>? hideOnShow = null)
        {
            onWindowEvent = (_, kind, window, objectId, childId, _, _) =>
            {
                if (objectId != 0 || childId != 0) return;
                if (windows.Contains(window)) RefreshMask(window);
                else if (kind == ObjectShow && hideOnShow?.Invoke(window) == true) Hide(window);
            };
            refresh.Tick += (_, _) =>
            {
                foreach (nint window in windows) RefreshMask(window);
            };
            if (hideOnShow is not null) StartWatching();
        }

        internal bool Hide(nint window)
        {
            if (window == 0) return false;
            if (windows.Contains(window)) return true;
            if (!TaskbarRegion.Clip(window, default, replaceNativeRegion: true)) return false;
            windows.Add(window);
            StartWatching();
            refresh.Start();
            return true;
        }

        private void StartWatching()
        {
            if (eventHook == 0) eventHook = SetWinEventHook(ObjectShow, ObjectLocationChange, 0, onWindowEvent, 0, 0, SkipOwnProcess);
        }

        internal void Keep(nint window)
        {
            windows.Remove(window);
            if (windows.Count == 0) Stop();
        }

        public void Dispose()
        {
            Stop();
            foreach (var window in windows) TaskbarRegion.Release(window);
            windows.Clear();
        }

        private static void RefreshMask(nint window)
        {
            if (Native.IsWindow(window) && !TaskbarRegion.IsBlank(window))
                TaskbarRegion.Clip(window, default, replaceNativeRegion: true);
        }

        private void Stop()
        {
            refresh.Stop();
            if (eventHook == 0) return;
            UnhookWinEvent(eventHook);
            eventHook = 0;
        }

    }

    private delegate void WinEventProc(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);

    internal static void HoldTaskbar(Func<bool>? whileOpen = null)
    {
        if (!KeepTaskbarHidden) return;
        suppressUntil = Environment.TickCount64 + (whileOpen is null ? 2100 : 200);
        if (whileOpen is not null) LocalPanels.Add(whileOpen);
        EnsureTimer();
    }

    internal static void AllowNativeTaskbar()
    {
        if (KeepTaskbarHidden) return;
        suppressUntil = 0;
    }

    internal static bool Move(nint window, Native.Rect target)
    {
        if (!Native.GetWindowRect(window, out var current)) return false;
        if (current == target) return true;
        return Native.SetWindowPos(window, 0, target.Left, target.Top, target.Width, target.Height, 0x0004 | 0x0010 | 0x0200 | 0x4000);
    }

    private static void EnsureTimer()
    {
        if (!initialized)
        {
            Timer.Tick += (_, _) => Tick();
            initialized = true;
        }
        Timer.Start();
    }

    private static void Tick()
    {
        foreach (var (window, alignment) in Anchors.ToArray())
        {
            if (!IsOpen(window))
            {
                Anchors.Remove(window);
                RestoreIfOwned(window, alignment);
                nint foreground = Native.GetForegroundWindow();
                if (alignment.ReturnFocus != 0 && alignment.ReturnFocus != window &&
                    Native.IsWindowVisible(alignment.ReturnFocus) && !Native.IsIconic(alignment.ReturnFocus) &&
                    (foreground == 0 || foreground == window || Native.Class(foreground) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))
                    Native.SetForegroundWindow(alignment.ReturnFocus);
            }
            else if (!alignment.Reveal.Running) Move(window, alignment.Target);
        }
        LocalPanels.RemoveAll(open => !open());
        if (Environment.TickCount64 >= suppressUntil && Anchors.Count == 0 && LocalPanels.Count == 0) Timer.Stop();
    }

    private const double RevealMilliseconds = 150;

    private static void AdvanceReveal(nint window, Alignment alignment, double elapsed)
    {
        // The next tick cleans up after a flyout that closed while it was still opening.
        if (alignment.Clip is not { } clip || !IsOpen(window)) return;
        double eased = 1 - Math.Pow(1 - elapsed / RevealMilliseconds, 3);
        var frame = alignment.Target.Offset(0, -(int)Math.Round((1 - eased) * alignment.Slide));
        if (alignment.LastFrame is null && alignment.Surface is { } surface)
            ResponsivenessTrace.Log.Mark(surface, "RevealFrame", alignment.Timing);
        alignment.LastFrame = frame;
        Move(window, frame);
        if (elapsed < RevealMilliseconds) TaskbarRegion.Clip(window, clip with { Bottom = clip.Top + (int)Math.Round(clip.Height * eased) });
    }

    private static void FinishReveal(nint window, Alignment alignment)
    {
        if (alignment.Clip is null || !IsOpen(window)) return;
        TaskbarRegion.Release(window);
        if (alignment.Surface is { } revealed) ResponsivenessTrace.Log.Mark(revealed, "Revealed", alignment.Timing);
    }

    internal static void Stop()
    {
        KeepTaskbarHidden = false;
        Timer.Stop();
        TaskbarRegion.RestoreAll();
        foreach (var (window, alignment) in Anchors) RestoreIfOwned(window, alignment);
        Anchors.Clear();
        LocalPanels.Clear();
        suppressUntil = 0;
    }

    private static void RestoreIfOwned(nint handle, Alignment alignment)
    {
        alignment.Reveal.Stop();
        alignment.Unwatch?.Invoke();
        if (alignment.Clip is not null) TaskbarRegion.Release(handle);
        if (alignment.Restore && Native.GetWindowRect(handle, out var current) && (current == alignment.Target || current == alignment.LastFrame))
            Move(handle, alignment.Original);
    }

    private static bool IsOpen(nint window) => Native.IsWindowVisible(window) && !Native.IsCloaked(window);

    private static IEnumerable<nint> ByClass(string name)
    {
        // FindWindowEx sees ShellHost's immersive-band HWNDs, which EnumWindows can skip.
        var window = Native.FindWindowEx(0, 0, name, null);
        for (int count = 0; window != 0 && count < 64; count++)
        {
            yield return window;
            window = Native.FindWindowEx(0, window, name, null);
        }
    }

    private static IReadOnlyList<nint> VisibleStart()
    {
        nint active = Native.GetForegroundWindow();
        return new[] { "Windows.UI.Core.CoreWindow", "StartMenuExperienceHost" }.SelectMany(ByClass).Where(window => IsOpen(window) &&
            Native.GetWindowRect(window, out var bounds) && bounds.Width >= 140 && bounds.Height >= 120 && OwnedByStart(window))
            .OrderByDescending(window => window == active).ToArray();
    }

    private static bool OwnedByStart(nint window)
    {
        Native.GetWindowThreadProcessId(window, out var owner);
        try
        {
            using var process = Process.GetProcessById((int)owner);
            return process.ProcessName.Equals("startmenuexperiencehost", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
