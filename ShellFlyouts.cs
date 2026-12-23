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

internal enum ShellPanel { QuickSettings, Notifications, Start }

internal static class ShellFlyouts
{
    private sealed record Alignment(Native.Rect Original, Native.Rect Target, bool Restore, nint ReturnFocus = 0)
    {
        internal Native.Rect? Clip { get; init; }
        internal FrameMotion Reveal { get; } = new();
        internal int Slide { get; init; }
        internal bool KeepClip { get; init; }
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

    internal static async Task Open(ShellPanel panel, FlyoutAnchor anchor)
    {
        long timing = ResponsivenessTrace.Log.Begin();
        var before = Visible(panel).ToHashSet();
        nint returnFocus = Native.GetForegroundWindow();
        using var mask = PrepareOpening(panel, before);
        if (panel != ShellPanel.Start) HoldTaskbar();
        Native.WindowsShortcut(panel switch { ShellPanel.QuickSettings => 0x41, ShellPanel.Notifications => 0x4E, _ => null });
        if (await Track(panel, anchor, before, 43, mask, returnFocus, timing) || panel == ShellPanel.Start) return;
        if (await Tray.InvokePanel(panel)) await Track(panel, anchor, before, 65, mask, returnFocus, timing);
    }

    internal static async Task<bool> ToggleDoNotDisturb()
    {
        var before = Visible(ShellPanel.Notifications).ToHashSet();
        nint prior = Native.GetForegroundWindow();
        if (!before.Contains(prior))
        {
            HoldTaskbar();
            Native.WindowsShortcut(0x4E);
        }
        for (int attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(85);
            nint panel = Native.GetForegroundWindow();
            if (!Visible(ShellPanel.Notifications).Contains(panel)) continue;
            bool toggled = await Task.Run(() =>
            {
                try
                {
                    var root = AutomationElement.FromHandle(panel);
                    var controls = root.FindAll(TreeScope.Descendants, new OrCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox)));
                    foreach (AutomationElement control in controls)
                    {
                        var info = control.Current;
                        if (info.IsOffscreen || !info.IsEnabled || !(info.AutomationId.Contains("DoNotDisturb", StringComparison.OrdinalIgnoreCase) ||
                            new[] { "Do not disturb", "Ne pas déranger", "Nicht stören", "No molestar" }.Any(name =>
                                info.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                                info.Name.StartsWith(name + ",", StringComparison.OrdinalIgnoreCase)))) continue;
                        if (Native.GetForegroundWindow() != panel) return false;
                        if (control.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle)) ((TogglePattern)toggle).Toggle();
                        else if (control.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) ((InvokePattern)invoke).Invoke();
                        else continue;
                        return true;
                    }
                }
                catch (Exception error) when (AppMenus.Unavailable(error)) { }
                return false;
            });
            if (!toggled) continue;
            if (!before.Contains(panel) && Native.GetForegroundWindow() == panel) Native.WindowsShortcut(0x4E);
            return true;
        }
        return false;
    }

    internal static async Task AnchorShortcut(ShellPanel panel, FlyoutAnchor anchor)
    {
        long timing = ResponsivenessTrace.Log.Begin();
        HoldTaskbar();
        nint returnFocus = Native.GetForegroundWindow();
        using var mask = PrepareOpening(panel, []);
        await Track(panel, anchor, [], 70, mask, returnFocus, timing);
    }

    private static async Task<bool> Track(ShellPanel panel, FlyoutAnchor anchor, HashSet<nint> before, int attempts, OpeningMask mask, nint returnFocus, long timing)
    {
        if (!Native.Displays().Any(display => display.Handle == anchor.Display.Handle)) return false;
        bool closed = false;
        string surface = panel switch
        {
            ShellPanel.QuickSettings => "Quick Settings",
            ShellPanel.Notifications => "Notifications",
            _ => "Windows Start"
        };
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            await Task.Delay(14);
            var shown = Visible(panel);
            var handle = shown.FirstOrDefault(window => !before.Contains(window));
            if (handle == 0)
            {
                closed |= before.Count > 0 && !shown.Any(before.Contains);
                continue;
            }
            if (Anchors.ContainsKey(handle)) return true;
            if (!Native.GetWindowRect(handle, out var window)) continue;
            ResponsivenessTrace.Log.Mark(surface, "Detected", timing);
            Native.Rect target;
            if (panel == ShellPanel.QuickSettings)
            {
                mask.Hide(handle);
                var region = await ReadSettledQuickSettingsBounds(handle);
                if (!IsOpen(handle) || !Native.GetWindowRect(handle, out window)) return true;
                // Keep native placement if the viewport is larger than the monitor and its content cannot be located.
                if (region is not { } visible) return NativeFallback();
                int topInWindow = Math.Clamp((int)Math.Floor(visible.Top) - window.Top, 0, window.Height);
                var screen = anchor.Display.Bounds;
                int bottomOfContent = Math.Clamp((int)Math.Ceiling(visible.Bottom) - window.Top, topInWindow, window.Height);
                int visibleHeight = bottomOfContent - topInWindow;
                if (visibleHeight < 80) return NativeFallback();
                int top = Math.Max(screen.Top, Math.Min(anchor.Y, screen.Bottom - visibleHeight - anchor.Display.Pixels(8)));
                int left = anchor.Position(window).Left;
                // Translate the original viewport. Resizing it clips the scrollable quick-action grid.
                target = window.Offset(left - window.Left, top - topInWindow - window.Top);
                var clip = new Native.Rect(0, Math.Max(0, topInWindow - anchor.Display.Pixels(6)), window.Width, window.Height);
                return ShowAnchored(handle, anchor, window, target, clip, mask, keepClip: true,
                    close: () => CloseNativePanel(handle, 0x41), returnFocus, surface, timing);
            }
            else if (panel == ShellPanel.Notifications)
            {
                mask.Hide(handle);
                int height = Math.Min(window.Height, anchor.Display.Bounds.Bottom - anchor.Y - anchor.Display.Pixels(8));
                if (height < 120) return NativeFallback();
                target = anchor.Position(window with { Bottom = window.Top + height });
                return ShowAnchored(handle, anchor, window, target, new Native.Rect(0, 0, target.Width, target.Height),
                    mask, keepClip: false, close: () => CloseNativePanel(handle, 0x4E), returnFocus, surface, timing, restore: true);
            }
            else
            {
                // Start menu shells may span the desktop, so move only independent popups.
                if (window.Height > anchor.Display.Bounds.Bottom - anchor.Y || window.Width > anchor.Display.Bounds.Width * .8) return NativeFallback();
                target = anchor.Position(window);
            }

            if (!Move(handle, target)) continue;
            Register(handle, anchor, new Alignment(window, target, Restore: false), close: null);
            ResponsivenessTrace.Log.Mark(surface, "Positioned", timing);
            return true;
        }
        return closed;

        bool NativeFallback()
        {
            ResponsivenessTrace.Log.Mark(surface, "NativePlacement", timing);
            return true;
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
            keepClip: false, close: () => CloseTray(handle), returnFocus, "Tray overflow", timing);
    }

    private static bool ShowAnchored(nint handle, FlyoutAnchor anchor, Native.Rect window, Native.Rect target, Native.Rect clip,
        OpeningMask mask, bool keepClip, Action close, nint returnFocus, string surface, long timing, bool restore = false)
    {
        if (Anchors.ContainsKey(handle)) return true;
        bool ownClip = mask.Hide(handle);
        bool animate = ownClip && Motion.Enabled;
        int slide = animate ? anchor.Display.Pixels(11) : 0;
        if (!Move(handle, target.Offset(0, -slide))) return false;
        if (ownClip && !animate) TaskbarRegion.Clip(handle, clip);
        if (ownClip && (animate || keepClip)) mask.Keep(handle);
        var alignment = new Alignment(window, target, Restore: restore || keepClip, ReturnFocus: returnFocus)
        {
            Clip = ownClip && (animate || keepClip) ? clip : null,
            KeepClip = keepClip, Slide = slide,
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
        var stopPositionWatch = alignment.KeepClip ? WatchQuickSettingsPosition(handle, alignment) : null;
        alignment.Unwatch = () => { stopDismissal?.Invoke(); stopPositionWatch?.Invoke(); };
        EnsureTimer();
    }

    private static Action? WatchQuickSettingsPosition(nint window, Alignment alignment)
    {
        uint thread = Native.GetWindowThreadProcessId(window, out uint process);
        if (thread == 0) return null;
        WinEventProc callback = (_, _, changed, objectId, childId, _, _) =>
        {
            if (changed != window || objectId != 0 || childId != 0 || alignment.Reveal.Running || !IsOpen(window) ||
                !Native.GetWindowRect(window, out var current) || current == alignment.Target) return;
            Move(window, alignment.Target);
            if (alignment.Clip is { } clip) TaskbarRegion.Clip(window, clip);
        };
        nint hook = SetWinEventHook(ObjectLocationChange, ObjectLocationChange, 0, callback, process, thread, SkipOwnProcess);
        if (hook == 0) return null;
        return () =>
        {
            UnhookWinEvent(hook);
            GC.KeepAlive(callback);
        };
    }

    private static async void CloseNativePanel(nint handle, ushort shortcut)
    {
        await Task.Delay(170);
        if (Anchors.ContainsKey(handle) && IsOpen(handle) && Native.GetForegroundWindow() == handle) Native.WindowsShortcut(shortcut);
    }

    private static async void CloseTray(nint handle)
    {
        await Task.Delay(125);
        if (Anchors.ContainsKey(handle) && IsOpen(handle)) await Tray.ToggleOverflow();
    }

    private static OpeningMask PrepareOpening(ShellPanel panel, HashSet<nint> before)
    {
        string[] classes = panel switch
        {
            ShellPanel.QuickSettings => ["ControlCenterWindow"],
            ShellPanel.Notifications => ["NotificationCenterWindow", "NotificationCenter"],
            _ => []
        };
        bool Matches(nint window) => !before.Contains(window) && classes.Contains(Native.Class(window)) && OwnedByShell(window, panel);
        var mask = panel == ShellPanel.Start ? new OpeningMask() : new OpeningMask(Matches);
        foreach (string name in classes)
        foreach (var window in ByClass(name))
            if (!IsOpen(window) && Matches(window)) mask.Hide(window);
        return mask;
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

    private static async Task<Rect?> ReadSettledQuickSettingsBounds(nint window)
    {
        Rect? region = null;
        long deadline = Environment.TickCount64 + 230;
        while (IsOpen(window) && Environment.TickCount64 < deadline)
        {
            int remaining = (int)Math.Max(1, deadline - Environment.TickCount64);
            try
            {
                var sample = await Task.Run(() => QuickSettingsBounds(window)).WaitAsync(TimeSpan.FromMilliseconds(remaining));
                if (sample is { } shape)
                {
                    if (region == shape) return shape;
                    region = shape;
                }
            }
            catch (TimeoutException) { break; }
            await Task.Delay(24);
        }
        return region;
    }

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
        if (alignment.Clip is not { } clip || !IsOpen(window)) return;
        if (alignment.KeepClip) TaskbarRegion.Clip(window, clip);
        else TaskbarRegion.Release(window);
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

    private static IReadOnlyList<nint> Visible(ShellPanel panel)
    {
        string[] classes = panel switch
        {
            ShellPanel.QuickSettings => ["ControlCenterWindow", "Windows.UI.Core.CoreWindow"],
            ShellPanel.Notifications => ["NotificationCenterWindow", "NotificationCenter", "ControlCenterWindow", "Windows.UI.Core.CoreWindow"],
            _ => ["Windows.UI.Core.CoreWindow", "StartMenuExperienceHost"]
        };
        nint active = Native.GetForegroundWindow();
        return classes.SelectMany(ByClass).Where(window => IsOpen(window) &&
            Native.GetWindowRect(window, out var bounds) && bounds.Width >= 140 && bounds.Height >= 120 && OwnedByShell(window, panel))
            .OrderByDescending(window => window == active).ToArray();
    }

    private static bool OwnedByShell(nint window, ShellPanel panel)
    {
        Native.GetWindowThreadProcessId(window, out var owner);
        try
        {
            using var process = Process.GetProcessById((int)owner);
            var name = process.ProcessName.ToLowerInvariant();
            return panel == ShellPanel.Start ? name == "startmenuexperiencehost" : name is "shellhost" or "shellexperiencehost";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static Rect? QuickSettingsBounds(nint window)
    {
        var roots = new List<nint> { window };
        Native.EnumChildWindows(window, (child, _) => { roots.Add(child); return true; }, 0);
        var commands = new PropertyCondition(AutomationElement.AutomationIdProperty, "ControlCenterRegion");
        var media = new PropertyCondition(AutomationElement.AutomationIdProperty, "MediaTransportControls");
        foreach (nint root in roots)
        {
            try
            {
                var element = AutomationElement.FromHandle(root);
                var actions = element.FindFirst(TreeScope.Descendants, commands)?.Current.BoundingRectangle ?? Rect.Empty;
                if (actions.IsEmpty || actions.Height < 50) continue;
                var player = element.FindFirst(TreeScope.Descendants, media)?.Current.BoundingRectangle ?? Rect.Empty;
                if (!player.IsEmpty) actions.Union(player);
                return actions;
            }
            catch (Exception error) when (AppMenus.Unavailable(error)) { }
        }
        return null;
    }
}
