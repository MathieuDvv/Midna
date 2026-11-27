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
            return TaskbarRegion.Guard(process);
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
            using var restore = new TaskbarLease(directory);
            new GlazeGaps(new GlazeLayout()).Restore();
            WindowsLockShortcut.RestorePolicy();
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
    private readonly GlazeGaps glazeGaps;
    private readonly OverlayApps overlayApps;
    private readonly TaskbarLease taskbar;
    private Timer? timer;
    private int tickPending;
    private readonly DispatcherTimer layoutTimer = new(DispatcherPriority.Loaded) { Interval = TimeSpan.FromMilliseconds(145) };
    private readonly Dictionary<string, (MenuBar Bar, AppBar Reservation)> bars = new(StringComparer.OrdinalIgnoreCase);
    private readonly FloatingDock dock;
    private readonly AppBar dockReservation;
    private readonly bool preview;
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
    private readonly EventWaitHandle reloadRequest = new(false, EventResetMode.AutoReset, "Local\\WinOS.Reload");
    private readonly EventWaitHandle appearanceRequest = new(false, EventResetMode.AutoReset, "Local\\WinOS.Appearance");
    private readonly EventWaitHandle lockRequest = new(false, EventResetMode.AutoReset, "Local\\WinOS.Lock");
    private readonly LockScreen lockScreen;
    private Errands? errands;
    private RupeeWindow? rupeeWindow;
    private readonly DesktopWidgets desktopWidgets;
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
    private Task<bool>? discordSharingRead;
    private bool discordSharing;
    private long nextPrivacyRead;
    private bool readingPrivacy;
    private long nextApps, nextTray, nextDisplays, leaveTime;
    private DateTime clockTick;
    private bool trayBusy, running, disposed;
    private CancellationTokenSource? menuRead;
    private int menuReadAttempts;
    private long nextMenuRead;
    private bool savedAutoHide;
    private WindowsKeyHook? keyboard;
    private bool searchNeedsFallback;
    private long nextOverlayRefresh;
    private bool useGlazeGaps;
    private nint fullscreenMonitor;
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
        Theme.SelectFont(preferences.UseGeistSans);
        filePreview = new ExplorerFilePreview(app.Dispatcher);
        savedAutoHide = preferences.AutoHideDock;
        taskbar = new TaskbarLease(directory);
        glazeGaps = new GlazeGaps(glaze);
        overlayApps = new OverlayApps(apps, preferences, glaze);
        dock = new FloatingDock(apps, preferences, Save, ShowSettings, overlayApps.Excludes, settingsFile);
        if (!preview) dock.UseDesktopLayout(glaze);
        dockReservation = new AppBar(ScheduleLayout);
        lockScreen = new LockScreen(preferences) { WindowsSignInFinished = () => { if (lockShortcut is not null) WindowsLockShortcut.DisablePolicy(); } };
        desktopWidgets = new DesktopWidgets(preferences, Save, page => ShowSettings(page));
        layoutTimer.Tick += (_, _) => { layoutTimer.Stop(); Layout(); };
    }

    internal void Start()
    {
        running = true;
        SystemEvents.SessionSwitch += RupeeSessionSwitched;
        previewWindow = new FilePreviewConnection(app.Dispatcher, AppContext.BaseDirectory);
        previewWindow.LauncherMessage = ReceiveSearch;
        ConfigureSearch();
        ConfigureRupee();
        cameraActivity = Task.Run(CameraActivityMonitor.Start);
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
        RefreshApps();
        Layout();
        UpdateKeyboard();
        ApplyAppearance();
        desktopWidgets.Sync();
        Tick();
        timer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref tickPending, 1) != 0) return;
            app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                try { Tick(); }
                finally { Volatile.Write(ref tickPending, 0); }
            }));
        }, null, 90, 90);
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
                (target, selection) => PresentRupee(target, toggle: selection is null, selection));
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
        if (changed) ScheduleLayout();
    }

    private void Layout()
    {
        if (!running) return;
        UpdateReservations(!searchDockHidden && (!preferences.AutoHideDock || dock.IsVisible));
        bool moved = false;
        foreach (var (bar, reservation) in bars.Values)
        {
            if (bar.Display.Handle == fullscreenMonitor) continue;
            var work = Native.WorkArea(bar.Display);
            var area = useGlazeGaps ? work with { Bottom = MenuBarSlotBottom(bar.Display, work) } :
                reservation.Reserve(bar.Display, bar.Display.Pixels(BarHeight), bottom: false);
            moved |= Native.Handle(bar) == 0 || !Native.GetWindowRect(Native.Handle(bar), out var current) || current != area;
            bar.Place(area);
            if (!bar.IsVisible) { bar.Show(); bar.Place(area); }
            AlignBar(bar, area);
        }
        if (primary is not { } display) { HideDock(immediate: true); return; }
        if (display.Handle != fullscreenMonitor && (!preferences.AutoHideDock || dock.IsVisible && !dock.SlidingOut))
        {
            moved |= ShowDock(display);
        }
        RefreshOverlays();
        if (moved) glaze.RefreshSoon();
    }

    private int MenuBarSlotBottom(Native.Display display, Native.Rect work)
    {
        if (workspaceEdges.TryGetValue(display.Handle, out var workspace) &&
            workspace.Top > work.Top && workspace.Top < work.Bottom)
            return workspace.Top;
        return work.Top + Math.Clamp(glazeGaps.TopSpace(display), 1, Math.Max(1, work.Height));
    }

    private bool ShowDock(Native.Display display)
    {
        if (searchDockHidden || display.Handle == fullscreenMonitor) return false;
        UpdateReservations(reserveDock: true);
        var work = Native.WorkArea(display);
        var area = useGlazeGaps ? work with { Top = work.Bottom - display.Pixels(FloatingDock.ReservedDip) } :
            dockReservation.Reserve(display, display.Pixels(FloatingDock.ReservedDip), bottom: true);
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
            UpdateReservations(reserveDock: false);
            glaze.RefreshSoon();
        }
    }

    private void Tick()
    {
        if (!running) return;
        if (settingsRequest.WaitOne(0)) ShowSettings();
        if (menuRequest.WaitOne(0)) ToggleLauncher();
        if (lockRequest.WaitOne(0)) ShowLockScreen();
        var tick = Environment.TickCount64;
        var now = DateTime.Now;
        if (tick >= nextWidgetTick)
        {
            nextWidgetTick = tick + 1000;
            if (!lockScreen.IsLocked && WidgetCatalog.Refresh(settingsFile))
            {
                desktopWidgets.Sync();
                UpdateDockApps();
            }
            lockScreen.Update(now);
            desktopWidgets.Update(now);
            if (!preview) errands?.CheckSchedule(now);
        }
        // While locked, leave the bars, the dock and overlay apps alone under the lock screen.
        if (lockScreen.IsLocked) return;
        if (tick >= nextPrivacyRead && !readingPrivacy)
        {
            nextPrivacyRead = tick + 1000;
            ReadPrivacy();
        }
        UpdateFullscreen();
        bool hasPointer = Native.GetCursorPos(out var pointer);
        dock.FollowPreviewPointer(hasPointer ? pointer : null, tick);
        if (now.Minute != clockTick.Minute || now.Hour != clockTick.Hour || now.Date != clockTick.Date)
        {
            clockTick = now;
            foreach (var (bar, _) in bars.Values) bar.UpdateTime();
        }
        if (tick >= nextDisplays)
        {
            nextDisplays = tick + 2200;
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
            if (!preview && useGlazeGaps != glaze.IsRunning) ScheduleLayout();
            RefreshWorkspaceEdges();
        }
        if (tick >= nextApps)
        {
            nextApps = tick + 575;
            RefreshApps();
        }
        if (tick >= nextOverlayRefresh) RefreshOverlays();
        if (tick >= nextTray)
        {
            nextTray = tick + 3500;
            ReadTray();
        }
        ReadForeground();
        if (searchDockHidden || !preferences.AutoHideDock || primary is not { } display || display.Handle == fullscreenMonitor ||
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

    private void UpdateFullscreen()
    {
        var window = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(window, out uint process);
        if (process == Environment.ProcessId) return;
        nint next = 0;
        const uint owner = 4;
        for (var candidate = window; candidate != 0; candidate = Native.GetWindow(candidate, owner))
        {
            var monitor = Native.MonitorFromWindow(candidate, 0);
            var display = bars.Values.FirstOrDefault(pair => pair.Bar.Display.Handle == monitor).Bar?.Display;
            if (display is null || !glazeFullscreenWindows.Contains(candidate) && !Native.IsFullscreen(candidate, display)) continue;
            next = monitor;
            break;
        }
        if (next == fullscreenMonitor) return;

        var previous = fullscreenMonitor;
        fullscreenMonitor = next;
        foreach (var (bar, _) in bars.Values)
            if (bar.Display.Handle == next) bar.HideForFullscreen();
        if (primary?.Handle == next)
        {
            dock.StopEffects();
            if (dock.IsVisible) dock.Hide();
            leaveTime = 0;
        }
        else if (primary?.Handle == previous && preferences.AutoHideDock)
            HideDock(immediate: true);
        Layout();
    }

    private async void RefreshWorkspaceEdges()
    {
        if (readingWorkspaceEdges) return;
        readingWorkspaceEdges = true;
        try
        {
            var layout = await glaze.ReadWorkspaceLayout();
            if (disposed) return;
            var previous = workspaceEdges;
            workspaceEdges = layout.Edges;
            glazeFullscreenWindows = layout.FullscreenWindows;
            foreach (var (bar, _) in bars.Values)
            {
                nint monitor = bar.Display.Handle;
                int? oldTop = previous.TryGetValue(monitor, out var old) ? old.Top : null;
                int? newTop = workspaceEdges.TryGetValue(monitor, out var next) ? next.Top : null;
                if (useGlazeGaps && oldTop != newTop) ScheduleLayout();
                if (Native.GetWindowRect(Native.Handle(bar), out var area)) AlignBar(bar, area);
            }
        }
        finally { readingWorkspaceEdges = false; }
    }

    private void AlignBar(MenuBar bar, Native.Rect area)
    {
        var (left, right) = glazeGaps.HorizontalInsets(bar.Display);
        if (workspaceEdges.TryGetValue(bar.Display.Handle, out var workspace))
        {
            left = bar.Display.Dips(Math.Max(0, workspace.Left - area.Left));
            right = bar.Display.Dips(Math.Max(0, area.Right - workspace.Right));
        }
        // Keep the first and last glyph a little inside the actual tiled frame, including single-window gaps.
        bar.AlignWithWindows(left + 8, right + 8);
    }

    private void UpdateReservations(bool reserveDock)
    {
        bool next = !preview && primary is { } display &&
            glazeGaps.TryApply(BarHeight, (display.Handle == fullscreenMonitor ? dockSlot != default : reserveDock)
                ? FloatingDock.ReservedDip : 0, display.Dpi);
        if (next == useGlazeGaps) return;
        useGlazeGaps = next;
        if (next)
        {
            dockReservation.Release();
            foreach (var (_, reservation) in bars.Values) reservation.Release();
        }
        else glazeGaps.Restore();
        ScheduleLayout();
    }

    private void RefreshOverlays()
    {
        if (preview) { nextOverlayRefresh = long.MaxValue; return; }
        if (lockScreen.IsLocked) return;
        nextOverlayRefresh = Environment.TickCount64 + 350;
        var handles = bars.Values.Where(pair => pair.Bar.IsVisible).Select(pair => Native.Handle(pair.Bar)).ToHashSet();
        if (dock.IsVisible) handles.Add(Native.Handle(dock));
        overlayApps.Refresh(handles);
    }

    private void RefreshApps()
    {
        windows = apps.Windows();
        if (!preview) windowCorners.Update(windows);
        UpdateDockApps();
    }

    private void UpdateDockApps()
    {
        if (!dock.UpdateApps(windows, focused)) return;
        if (dock.IsVisible && !dock.SlidingOut && primary is { } display && display.Handle != fullscreenMonitor)
            ShowDock(display);
        else ScheduleLayout();
    }

    private async void ReadForeground()
    {
        var handle = Native.GetForegroundWindow();
        if (handle == 0) return;
        if (focused?.Handle != handle)
        {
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

        if (focused is not { } window || AppMenus.IsMidnaSettings(window) || menuRead is not null ||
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
        if (window is not null && !menus.Any(AppMenus.IsAppCommand))
            activeMenus = AppMenus.Shortcuts(window).Concat(menus).ToArray();
        if (window is not null && !activeMenus.Any(entry => entry.Enabled && AppMenus.IsWindowMenu(entry)))
            activeMenus = activeMenus.Concat([new MenuEntry("Window", Children: AppMenus.WindowMenu(window))]).ToArray();
        foreach (var (bar, _) in bars.Values) bar.UpdateApp(window, activeMenus);
        UpdateDockApps();
    }

    private async void ReadPrivacy()
    {
        readingPrivacy = true;
        try
        {
            // Keep a slow Discord accessibility provider from delaying the device indicators.
            if (discordSharingRead is not { IsCompleted: false })
            {
                discordSharing = discordSharingRead is { IsCompletedSuccessfully: true } && discordSharingRead.Result;
                discordSharingRead = Task.Run(DesktopPrivacy.DiscordScreenSharing);
            }
            var camera = cameraActivity;
            bool sharing = discordSharing;
            var current = await Task.Run(() => DesktopPrivacy.Read(
                camera is { IsCompletedSuccessfully: true } && camera.Result?.Active == true, sharing));
            if (disposed || lockScreen.IsLocked) return;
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
        desktopWidgets.Sync();
        ConfigureSearch();
        ConfigureRupee();
        UpdateKeyboard();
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
        RefreshApps();
        RefreshOverlays();
        ScheduleLayout();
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
        filePreview.Cancel();
        dock.DismissPreviews();
        rupeeWindow?.Hide();
        foreach (var (bar, _) in bars.Values) if (bar.LauncherOpen) bar.ToggleLauncher();
        lockScreen.Lock();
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
        ShellFlyouts.KeepTaskbarHidden = !preview && preferences.HideNativeTaskbar && taskbar.Hide();
        if (preview || !preferences.HideNativeTaskbar) taskbar.Restore();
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
        quitWait?.Unregister(null);
        searchWait?.Unregister(null);
        reloadWait?.Unregister(null);
        appearanceWait?.Unregister(null);
        timer?.Dispose();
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
        windowCorners.Dispose();
        dock.StopEffects();
        dock.RestoreWidgets();
        reloadRequest.Dispose();
        appearanceRequest.Dispose();
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        app.SessionEnding -= EndSession;
        dockReservation.Dispose();
        foreach (var (_, reservation) in bars.Values) reservation.Dispose();
        if (!preview) glazeGaps.Restore();
        taskbar.Dispose();
        glaze.RefreshNow();
    }
}
