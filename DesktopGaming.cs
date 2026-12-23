using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Midna;

/// <summary>What Midna does while a game runs: quieter background work, reversible system boosts, and the performance overlay.</summary>
internal sealed partial class DesktopShell
{
    private GamingBoost? gamingBoost;
    private bool gamingQuiet, searchWarmPending;
    private string boostedGames = "";
    private long nextBoostRefresh;
    private PerformanceOverlay? performanceOverlay;
    private readonly PerformanceSampler overlayLoad = new();
    private GpuSampler? gpuSampler;
    private FrameRateClient? frameRate;
    private GlobalHotkey? overlayHotkey;
    private string? overlayHotkeyName;
    private DispatcherTimer? overlayTimer;
    private bool overlaySampling;
    private (bool Show, bool FrameRate)? overlayState;

    /// <summary>Whether to hold Search's warm-up until Midna knows no game is running.</summary>
    private bool DeferSearchWarmUp() => searchWarmPending = !preview && !lowMemoryMode && preferences.GamingModeEnabled;

    private void StartGaming()
    {
        if (preview) return;
        string directory = System.IO.Path.GetDirectoryName(settingsFile)!;
        // Undo what a Midna that stopped abruptly left boosted.
        GamingBoost.Recover(directory);
        gamingBoost = new GamingBoost(directory);
    }

    /// <summary>Follows the games Gaming Mode found, on each shell tick.</summary>
    private void UpdateGaming(long tick)
    {
        bool enabled = !preview && preferences.GamingModeEnabled;
        var games = enabled ? gamingMode.GameWindows : [];
        bool active = games.Count > 0 || enabled && fullscreenMonitors.Values.Any(CaptureWindowControl.IsFullscreen);
        if (active != gamingQuiet) SetGamingQuiet(active);
        if (searchWarmPending && !active && (!enabled || gamingMode.Scanned))
        {
            searchWarmPending = false;
            previewWindow?.ReleaseWarmUp();
        }
        if (gamingBoost is null) return;
        bool boost = games.Count > 0 && preferences.GamingModeBoost;
        var ids = boost ? games.Select(game => game.Process).Distinct().OrderBy(id => id).ToArray() : [];
        string key = string.Join(",", ids);
        if (key == boostedGames && (!boost || tick < nextBoostRefresh)) return;
        boostedGames = key;
        // Repeat while the game runs, to lower background apps that start later.
        nextBoostRefresh = tick + 10_000;
        if (boost) gamingBoost.Update(ids, preferences.GamingModeLowerApps ?? "");
        else gamingBoost.Release();
    }

    private void SetGamingQuiet(bool quiet)
    {
        gamingQuiet = quiet;
        Motion.Quiet = quiet;
        Wallpaper.Paused = quiet;
        if (quiet) dock.DismissPreviews();
    }

    private void ConfigureOverlay()
    {
        var choice = OverlayShortcutChoice.Resolve(preferences.PerformanceOverlayHotkey);
        string? hotkey = preview || choice.Key == 0 ? null : choice.Name;
        if (hotkey != overlayHotkeyName)
        {
            overlayHotkey?.Dispose();
            overlayHotkey = hotkey is null ? null : new GlobalHotkey("Midna performance overlay", choice.Modifiers, choice.Key, TogglePerformanceOverlay);
            overlayHotkeyName = hotkey;
        }

        bool show = !preview && preferences.PerformanceOverlay, frames = show && preferences.PerformanceOverlayFrameRate;
        var previous = overlayState;
        overlayState = (show, frames);
        if (!show)
        {
            overlayTimer?.Stop();
            performanceOverlay?.Dismiss();
            frameRate?.Dispose();
            frameRate = null;
            return;
        }
        performanceOverlay ??= new PerformanceOverlay();
        gpuSampler ??= new GpuSampler();
        if (!frames) { frameRate?.Dispose(); frameRate = null; }
        // The frame rate helper asks for administrator permission, so start it only when the person just turned
        // the overlay or its frame rate on, never by itself when Midna starts.
        else if (frameRate is null && previous is { } before && (!before.Show || !before.FrameRate))
        {
            frameRate = new FrameRateClient();
            frameRate.Start();
        }
        if (overlayTimer is null)
        {
            overlayTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            overlayTimer.Tick += (_, _) => SampleOverlay();
        }
        overlayTimer.Start();
        SampleOverlay();
    }

    private void TogglePerformanceOverlay()
    {
        if (!running) return;
        preferences.PerformanceOverlay = !preferences.PerformanceOverlay;
        Save();
    }

    private async void SampleOverlay()
    {
        if (overlaySampling || performanceOverlay is not { } overlay || gpuSampler is not { } gpu || !running) return;
        if (lockScreen.IsLocked) { overlay.Dismiss(); return; }
        var foreground = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(foreground, out uint process);
        // Midna's own menus keep reporting the app that was in front before them.
        if (process != 0 && process != Environment.ProcessId) frameRate?.Watch(process);
        overlaySampling = true;
        try
        {
            var load = overlayLoad;
            var (system, graphics) = await Task.Run(() => (load.ReadLoad(), gpu.Read()));
            if (disposed || !preferences.PerformanceOverlay) return;
            var frames = frameRate?.Latest;
            string status = !preferences.PerformanceOverlayFrameRate ? "Off" : frameRate?.Status switch
            {
                null => "Turn on again",
                FrameRateClient.State.Starting => "Starting…",
                FrameRateClient.State.Declined => "Not allowed",
                FrameRateClient.State.Failed => "Unavailable",
                _ => "—"
            };
            overlay.Update(new OverlayReading(system.Cpu, system.Used, system.Total, graphics.Load, graphics.VramUsed, graphics.VramTotal,
                graphics.Temperature, frames, status));
            var monitor = foreground == 0 ? 0 : Native.MonitorFromWindow(foreground, 2);
            var display = bars.Values.Select(pair => pair.Bar.Display).FirstOrDefault(item => item.Handle == monitor) ?? primary;
            if (display is null) return;
            // Keep clear of the menu bar where it shows.
            double top = IsShellHidden(display) ? 0 : BarHeight;
            overlay.Present(display, Math.Clamp(preferences.PerformanceOverlayCorner, 0, 3), top);
        }
        finally { overlaySampling = false; }
    }

    private void StopGaming()
    {
        overlayTimer?.Stop();
        overlayHotkey?.Dispose();
        overlayHotkey = null;
        frameRate?.Dispose();
        frameRate = null;
        performanceOverlay?.Close();
        if (!overlaySampling) gpuSampler?.Dispose();
        gamingBoost?.Dispose();
        gamingBoost = null;
        Motion.Quiet = false;
        Wallpaper.Paused = false;
    }
}
