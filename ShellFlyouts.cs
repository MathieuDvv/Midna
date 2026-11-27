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
        internal long RevealStarted { get; set; }
        internal int Slide { get; init; }
        internal bool KeepClip { get; init; }
        internal Action? Unwatch { get; set; }
        internal Native.Rect? LastFrame { get; set; }
    }
    private static readonly Dictionary<nint, Alignment> Anchors = [];
    private static readonly List<Func<bool>> LocalPanels = [];
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private static long suppressUntil;
    private static long allowUntil;
    private static bool initialized;
    private static IReadOnlyList<Native.Display> screens = [];
    private static long nextScreenRefresh;
    private static readonly DispatcherTimer Enforcer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private static WinEventProc? taskbarEvent;
    private static nint taskbarHook;
    private static bool keepTaskbarHidden;

    /// <summary>
    /// While true the Windows taskbar never shows: every taskbar window keeps an empty region, so it neither draws nor
    /// reacts to the pointer at the screen edge, and it stays that way when Explorer raises it or restarts.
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
            Enforcer.Tick += (_, _) => BlockTaskbars();
        }
        Enforcer.Start();
        BlockTaskbars();
        if (taskbarHook != 0) return;
        var dispatcher = Dispatcher.CurrentDispatcher;
        taskbarEvent = (_, _, window, objectId, _, _, _) =>
        {
            if (objectId != 0 || window == 0) return;
            if (Native.Class(window) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(BlockTaskbars));
        };
        taskbarHook = SetWinEventHook(ObjectShow, ObjectLocationChange, 0, taskbarEvent, 0, 0, SkipOwnProcess);
    }

    private static void StopBlocking()
    {
        Enforcer.Stop();
        if (taskbarHook != 0) UnhookWinEvent(taskbarHook);
        taskbarHook = 0;
        taskbarEvent = null;
        TaskbarRegion.RestoreAll();
    }

    private static void BlockTaskbars()
    {
        if (!keepTaskbarHidden) return;
        foreach (var className in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        foreach (var shell in ByClass(className))
            if (!TaskbarRegion.IsBlank(shell)) TaskbarRegion.Hide(shell);
    }

    private const uint ObjectShow = 0x8002;
    private const uint ObjectLocationChange = 0x800B;
    private const uint SkipOwnProcess = 0x0002;

    internal static async Task Open(ShellPanel panel, FlyoutAnchor anchor)
    {
        var before = Visible(panel).ToHashSet();
        using var mask = PrepareQuickSettings(panel);
        if (panel != ShellPanel.Start) HoldTaskbar();
        Native.WindowsShortcut(panel switch { ShellPanel.QuickSettings => 0x41, ShellPanel.Notifications => 0x4E, _ => null });
        if (await Track(panel, anchor, before, 43, mask) || panel == ShellPanel.Start) return;
        if (await Tray.InvokePanel(panel)) await Track(panel, anchor, before, 65, mask);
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
        HoldTaskbar();
        using var mask = PrepareQuickSettings(panel);
        await Track(panel, anchor, [], 70, mask);
    }

    private static async Task<bool> Track(ShellPanel panel, FlyoutAnchor anchor, HashSet<nint> before, int attempts, OpeningMask mask)
    {
        if (!Native.Displays().Any(display => display.Handle == anchor.Display.Handle)) return false;
        bool closed = false;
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
            Native.Rect target;
            if (panel == ShellPanel.QuickSettings)
            {
                mask.Hide(handle);
                // Measure after ShellHost has populated the complete native surface, including media.
                await Task.Delay(155);
                var region = await ReadSettledQuickSettingsBounds(handle);
                if (region is not { } visible || !IsOpen(handle) || !Native.GetWindowRect(handle, out window)) continue;
                int topInWindow = Math.Clamp((int)Math.Floor(visible.Top) - window.Top, 0, window.Height);
                var screen = anchor.Display.Bounds;
                int bottomOfContent = Math.Clamp((int)Math.Ceiling(visible.Bottom) - window.Top, topInWindow, window.Height);
                int visibleHeight = bottomOfContent - topInWindow;
                if (visibleHeight < 80) continue;
                int top = Math.Max(screen.Top, Math.Min(anchor.Y, screen.Bottom - visibleHeight - anchor.Display.Pixels(8)));
                int left = anchor.Position(window).Left;
                // Translate the original viewport. Resizing it clips the scrollable quick-action grid.
                target = window.Offset(left - window.Left, top - topInWindow - window.Top);
                var clip = new Native.Rect(0, Math.Max(0, topInWindow - anchor.Display.Pixels(6)), window.Width, window.Height);
                return ShowAnchored(handle, anchor, window, target, clip, mask, keepClip: true,
                    close: () => CloseNativePanel(handle, 0x41));
            }
            else if (panel == ShellPanel.Notifications)
            {
                int height = Math.Min(window.Height, anchor.Display.Bounds.Bottom - anchor.Y - anchor.Display.Pixels(8));
                if (height < 120) continue;
                target = anchor.Position(window with { Bottom = window.Top + height });
            }
            else
            {
                // Start menu shells may span the desktop, so move only independent popups.
                if (window.Height > anchor.Display.Bounds.Bottom - anchor.Y || window.Width > anchor.Display.Bounds.Width * .8) return true;
                target = anchor.Position(window);
            }

            if (!Move(handle, target)) continue;
            var alignment = new Alignment(window, target, Restore: panel != ShellPanel.Start);
            Register(handle, anchor, alignment, panel == ShellPanel.Notifications ? () => CloseNativePanel(handle, 0x4E) : null);
            return true;
        }
        return closed;
    }

    internal static async Task<bool> RevealTray(nint handle, FlyoutAnchor anchor, nint returnFocus, OpeningMask mask)
    {
        if (Anchors.ContainsKey(handle)) return true;
        mask.Hide(handle);
        await Task.Delay(170);
        if (!IsOpen(handle) || !Native.GetWindowRect(handle, out var window) || window.Width < 30 || window.Height < 25) return false;
        return ShowAnchored(handle, anchor, window, anchor.Position(window), new Native.Rect(0, 0, window.Width, window.Height), mask,
            keepClip: false, close: () => CloseTray(handle), returnFocus);
    }

    private static bool ShowAnchored(nint handle, FlyoutAnchor anchor, Native.Rect window, Native.Rect target, Native.Rect clip,
        OpeningMask mask, bool keepClip, Action close, nint returnFocus = 0)
    {
        if (Anchors.ContainsKey(handle)) return true;
        bool ownClip = mask.Hide(handle);
        bool animate = ownClip && SystemParameters.ClientAreaAnimation;
        int slide = animate ? anchor.Display.Pixels(11) : 0;
        if (!Move(handle, target.Offset(0, -slide))) return false;
        if (ownClip && !animate) TaskbarRegion.Clip(handle, clip);
        if (ownClip && (animate || keepClip)) mask.Keep(handle);
        var alignment = new Alignment(window, target, Restore: keepClip, ReturnFocus: returnFocus)
        {
            Clip = ownClip && (animate || keepClip) ? clip : null,
            KeepClip = keepClip, Slide = slide, RevealStarted = animate ? Environment.TickCount64 : 0
        };
        Register(handle, anchor, alignment, close);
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
            if (changed != window || objectId != 0 || childId != 0 || alignment.RevealStarted != 0 || !IsOpen(window) ||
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

    private static OpeningMask PrepareQuickSettings(ShellPanel panel)
    {
        var mask = new OpeningMask();
        if (panel != ShellPanel.QuickSettings) return mask;
        foreach (var window in ByClass("ControlCenterWindow"))
            if (!IsOpen(window) && OwnedByShell(window, panel)) mask.Hide(window);
        return mask;
    }

    internal sealed class OpeningMask : IDisposable
    {
        private readonly HashSet<nint> windows = [];
        private readonly DispatcherTimer refresh = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(8) };
        private readonly WinEventProc onWindowEvent;
        private nint eventHook;

        internal OpeningMask()
        {
            onWindowEvent = (_, kind, window, objectId, childId, _, _) =>
            {
                if ((kind is ObjectShow or ObjectLocationChange) && objectId == 0 && childId == 0 && windows.Contains(window))
                    RefreshMask(window);
            };
            refresh.Tick += (_, _) =>
            {
                foreach (nint window in windows) RefreshMask(window);
            };
        }

        internal bool Hide(nint window)
        {
            if (window == 0) return false;
            if (windows.Contains(window)) return true;
            if (!TaskbarRegion.Clip(window, default, replaceNativeRegion: true)) return false;
            windows.Add(window);
            if (eventHook == 0) eventHook = SetWinEventHook(ObjectShow, ObjectLocationChange, 0, onWindowEvent, 0, 0, SkipOwnProcess);
            refresh.Start();
            return true;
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
            if (Native.IsWindow(window) && !TaskbarRegion.IsBlank(window)) TaskbarRegion.Clip(window, default, replaceNativeRegion: true);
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
        for (int attempt = 0; attempt < 4 && IsOpen(window); attempt++)
        {
            var sample = await Task.Run(() => QuickSettingsBounds(window));
            if (sample is { } shape)
            {
                if (region == shape) return shape;
                region = shape;
            }
            await Task.Delay(38);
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
        allowUntil = Environment.TickCount64 + 1800;
        TaskbarRegion.RestoreAll();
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
                if (alignment.ReturnFocus != 0 && Native.IsWindow(alignment.ReturnFocus) && !Native.IsIconic(alignment.ReturnFocus) &&
                    Native.Class(Native.GetForegroundWindow()) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                    Native.SetForegroundWindow(alignment.ReturnFocus);
            }
            else AdvanceReveal(window, alignment);
        }
        LocalPanels.RemoveAll(open => !open());
        long now = Environment.TickCount64;
        bool hold = now < suppressUntil || Anchors.Count != 0 || LocalPanels.Count != 0 ||
            KeepTaskbarHidden && TaskbarRegion.Applied && TaskbarFocusedAwayFromEdge();
        if (KeepTaskbarHidden)
        {
            // The taskbar stays blocked for as long as Midna hides it; only the flyout anchors need this timer.
            BlockTaskbars();
            if (!hold) Timer.Stop();
            return;
        }
        if (hold && KeepTaskbarHidden && now >= allowUntil) ParkTaskbar();
        else
        {
            if (TaskbarRegion.Applied)
            {
                if (KeepTaskbarHidden && now >= allowUntil) ParkTaskbar(clip: false);
                TaskbarRegion.RestoreAll();
            }
            if (!hold) Timer.Stop();
        }
    }

    private static void AdvanceReveal(nint window, Alignment alignment)
    {
        if (alignment.RevealStarted == 0 || alignment.Clip is not { } clip)
        {
            Move(window, alignment.Target);
            return;
        }
        double progress = Math.Clamp((Environment.TickCount64 - alignment.RevealStarted) / 150d, 0, 1);
        double eased = 1 - Math.Pow(1 - progress, 3);
        var frame = alignment.Target.Offset(0, -(int)Math.Round((1 - eased) * alignment.Slide));
        alignment.LastFrame = frame;
        Move(window, frame);
        if (progress < 1)
        {
            int shown = (int)Math.Round(clip.Height * eased);
            TaskbarRegion.Clip(window, clip with { Bottom = clip.Top + shown });
            return;
        }
        alignment.RevealStarted = 0;
        if (alignment.KeepClip) TaskbarRegion.Clip(window, clip);
        else TaskbarRegion.Release(window);
    }

    private static bool TaskbarFocusedAwayFromEdge()
    {
        var foreground = Native.GetForegroundWindow();
        if (Native.Class(foreground) is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd") || !Native.GetCursorPos(out var pointer)) return false;
        var monitor = Native.MonitorFromWindow(foreground, 2);
        var screen = screens.FirstOrDefault(item => item.Handle == monitor);
        return screen is not null && pointer.Y < screen.Bounds.Bottom - screen.Pixels(5);
    }

    private static void ParkTaskbar(bool clip = true)
    {
        if (Environment.TickCount64 >= nextScreenRefresh)
        {
            screens = Native.Displays();
            nextScreenRefresh = Environment.TickCount64 + 1200;
        }
        foreach (var className in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        foreach (var shell in ByClass(className))
        {
            if (!Native.GetWindowRect(shell, out var rect) || rect.Width <= rect.Height * 2) continue;
            var monitor = Native.MonitorFromWindow(shell, 2);
            var display = screens.FirstOrDefault(item => item.Handle == monitor);
            if (display is null || rect.Top >= display.Bounds.Bottom - 2 || rect.Bottom < display.Bounds.Bottom - 4) continue;
            if (clip && TaskbarRegion.Hide(shell)) continue;
            Move(shell, rect.Offset(0, display.Bounds.Bottom - 2 - rect.Top));
        }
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
        allowUntil = 0;
    }

    private static void RestoreIfOwned(nint handle, Alignment alignment)
    {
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
