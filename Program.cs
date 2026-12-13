using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Midna;

internal static class Program
{
    [STAThread]
    internal static int Main(string[] args)
    {
        if (args is ["--taskbar-region-guard", var owner] && int.TryParse(owner, out var process) && process > 0)
        {
            int guarded = TaskbarRegion.Guard(process);
            GamingBoost.Recover(AppContext.BaseDirectory, process);
            return guarded;
        }
        if (args is [FrameRateHelper.Argument, var pipe, var midna] && int.TryParse(midna, out var helperOwner) && helperOwner > 0)
            return FrameRateHelper.Run(pipe, helperOwner);
        var directory = AppContext.BaseDirectory;
        try
        {
            bool preview = args.Contains("--preview", StringComparer.OrdinalIgnoreCase);
            int result = Run(args, directory, preview, out bool reload);
            if (result == 0 && reload) Restart(directory, preview);
            return result;
        }
        catch (Exception error)
        {
            GamingBoost.Recover(directory, Environment.ProcessId);
            try { File.WriteAllText(Path.Combine(directory, "Midna-error.log"), error.ToString()); }
            catch (Exception fileError) when (fileError is IOException or UnauthorizedAccessException) { }
            return 1;
        }
    }

    private static int Run(string[] args, string directory, bool preview, out bool reload)
    {
        reload = false;
        using var instance = new Mutex(true, "Local\\WinOS.Desktop", out bool first);
        if (args.Contains("--restore-taskbar", StringComparer.OrdinalIgnoreCase))
        {
            if (!first) return 2;
            TaskbarRegion.RecoverTaskbars();
            using var restore = new TaskbarLease(directory);
            new GlazeGaps(new GlazeLayout()).Restore();
            WindowsLockShortcut.RestorePolicy();
            GamingBoost.Recover(directory);
            return 0;
        }
        bool openSettings = args.Contains("--settings", StringComparer.OrdinalIgnoreCase);
        bool openMenu = args.Contains("--menu", StringComparer.OrdinalIgnoreCase);
        bool openSearch = args.Contains("--search", StringComparer.OrdinalIgnoreCase);
        bool quit = args.Contains("--quit", StringComparer.OrdinalIgnoreCase);
        bool openLock = args.Contains("--lock", StringComparer.OrdinalIgnoreCase);
        using var lockRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Lock");
        using var settingsRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Settings");
        using var menuRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Menu");
        using var searchRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Search");
        using var quitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Quit");
        if (!first || quit)
        {
            if (!first && quit) quitRequest.Set();
            else if (!first && openSettings) settingsRequest.Set();
            else if (!first && openMenu) menuRequest.Set();
            else if (!first && openSearch) searchRequest.Set();
            else if (!first && openLock) lockRequest.Set();
            return 0;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        bool restartRequested = false;
        using var desktop = new DesktopShell(app, directory, preview, settingsRequest, menuRequest, quitRequest, () =>
        {
            restartRequested = true;
            app.Shutdown();
        });
        app.Startup += (_, _) =>
        {
            desktop.Start();
            if (openSettings) desktop.ShowSettings();
            else if (openMenu) menuRequest.Set();
            else if (openSearch) searchRequest.Set();
            if (openLock) lockRequest.Set();
        };
        int result = app.Run();
        reload = restartRequested;
        return result;
    }

    private static void Restart(string directory, bool preview)
    {
        string executable = Environment.ProcessPath ?? Path.Combine(directory, "Midna.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        if (preview) start.ArgumentList.Add("--preview");
        using var process = Process.Start(start);
    }
}

internal sealed partial class DesktopShell : IDisposable
{
    private readonly Application app;
    private readonly string settingsFile;
    private readonly Preferences preferences;
    private readonly DesktopApps apps = new();
    private readonly GlazeLayout glaze = new();
    private readonly WindowCorners windowCorners = new();
    private readonly GamingMode gamingMode = new();
    private GamingModeToast? gamingToast;
    private readonly ParsecWindows parsecWindows;
    private readonly OverlayApps overlayApps;
    private readonly TaskbarLease taskbar;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private readonly DesktopWindowEvents windowEvents;
    private readonly List<RegisteredWaitHandle> commandWaits = [];
    private bool foregroundQueued, appsDirty = true, overlaysDirty = true;
    private long nextEventScan, nextOverlayEventScan;
    private readonly DispatcherTimer layoutTimer = new(DispatcherPriority.Loaded) { Interval = TimeSpan.FromMilliseconds(145) };
    private readonly Dictionary<string, (MenuBar Bar, AppBar Reservation)> bars = new(StringComparer.OrdinalIgnoreCase);
    private readonly FloatingDock dock;
    private readonly AppBar dockReservation;
    private readonly bool preview;
    private readonly bool lowMemoryMode;
    private readonly ExplorerFilePreview filePreview;
    private FilePreviewConnection? previewWindow;
    private readonly EventWaitHandle searchRequest = new(false, EventResetMode.AutoReset, "Local\\WinOS.Search");
    private readonly EventWaitHandle settingsRequest, menuRequest, quitRequest;
    private readonly Action restart;
    private RegisteredWaitHandle? quitWait;
    private RegisteredWaitHandle? searchWait;
    private RegisteredWaitHandle? reloadWait;
    private RegisteredWaitHandle? appearanceWait;
    private Native.Display? primary;
    private Native.Rect dockArea;
    private Native.Rect dockSlot;
    private nint explorer;
    private nint lastForegroundProbe;
    private long nextForegroundProbe;
    private readonly EventWaitHandle reloadRequest = new(false, EventResetMode.AutoReset, "Local\\WinOS.Reload");
    private readonly EventWaitHandle appearanceRequest = new(false, EventResetMode.AutoReset, "Local\\WinOS.Appearance");
    private readonly EventWaitHandle lockRequest = new(false, EventResetMode.AutoReset, "Local\\WinOS.Lock");
    private readonly LockScreen lockScreen;
    private Errands? errands;
    private RupeeWindow? rupeeWindow;
    private readonly DesktopWidgets desktopWidgets;
    private readonly DesktopDisplayTarget displayTarget;
    private long nextWidgetTick;
    private (double Strength, bool AutoHide) appliedAcrylic = (-1, false);
    private WindowsLockShortcut? lockShortcut;
    private DesktopWindow? focused;
    private IReadOnlyList<MenuEntry> activeMenus = [];
    private IReadOnlyList<DesktopWindow> windows = [];
    private IReadOnlyList<TrayIcon> tray = [];
    private DesktopNetwork network;
    private DesktopPrivacy privacy;
    private Task<CameraActivityMonitor?>? cameraActivity;
    private Task<string?>? discordSharingRead;
    private string? discordSharing;
    private long nextPrivacyRead;
    private bool readingPrivacy;
    private long nextApps, nextTray, nextDisplays, leaveTime;
    private bool readingApps;
    private Task<bool>? restartStatus;
    private long nextRestartStatus;
    private bool lastRestartPending;
    private DateTime clockTick;
    private bool trayBusy, running, disposed;
    private CancellationTokenSource? menuRead;
    private int menuReadAttempts;
    private long nextMenuRead;
    private bool savedAutoHide;
    private WindowsKeyHook? keyboard;
    private bool searchNeedsFallback;
    private long nextOverlayRefresh;
    // Monitors showing a fullscreen window, each with the window that covers it.
    private Dictionary<nint, nint> fullscreenMonitors = [], fullscreenScratch = [];
    private HashSet<nint> gamingMonitors = [], gamingScratch = [];
    private int BarHeight => preferences.CompactMenuBar ? MenuBar.CompactHeightDip : MenuBar.HeightDip;
    private bool readingWorkspaceEdges;
    private IReadOnlyDictionary<nint, (int Left, int Top, int Right)> workspaceEdges = new Dictionary<nint, (int, int, int)>();
    private HashSet<nint> glazeFullscreenWindows = [];

    internal DesktopShell(Application app, string directory, bool preview, EventWaitHandle settingsRequest, EventWaitHandle menuRequest,
        EventWaitHandle quitRequest, Action restart)
    {
        this.app = app;
        this.preview = preview;
        this.settingsRequest = settingsRequest;
        this.menuRequest = menuRequest;
        this.quitRequest = quitRequest;
        this.restart = restart;
        settingsFile = Path.Combine(directory, "settings.json");
        WidgetCatalog.Refresh(settingsFile);
        try { preferences = Preferences.Load(settingsFile); }
        catch (JsonException) { preferences = new Preferences(); }
        lowMemoryMode = preferences.LowMemoryMode;
        Theme.SelectFont(preferences.UseGeistSans);
        parsecWindows = new ParsecWindows(preferences, Save);
        filePreview = new ExplorerFilePreview(app.Dispatcher);
        savedAutoHide = preferences.AutoHideDock;
        taskbar = new TaskbarLease(directory);
        overlayApps = new OverlayApps(apps, preferences, glaze);
        windowEvents = new DesktopWindowEvents(WindowChanged,
            handle => windows.Any(window => window.Handle == handle) || overlayApps.Tracks(handle));
        dock = new FloatingDock(apps, preferences, Save, ShowSettings, overlayApps.Excludes, settingsFile, parsecWindows);
        if (!preview) dock.UseDesktopLayout(glaze);
        dockReservation = new AppBar(ScheduleLayout);
        lockScreen = new LockScreen(preferences) { WindowsSignInFinished = () => { if (lockShortcut is not null) WindowsLockShortcut.DisablePolicy(); } };
        lockScreen.Unlocked += NotifyRupeeUnlocked;
        desktopWidgets = new DesktopWidgets(preferences, Save, page => ShowSettings(page), useAcrylic: !lowMemoryMode);
        displayTarget = new DesktopDisplayTarget(app.Dispatcher, apps, glaze, () => running && !lockScreen.IsLocked);
        layoutTimer.Tick += (_, _) => { layoutTimer.Stop(); Layout(); };
        timer.Tick += (_, _) => RunTick();
    }

    internal void Start()
    {
        running = true;
        // Midna now reserves its bar and dock in the Windows work area; undo gaps that older builds wrote to GlazeWM.
        if (!preview)
        {
            new GlazeGaps(glaze).Restore();
            glaze.StartBundled();
        }
        SystemEvents.SessionSwitch += RupeeSessionSwitched;
        previewWindow = new FilePreviewConnection(app.Dispatcher, AppContext.BaseDirectory, lowMemoryMode);
        if (DeferSearchWarmUp()) previewWindow.HoldWarmUp();
        previewWindow.LauncherMessage = ReceiveSearch;
        ConfigureSearch();
        ConfigureRupee();
        cameraActivity = Task.Run(CameraActivityMonitor.Start);
        if (!preview && Environment.ProcessPath is { } self) _ = Task.Run(() => RepairStartup(self));
        Listen(settingsRequest, () => ShowSettings());
        Listen(menuRequest, ToggleLauncher);
        Listen(lockRequest, ShowLockScreen);
        quitWait = ThreadPool.RegisterWaitForSingleObject(quitRequest, (_, _) =>
        {
            app.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (running) app.Shutdown();
            }));
        }, null, Timeout.Infinite, executeOnlyOnce: true);
        searchWait = ThreadPool.RegisterWaitForSingleObject(searchRequest, (_, _) =>
            app.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (running && preferences.SearchEnabled && !lockScreen.IsLocked) SystemActions.Search();
            })), null, Timeout.Infinite, executeOnlyOnce: false);
        reloadWait = ThreadPool.RegisterWaitForSingleObject(reloadRequest, (_, _) =>
            app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (running) ReloadSettings();
            })), null, Timeout.Infinite, executeOnlyOnce: false);
        appearanceWait = ThreadPool.RegisterWaitForSingleObject(appearanceRequest, (_, _) =>
            app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (!running) return;
                try
                {
                    preferences.AcrylicOpacity = Preferences.Load(settingsFile).AcrylicOpacity;
                    ApplyTintSettings();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            })), null, Timeout.Infinite, executeOnlyOnce: false);
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        app.SessionEnding += EndSession;
        explorer = Native.FindWindow("Shell_TrayWnd", null);
        ApplyNativeTaskbar();
        RefreshDisplays();
        nextRestartStatus = Environment.TickCount64 + 3000;
        Layout();
        UpdateKeyboard();
        ApplyAppearance();
        windowEvents.Start();
        StartGaming();
        ConfigureGamingMode();
        desktopWidgets.Sync();
        RunTick();
        timer.Start();
    }

    private void Listen(EventWaitHandle signal, Action command) =>
        commandWaits.Add(ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
            app.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (running) command();
            })), null, Timeout.Infinite, executeOnlyOnce: false));

    private void WindowChanged(bool foreground, bool topologyChanged)
    {
        appsDirty = overlaysDirty = true;
        if (topologyChanged) gamingMode.WindowChanged();
        if (!foreground || foregroundQueued || !running || lockScreen.IsLocked) return;
        foregroundQueued = true;
        _ = app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            foregroundQueued = false;
            if (!running || lockScreen.IsLocked) return;
            var handle = Native.GetForegroundWindow();
            UpdateFullscreen(handle);
            ReadForeground(handle);
        }));
    }

    private void RunTick()
    {
        long timing = ResponsivenessTrace.Log.Begin();
        try { Tick(); }
        finally { ResponsivenessTrace.Log.Mark("Shell", "UiTick", timing); }
    }

    private void EndSession(object? sender, SessionEndingCancelEventArgs args) => Dispose();

    private void DisplayChanged(object? sender, EventArgs args) => app.Dispatcher.BeginInvoke(() =>
    {
        if (disposed) return;
        RefreshDisplays();
        ScheduleLayout();
        desktopWidgets.Refresh();
    });

    private void ScheduleLayout()
    {
        if (!running) return;
        layoutTimer.Stop();
        layoutTimer.Start();
    }

    private void RefreshDisplays()
    {
        var displays = Native.Displays();
        bool changed = false;
        foreach (var key in bars.Keys.Where(key => displays.All(display => display.Device != key)).ToArray())
        {
            bars[key].Reservation.Dispose();
            rupeeWindow?.DismissFor(bars[key].Bar);
            bars[key].Bar.Close();
            bars.Remove(key);
            changed = true;
        }
        foreach (var display in displays)
        {
            if (bars.TryGetValue(display.Device, out var existing))
            {
                if (existing.Bar.Display != display)
                {
                    existing.Bar.Display = display;
                    existing.Bar.RefreshContrast();
                    changed = true;
                }
                continue;
            }
            var bar = new MenuBar(display, apps, preferences, Save, app.Shutdown, ShowSettings, restart,
                (target, selection) => PresentRupee(target, toggle: selection is null, selection), ParsecMenu, () => windows, () => restartStatus is { IsCompletedSuccessfully: true } ? restartStatus.Result : lastRestartPending);
            bar.UpdateRupee(errands?.Status);
            bar.UpdateRupeeDots(errands?.Inbox.Reverse().ToArray() ?? [], rupeeWindow?.SelectedRunId);
            bar.UpdateApp(focused, activeMenus);
            bar.UpdateTray(tray);
            bar.UpdateNetwork(network);
            bar.UpdatePrivacy(privacy);
            bars.Add(display.Device, (bar, new AppBar(ScheduleLayout)));
            changed = true;
        }
        var previousPrimary = primary;
        primary = displays.FirstOrDefault(display => display.IsPrimary) ?? displays.FirstOrDefault();
        if (primary != previousPrimary) { dockReservation.Release(); changed = true; }
        // With more than one display, clicking a display's empty desktop picks it for the next app window.
        displayTarget.Enable(!preview && displays.Count > 1);
        if (changed) ScheduleLayout();
    }

    private void Layout()
    {
        if (!running) return;
        bool moved = false;
        foreach (var (bar, reservation) in bars.Values)
        {
            if (gamingMonitors.Contains(bar.Display.Handle)) reservation.Release();
            if (IsShellHidden(bar.Display)) continue;
            // Reserve the bar in each display's work area so maximized windows and the tiling WM stay below it.
            var area = reservation.Reserve(bar.Display, bar.Display.Pixels(BarHeight), bottom: false);
            moved |= Native.Handle(bar) == 0 || !Native.GetWindowRect(Native.Handle(bar), out var current) || current != area;
            bar.Place(area);
            if (!bar.IsVisible) { bar.Show(); bar.Place(area); }
            AlignBar(bar, area);
        }
        if (primary is not { } display) { HideDock(immediate: true); return; }
        if (gamingMonitors.Contains(display.Handle)) HideDock(immediate: true);
        else if (!IsShellHidden(display) && (!preferences.AutoHideDock || dock.IsVisible && !dock.SlidingOut))
        {
            moved |= ShowDock(display);
        }
        RefreshOverlays();
        if (moved) glaze.RefreshSoon();
    }

    private bool IsShellHidden(Native.Display display) =>
        fullscreenMonitors.ContainsKey(display.Handle) || gamingMonitors.Contains(display.Handle);

    private bool ShowDock(Native.Display display)
    {
        if (searchDockHidden || IsShellHidden(display)) return false;
        var area = dockReservation.Reserve(display, display.Pixels(FloatingDock.ReservedDip), bottom: true);
        bool workAreaChanged = dockSlot != area;
        dockSlot = area;
        int width = dock.DesiredWidth(display);
        int left = area.Left + (area.Width - width) / 2;
        int bottom = area.Bottom - display.Pixels(FloatingDock.EdgeGapDip);
        dockArea = new Native.Rect(left, bottom - display.Pixels(FloatingDock.WindowHeightDip), left + width, bottom);
        dock.Reveal(dockArea, display.Pixels(FloatingDock.HeightDip + FloatingDock.EdgeGapDip));
        return workAreaChanged;
    }

    private void HideDock(bool immediate = false)
    {
        if (dock.IsVisible && !immediate && primary is { } display)
        {
            dock.Dismiss(display.Pixels(FloatingDock.HeightDip + FloatingDock.EdgeGapDip), Release);
            return;
        }
        dock.StopEffects();
        if (dock.IsVisible) dock.Hide();
        Release();

        void Release()
        {
            if (dockSlot == default) return;
            dockSlot = default;
            dockReservation.Release();
            glaze.RefreshSoon();
        }
    }

    private void Tick()
    {
        if (!running) return;
        var tick = Environment.TickCount64;
        var now = DateTime.Now;
        UpdateGaming(tick);
        if (tick >= nextWidgetTick)
        {
            nextWidgetTick = tick + 1000;
            if (!lockScreen.IsLocked && WidgetCatalog.Refresh(settingsFile))
            {
                desktopWidgets.Sync();
                UpdateDockApps();
            }
            lockScreen.Update(now);
            if (!gamingQuiet) desktopWidgets.Update(now);
            if (!preview)
            {
                errands?.CheckSchedule(now);
                PollRupeeTriggers();
                BackUpDaily();
            }
        }
        // While locked, leave the bars, the dock and overlay apps alone under the lock screen.
        if (lockScreen.IsLocked)
        {
            SetTickInterval(500);
            parsecWindows.HideControls();
            return;
        }
        if (tick >= nextPrivacyRead && !readingPrivacy)
        {
            nextPrivacyRead = tick + (gamingQuiet ? 3000 : 1000);
            ReadPrivacy();
        }
        var foreground = Native.GetForegroundWindow();
        UpdateFullscreen(foreground);
        var pointer = default(Native.Point);
        bool hasPointer = (dock.IsVisible || preferences.AutoHideDock || !preview && parsecWindows.HasFrames) &&
            Native.GetCursorPos(out pointer);
        bool nearDock = false;
        if (hasPointer && primary is { } pointerDisplay)
        {
            var displayBounds = pointerDisplay.Bounds;
            nearDock = pointer.X >= displayBounds.Left && pointer.X < displayBounds.Right &&
                pointer.Y >= (dockSlot == default ? displayBounds.Bottom : dockSlot.Bottom) - pointerDisplay.Pixels(180) &&
                pointer.Y < displayBounds.Bottom;
        }
        bool followDock = dock.NeedsPointerTracking || nearDock;
        SetTickInterval(followDock || !preview && parsecWindows.HasFrames ? 90 : gamingQuiet ? 750 : 250);
        if (followDock) dock.FollowPreviewPointer(hasPointer ? pointer : null, tick);
        if (now.Minute != clockTick.Minute || now.Hour != clockTick.Hour || now.Date != clockTick.Date)
        {
            clockTick = now;
            foreach (var (bar, _) in bars.Values) bar.UpdateTime();
        }
        if (tick >= nextDisplays)
        {
            nextDisplays = tick + (gamingQuiet ? 6600 : 2200);
            keyboard?.SetSpaceSwitch(!preview && glaze.IsRunning ? switchSpace ??= SwitchSpace : null);
            ConfigureSnapping();
            var shell = Native.FindWindow("Shell_TrayWnd", null);
            if (explorer != shell)
            {
                explorer = shell;
                foreach (var (_, reservation) in bars.Values) reservation.ExplorerRestarted();
                dockReservation.ExplorerRestarted();
                ApplyNativeTaskbar();
                ScheduleLayout();
            }
            RefreshDisplays();
            RefreshWorkspaceEdges();
        }
        ReadRestartStatus(tick);
        if (!readingApps && (tick >= nextApps || appsDirty && tick >= nextEventScan))
        {
            appsDirty = false;
            nextEventScan = tick + 500;
            nextApps = tick + (gamingQuiet ? 15_000 : windowEvents.Listening ? 5000 : 575);
            ReadApps();
        }
        if (!preview && parsecWindows.HasFrames) parsecWindows.FollowFrames(hasPointer ? pointer : null);
        if (tick >= nextOverlayRefresh || overlaysDirty && tick >= nextOverlayEventScan) RefreshOverlays();
        if (tick >= nextTray)
        {
            nextTray = tick + (gamingQuiet ? 15_000 : 3500);
            ReadTray();
        }
        ReadForeground(foreground);
        if (searchDockHidden || !preferences.AutoHideDock || primary is not { } display || IsShellHidden(display) ||
            !hasPointer) return;

        var bounds = display.Bounds;
        int center = bounds.Left + bounds.Width / 2;
        int target = Math.Max(display.Pixels(65), dock.DesiredWidth(display) / 2 + display.Pixels(20));
        int edge = preferences.HideNativeTaskbar && !preview ? bounds.Bottom : dockSlot != default ? dockSlot.Bottom : Math.Min(bounds.Bottom, bottomWithoutDock(display));
        bool reveal = Math.Abs(pointer.X - center) <= target && pointer.Y >= edge - display.Pixels(11) && pointer.Y < edge;
        bool overDock = dock.IsVisible && dock.PointerOverPlate(pointer, display);
        if (reveal || overDock || dock.PopupOpen)
        {
            leaveTime = 0;
            if ((!dock.IsVisible || dock.SlidingOut) && ShowDock(display)) { glaze.RefreshSoon(); RefreshOverlays(); }
        }
        else if (dock.IsVisible && !dock.SlidingOut)
        {
            if (leaveTime == 0) leaveTime = tick;
            if (tick - leaveTime > 550) HideDock();
        }

        int bottomWithoutDock(Native.Display area) => System.Windows.Forms.Screen.AllScreens
            .FirstOrDefault(screen => screen.DeviceName == area.Device)?.WorkingArea.Bottom ?? area.Bounds.Bottom;
    }

    private void SetTickInterval(int milliseconds)
    {
        var interval = TimeSpan.FromMilliseconds(milliseconds);
        if (timer.Interval != interval) timer.Interval = interval;
    }

    private void UpdateFullscreen(nint window)
    {
        Native.Display? DisplayOf(nint monitor)
        {
            foreach (var (bar, _) in bars.Values)
                if (bar.Display.Handle == monitor) return bar.Display;
            return null;
        }
        bool Covers(nint window, nint monitor) => Native.MonitorFromWindow(window, 0) == monitor && DisplayOf(monitor) is { } display &&
            (glazeFullscreenWindows.Contains(window) && Native.IsWindowVisible(window) && !Native.IsIconic(window) && !Native.IsCloaked(window) ||
                Native.IsFullscreen(window, display));

        // A fullscreen window keeps its display clear while it still covers it, even after focus moves to another display.
        var next = fullscreenScratch;
        next.Clear();
        foreach (var (monitor, covering) in fullscreenMonitors)
            if (Covers(covering, monitor)) next.Add(monitor, covering);
        Native.GetWindowThreadProcessId(window, out uint process);
        nint focusedMonitor = 0;
        if (window != 0 && process != Environment.ProcessId)
        {
            focusedMonitor = Native.MonitorFromWindow(window, 0);
            const uint owner = 4;
            nint covering = 0;
            for (var candidate = window; candidate != 0; candidate = Native.GetWindow(candidate, owner))
            {
                if (!Covers(candidate, Native.MonitorFromWindow(candidate, 0))) continue;
                covering = candidate;
                break;
            }
            if (covering != 0) next[focusedMonitor = Native.MonitorFromWindow(covering, 0)] = covering;
            // Focusing an ordinary window on a display returns the bar to that display.
            else next.Remove(focusedMonitor);
        }
        // GlazeWM fullscreen windows on displayed workspaces cover their display whether or not they have focus.
        foreach (var candidate in glazeFullscreenWindows)
        {
            var monitor = Native.MonitorFromWindow(candidate, 0);
            if (monitor != focusedMonitor && !next.ContainsKey(monitor) && Covers(candidate, monitor)) next[monitor] = candidate;
        }
        var nextGaming = gamingScratch;
        nextGaming.Clear();
        foreach (var (game, owner) in gamingMode.GameWindows)
        {
            if (Native.GetWindowThreadProcessId(game, out uint processId) == 0 || processId != owner ||
                !Native.IsWindowVisible(game) || Native.IsIconic(game) || Native.IsCloaked(game)) continue;
            var monitor = Native.MonitorFromWindow(game, 0);
            if (monitor != 0) nextGaming.Add(monitor);
        }

        var previous = fullscreenMonitors;
        var previousGaming = gamingMonitors;
        (fullscreenMonitors, fullscreenScratch) = (next, previous);
        (gamingMonitors, gamingScratch) = (nextGaming, previousGaming);
        bool gamingChanged = !nextGaming.SetEquals(previousGaming);
        if (!gamingChanged && SameFullscreenDisplays()) return;

        bool SameFullscreenDisplays()
        {
            if (next.Count != previous.Count) return false;
            foreach (var monitor in next.Keys)
                if (!previous.ContainsKey(monitor)) return false;
            return true;
        }

        foreach (var (bar, _) in bars.Values)
            if (IsShellHidden(bar.Display) && bar.IsVisible) bar.HideForFullscreen();
        if (primary is { } display)
        {
            if (!nextGaming.Contains(display.Handle) && next.ContainsKey(display.Handle))
            {
                dock.StopEffects();
                if (dock.IsVisible) dock.Hide();
            }
            else if (!nextGaming.Contains(display.Handle) && preferences.AutoHideDock &&
                (previous.ContainsKey(display.Handle) || previousGaming.Contains(display.Handle)))
                HideDock(immediate: true);
            if (IsShellHidden(display)) leaveTime = 0;
        }
        Layout();
        if (gamingChanged)
        {
            glaze.RefreshSoon();
            if (nextGaming.Count == 0) gamingToast?.Dismiss();
            else
            {
                foreach (var (bar, _) in bars.Values)
                {
                    if (!nextGaming.Contains(bar.Display.Handle) || previousGaming.Contains(bar.Display.Handle)) continue;
                    (gamingToast ??= new GamingModeToast()).Present(bar.Display);
                    break;
                }
            }
        }
    }

    private async void RefreshWorkspaceEdges()
    {
        if (readingWorkspaceEdges) return;
        readingWorkspaceEdges = true;
        try
        {
            var layout = await glaze.ReadWorkspaceLayout(preferences.ParsecAlwaysOnTop);
            if (disposed) return;
            workspaceEdges = layout.Edges;
            glazeFullscreenWindows = layout.FullscreenWindows;
            foreach (var (bar, _) in bars.Values)
                if (Native.GetWindowRect(Native.Handle(bar), out var area)) AlignBar(bar, area);
            if (!preview && layout.ParsecWindowsToFloat.Count > 0)
            {
                // The UI thread reads saved bounds before the GlazeWM commands leave it.
                var floating = layout.ParsecWindowsToFloat;
                var bounds = floating.ToDictionary(window => window.Id, window => window.NeedsFloating ? parsecWindows.SavedBounds(window.Handle) : null);
                await glaze.FloatParsec(floating, preferences.ParsecAlwaysOnTop, handle =>
                    bounds.GetValueOrDefault(floating.First(window => window.Handle == handle).Id));
                if (disposed) return;
                // GlazeWM measures floating windows with its own border allowance: put each exactly where it was left.
                foreach (var window in floating.Where(window => window.NeedsFloating && bounds.GetValueOrDefault(window.Id) is not null))
                    parsecWindows.RestorePlacement(window.Handle);
            }
        }
        finally { readingWorkspaceEdges = false; }
    }

    private void AlignBar(MenuBar bar, Native.Rect area)
    {
        // Match GlazeWM's default 5px outer gap until its workspace edges are known.
        double left = 5, right = 5;
        if (workspaceEdges.TryGetValue(bar.Display.Handle, out var workspace))
        {
            left = bar.Display.Dips(Math.Max(0, workspace.Left - area.Left));
            right = bar.Display.Dips(Math.Max(0, area.Right - workspace.Right));
        }
        // Keep the first and last glyph a little inside the actual tiled frame, including single-window gaps.
        bar.AlignWithWindows(left + 8, right + 8);
    }

    private void RefreshOverlays()
    {
        if (preview) { overlaysDirty = false; nextOverlayRefresh = long.MaxValue; return; }
        if (lockScreen.IsLocked) return;
        overlaysDirty = false;
        long now = Environment.TickCount64;
        nextOverlayEventScan = now + 350;
        nextOverlayRefresh = now + (windowEvents.Listening ? 3200 : 350);
        var handles = bars.Values.Where(pair => pair.Bar.IsVisible).Select(pair => Native.Handle(pair.Bar)).ToHashSet();
        if (dock.IsVisible) handles.Add(Native.Handle(dock));
        overlayApps.Refresh(handles);
    }

    private async void ReadApps()
    {
        if (readingApps) return;
        readingApps = true;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                long timing = ResponsivenessTrace.Log.Begin();
                var result = apps.Windows();
                ResponsivenessTrace.Log.Mark("Shell", "WindowEnumeration", timing);
                return result;
            });
            if (disposed || lockScreen.IsLocked) return;
            bool changed = !windows.SequenceEqual(snapshot);
            if (changed) windows = snapshot;
            if (changed && !preview) WatchRupeeApps(windows);
            if (!preview)
            {
                if (changed) windowCorners.Update(windows);
                // Parsec also needs to follow window state changes that do not alter the window list.
                parsecWindows.Update(windows);
            }
            if (changed) UpdateDockApps();
        }
        finally { readingApps = false; }
    }

    private void ReadRestartStatus(long tick)
    {
        if (restartStatus is { IsCompletedSuccessfully: true }) lastRestartPending = restartStatus.Result;
        if (tick < nextRestartStatus || restartStatus is { IsCompleted: false }) return;
        nextRestartStatus = tick + 60_000;
        restartStatus = Task.Run(UpdatePower.RestartPending);
    }

    private void UpdateDockApps()
    {
        if (!dock.UpdateApps(windows, focused)) return;
        if (dock.IsVisible && !dock.SlidingOut && primary is { } display && !IsShellHidden(display))
            ShowDock(display);
        else ScheduleLayout();
    }

    private async void ReadForeground(nint handle)
    {
        if (handle == 0) return;
        var now = Environment.TickCount64;
        if (handle != lastForegroundProbe) nextForegroundProbe = 0;
        lastForegroundProbe = handle;
        if (focused?.Handle != handle)
        {
            if (now < nextForegroundProbe) return;
            nextForegroundProbe = now + 500;
            var foreground = windows.FirstOrDefault(item => item.Handle == handle) ?? apps.Read(handle);
            if (foreground is not null && overlayApps.Excludes(foreground.AppKey)) return;
            if (foreground is null && (focused is null ||
                handle != Native.GetShellWindow() && Native.Class(handle) is not ("Progman" or "WorkerW"))) return;
            if (foreground is null) desktopWidgets.RepairDesktopLayer();
            focused = foreground;
            menuRead?.Cancel();
            menuReadAttempts = 0;
            nextMenuRead = 0;
            ShowAppMenus(foreground, []);
        }

        if (focused is not { } window || window.AppKey is ParsecApp.Key or StreamViewer.Key || AppMenus.IsMidnaSettings(window) || menuRead is not null ||
            Environment.TickCount64 < nextMenuRead) return;
        using var request = new CancellationTokenSource();
        menuRead = request;
        try
        {
            // A newly activated app can take time to publish its accessibility tree.
            var menus = await Task.Run(() => AppMenus.Read(window, request.Token));
            if (disposed || request.IsCancellationRequested) return;
            bool found = menus.Any(AppMenus.IsAppCommand);
            nextMenuRead = found ? long.MaxValue : ++menuReadAttempts switch
            {
                1 => Environment.TickCount64 + 400,
                2 => Environment.TickCount64 + 1200,
                _ => long.MaxValue
            };
            if (menus.Count > 0 && (found || menuReadAttempts == 1)) ShowAppMenus(window, menus);
        }
        finally { menuRead = null; }
    }

    private void ShowAppMenus(DesktopWindow? window, IReadOnlyList<MenuEntry> menus)
    {
        activeMenus = menus;
        bool streamWindow = window?.AppKey is ParsecApp.Key or StreamViewer.Key;
        if (streamWindow)
            activeMenus = [];
        else if (window is not null && !menus.Any(AppMenus.IsAppCommand))
            activeMenus = AppMenus.Shortcuts(window).Concat(menus).ToArray();
        if (window is not null && !streamWindow && !activeMenus.Any(entry => entry.Enabled && AppMenus.IsWindowMenu(entry)))
            activeMenus = activeMenus.Concat([new MenuEntry("Window", Children: AppMenus.WindowMenu(window))]).ToArray();
        foreach (var (bar, _) in bars.Values) bar.UpdateApp(window, activeMenus);
        UpdateDockApps();
    }

    private IReadOnlyList<MenuEntry> ParsecMenu() => focused?.AppKey == StreamViewer.Key ? StreamViewerMenu(focused) :
        parsecWindows.Menu(focused?.AppKey == ParsecApp.Key
        ? focused : windows.FirstOrDefault(window => window.AppKey == ParsecApp.Key && !Native.IsIconic(window.Handle))
            ?? windows.FirstOrDefault(window => window.AppKey == ParsecApp.Key));

    private async void ReadPrivacy()
    {
        readingPrivacy = true;
        try
        {
            // Keep a slow Discord accessibility provider from delaying the device indicators.
            if (discordSharingRead is not { IsCompleted: false })
            {
                discordSharing = discordSharingRead is { IsCompletedSuccessfully: true } ? discordSharingRead.Result : null;
                discordSharingRead = Task.Run(DesktopPrivacy.DiscordScreenSharing);
            }
            var camera = cameraActivity;
            string? sharing = discordSharing;
            var current = await Task.Run(() => DesktopPrivacy.Read(
                camera is { IsCompletedSuccessfully: true } ? camera.Result?.ActiveProcesses ?? [] : [], sharing));
            if (disposed || lockScreen.IsLocked || current == privacy) return;
            privacy = current;
            foreach (var (bar, _) in bars.Values) bar.UpdatePrivacy(privacy);
        }
        finally { readingPrivacy = false; }
    }

    private async void ReadTray()
    {
        if (trayBusy) return;
        trayBusy = true;
        try
        {
            var (icons, connection) = await Task.Run(() => (Tray.ReadAll(apps), DesktopConnectivity.Read()));
            if (disposed) return;
            tray = icons;
            network = connection;
            foreach (var (bar, _) in bars.Values)
            {
                bar.UpdateTray(icons);
                bar.UpdateNetwork(network);
            }
        }
        finally { trayBusy = false; }
    }

    private void Save()
    {
        try { preferences.Save(settingsFile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(error.Message, "Midna could not save your settings", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        ApplySettings();
    }

    /// <summary>The settings app saved settings.json; take its changes without writing the file back.</summary>
    private void ReloadSettings()
    {
        try { preferences.CopyFrom(Preferences.Load(settingsFile)); }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { return; }
        ApplySettings();
    }

    private void ApplySettings()
    {
        ApplyNativeTaskbar();
        ApplyAppearance();
        ConfigureGamingMode();
        desktopWidgets.Sync();
        ConfigureSearch();
        ConfigureRupee();
        UpdateKeyboard();
        ConfigureSnapping();
        foreach (var (bar, _) in bars.Values)
        {
            bar.UpdateTray(tray);
            bar.UpdateFeatureButtons();
            bar.RefreshContrast();
        }
        if (preferences.AutoHideDock != savedAutoHide)
        {
            savedAutoHide = preferences.AutoHideDock;
            if (savedAutoHide && !dock.PopupOpen) HideDock();
        }
        UpdateDockApps();
        if (!preview) parsecWindows.Update(windows);
        ReadApps();
        RefreshOverlays();
        ScheduleLayout();
    }

    private void ConfigureGamingMode()
    {
        gamingMode.Configure(!preview && preferences.GamingModeEnabled,
            preferences.GamingModeGames, preferences.GamingModeCloseApps, windowEvents.Listening);
        ConfigureOverlay();
    }

    private void ApplyAppearance()
    {
        SystemActions.LockScreen = preferences.MidnaLockScreen ? ShowLockScreen : null;
        if (!preview && preferences.MidnaLockScreen && preferences.ReplaceWindowsLock)
        {
            if (lockShortcut is null && WindowsLockShortcut.DisablePolicy()) lockShortcut = new WindowsLockShortcut(app.Dispatcher, ShowLockScreen);
        }
        else
        {
            lockShortcut?.Dispose();
            lockShortcut = null;
            // Also undoes a policy left behind if Midna stopped abruptly.
            WindowsLockShortcut.RestorePolicy();
        }
        SystemActions.OwnsWinL = lockShortcut is not null;
        ApplyTintSettings();
    }

    private void ApplyTintSettings()
    {
        double strength = preferences.AcrylicOpacity / 100.0;
        if (appliedAcrylic == (strength, preferences.AutoHideDock)) return;
        appliedAcrylic = (strength, preferences.AutoHideDock);
        Native.AcrylicStrength = strength;
        GlassSurface.Strength = strength;
        dock.SetAcrylicOpacity(preferences.AcrylicOpacity);
        previewWindow?.SetWidgetOpacity(preferences.AcrylicOpacity);
        dock.RefreshAcrylic();
    }

    private void ShowLockScreen()
    {
        if (!running) return;
        gamingToast?.Dismiss();
        filePreview.Cancel();
        dock.DismissPreviews();
        rupeeWindow?.Hide();
        foreach (var (bar, _) in bars.Values) if (bar.LauncherOpen) bar.ToggleLauncher();
        lockScreen.Lock();
    }

    private Action<bool>? switchSpace;
    private Task spaceSwitch = Task.CompletedTask;

    private void SwitchSpace(bool next)
    {
        // Run presses in order so quick repeats step one workspace each.
        spaceSwitch = spaceSwitch.ContinueWith(_ => glaze.FocusAdjacentWorkspace(next), TaskScheduler.Default).Unwrap();
    }

    private void UpdateKeyboard()
    {
        bool windowsMenu = !preview && preferences.WindowsKeyOpensMenu;
        bool fileGesture = !preview && preferences.HoldFilePreview;
        filePreview.Configure(fileGesture, (uint)preferences.FilePreviewKey);
        if (!preview)
        {
            keyboard ??= new WindowsKeyHook(app.Dispatcher, windowsMenu ? ToggleLauncher : null, FollowShellShortcut, filePreview.HandleKey,
                HandleSearchShortcut, ExpandSearchSnippet);
            keyboard.SetWindowsTap(windowsMenu ? ToggleLauncher : null);
            ConfigureSearchHotkey();
            return;
        }
        keyboard?.Dispose();
        keyboard = null;
        ConfigureSearchHotkey();
    }

    private void HandleSearchShortcut(bool released)
    {
        bool canSearch = running && preferences.SearchEnabled && SearchShortcutChoice.Resolve(preferences.SearchHotkey).Name == SearchShortcutChoice.Default && !lockScreen.IsLocked;
        if (!released)
        {
            searchNeedsFallback = canSearch && !SystemActions.TryMidnaSearch();
            return;
        }
        // The native fallback injects Win+S, so wait for the physical modifier to be released.
        if (searchNeedsFallback && canSearch && !SystemActions.TryMidnaSearch()) SystemActions.WindowsSearch();
        searchNeedsFallback = false;
    }

    private void ToggleLauncher()
    {
        if (!running) return;
        var opened = bars.Values.FirstOrDefault(pair => pair.Bar.LauncherOpen).Bar;
        if (opened is not null) { opened.ToggleLauncher(); return; }
        var current = Native.GetForegroundWindow();
        var monitor = current == 0 ? 0 : Native.MonitorFromWindow(current, 2);
        if (monitor == 0 && Native.GetCursorPos(out var point)) monitor = Native.MonitorFromPoint(point, 2);
        var target = bars.Values.FirstOrDefault(pair => pair.Bar.Display.Handle == monitor).Bar;
        (target ?? bars.Values.FirstOrDefault(pair => pair.Bar.Display.IsPrimary).Bar)?.ToggleLauncher();
    }

    private void ApplyNativeTaskbar()
    {
        bool hide = !preview && preferences.HideNativeTaskbar;
        if (hide) taskbar.Hide();
        ShellFlyouts.KeepTaskbarHidden = hide;
        if (!hide) taskbar.Restore();
    }

    private void FollowShellShortcut(ShellPanel panel)
    {
        if (!running) return;
        var active = Native.GetForegroundWindow();
        var display = active == 0 ? 0 : Native.MonitorFromWindow(active, 2);
        var bar = bars.Values.FirstOrDefault(pair => pair.Bar.Display.Handle == display).Bar ??
            bars.Values.FirstOrDefault(pair => pair.Bar.Display.IsPrimary).Bar;
        if (bar is not null) _ = bar.FollowShortcut(panel);
    }

    /// <summary>Opens the WinUI settings app, which edits settings.json and asks Midna to reload it.</summary>
    // A moved install leaves the sign-in task or Run entry naming the old Midna.exe, so Windows silently skips it.
    private static void RepairStartup(string executable)
    {
        try { Midna.Settings.Startup.Repair(executable); }
        catch (Exception error) when (Midna.Settings.Startup.IsRegistrationError(error) ||
            error is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
    }

    internal void ShowSettings(string? page = null)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "Settings", "Midna.Settings.exe");
        if (!File.Exists(executable))
        {
            MessageBox.Show($"Midna Settings is missing from {Path.GetDirectoryName(executable)}.", "Midna", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        start.ArgumentList.Add("--file");
        start.ArgumentList.Add(settingsFile);
        if (Environment.ProcessPath is { } midna && !Path.GetFileName(midna).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add("--midna");
            start.ArgumentList.Add(midna);
        }
        if (page is not null) { start.ArgumentList.Add("--page"); start.ArgumentList.Add(page); }
        if (preview) start.ArgumentList.Add("--preview");
        try { using var process = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception error)
        {
            MessageBox.Show(error.Message, "Midna could not open settings", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        menuRead?.Cancel();
        running = false;
        snapHotkeys?.Dispose();
        snapHotkeys = null;
        gamingMode.Dispose();
        StopGaming();
        gamingToast?.Dismiss();
        gamingToast?.Close();
        quitWait?.Unregister(null);
        searchWait?.Unregister(null);
        reloadWait?.Unregister(null);
        appearanceWait?.Unregister(null);
        foreach (var wait in commandWaits) wait.Unregister(null);
        windowEvents.Dispose();
        displayTarget.Dispose();
        timer.Stop();
        if (cameraActivity is { } camera)
            _ = Task.Run(async () => (await camera.ConfigureAwait(false))?.Dispose());
        layoutTimer.Stop();
        keyboard?.Dispose();
        SystemEvents.SessionSwitch -= RupeeSessionSwitched;
        alternateSearchHotkey?.Dispose();
        StopRupee();
        lockScreen.Dispose();
        filePreview.Dispose();
        searchMenus?.Cancel();
        launcherPreview?.Close();
        searchClipboard?.Dispose();
        searchSnippets?.Dispose();
        previewWindow?.Dispose();
        SystemActions.SearchShortcut = null;
        searchRequest.Dispose();
        lockShortcut?.Dispose();
        WindowsLockShortcut.RestorePolicy();
        desktopWidgets.Dispose();
        lockRequest.Dispose();
        ShellFlyouts.Stop();
        overlayApps.Dispose();
        parsecWindows.Dispose();
        streams?.Dispose();
        windowCorners.Dispose();
        dock.StopEffects();
        dock.RestoreWidgets();
        reloadRequest.Dispose();
        appearanceRequest.Dispose();
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        app.SessionEnding -= EndSession;
        dockReservation.Dispose();
        foreach (var (_, reservation) in bars.Values) reservation.Dispose();
        taskbar.Dispose();
        glaze.Stop();
        glaze.RefreshNow();
    }
}
