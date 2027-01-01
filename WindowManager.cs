using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Midna;

internal enum WindowRole { Ignored, Tiled }

/// <summary>What the window manager asks Windows; tests replace it with pretend displays, spaces and windows.</summary>
internal class WindowSystem
{
    // Windows that look ordinary but belong to an overlay, or that games and Office show only for a moment.
    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "powertoys.poweraccent", "powertoys.peek.ui", "microsoft.cmdpal.ui", "lively", "falloutnv", "falloutnvlauncher", "zebar",
        "shellhost", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "textinputhost", "lockapp", "screenclippinghost"
    };
    private static readonly Dictionary<string, string> MainClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["excel"] = "XLMAIN", ["winword"] = "OpusApp", ["powerpnt"] = "PPTFrameClass"
    };
    private readonly VirtualDesktops spaces = new();
    private readonly Dictionary<uint, string> processes = [];

    /// <summary>Apps kept out of the arrangement, such as the user's overlay apps.</summary>
    internal Func<string, bool> Excludes { get; init; } = _ => false;

    internal virtual IReadOnlyList<Native.Display> Displays() => Native.Displays();
    internal virtual Native.Rect WorkArea(Native.Display display) => Native.WorkArea(display);
    internal virtual Guid Space() => VirtualDesktops.Current();
    internal virtual Guid? SpaceOf(nint window) => spaces.Of(window);
    internal virtual nint Foreground() => Native.GetForegroundWindow();
    internal virtual Native.Point? Pointer() => Native.GetCursorPos(out var point) ? point : null;
    internal virtual bool Held(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;

    /// <summary>Pinned on top or turned into a tool window: from then on it floats where it is.</summary>
    internal virtual bool Floats(nint window) => (Native.WindowStyle(window) & (Native.TopmostStyle | Native.ToolWindow)) != 0;

    /// <summary>The smallest visible size the app allows, or zero when it does not say.</summary>
    internal virtual (int Width, int Height) Minimum(nint window)
    {
        var limits = new SizeLimits();
        // 2: give up at once when the app is not responding.
        if (SendMessageTimeout(window, 0x0024, 0, ref limits, 2, 50, out _) == 0 || limits.MinWidth is < 0 or > 10_000 || limits.MinHeight is < 0 or > 10_000 ||
            Native.IsIconic(window) || !Native.GetWindowRect(window, out var outer) || !Native.TryVisibleBounds(window, out var visible)) return default;
        return (Math.Max(0, limits.MinWidth - (outer.Width - visible.Width)), Math.Max(0, limits.MinHeight - (outer.Height - visible.Height)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeLimits { internal int ReservedX, ReservedY, MaxWidth, MaxHeight, MaxX, MaxY, MinWidth, MinHeight, MaxTrackWidth, MaxTrackHeight; }
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, ref SizeLimits limits, uint flags, uint timeout, out nint result);

    internal virtual IReadOnlyList<nint> Windows()
    {
        var windows = new List<nint>();
        Native.EnumWindows((window, _) => { if (Native.IsWindowVisible(window)) windows.Add(window); return true; }, 0);
        return windows;
    }

    internal virtual WindowRole Role(nint window)
    {
        const int thickFrame = 0x00040000, child = 0x40000000;
        int style = Native.StandardWindowStyle(window), extended = Native.WindowStyle(window);
        if ((style & thickFrame) == 0 || (style & child) != 0 ||
            (extended & (Native.ToolWindow | Native.NoActivate | Native.TopmostStyle)) != 0 ||
            Native.GetWindow(window, 4) != 0 || window == Native.GetShellWindow()) return WindowRole.Ignored;
        // Windows cloaks a window on another space (2). Any other cloak means the app is suspended or still starting.
        if (Native.DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0 &&
            ((cloaked & 1) != 0 || SpaceOf(window) is null)) return WindowRole.Ignored;
        Native.GetWindowThreadProcessId(window, out uint process);
        if (process == 0 || process == Environment.ProcessId) return WindowRole.Ignored;
        string type = Native.Class(window);
        if (type is "MTY_Window" or "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow" or
            "BCNYXamlHostWindow" || StreamViewer.IsViewer(window)) return WindowRole.Ignored;
        if (!processes.TryGetValue(process, out string? name))
        {
            if (processes.Count > 256) processes.Clear();
            try { using var owner = Process.GetProcessById((int)process); name = owner.ProcessName; }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return WindowRole.Ignored; }
            processes[process] = name;
        }
        if (IgnoredProcesses.Contains(name) || Excludes(name.ToLowerInvariant()) ||
            MainClasses.TryGetValue(name, out string? main) && main != type) return WindowRole.Ignored;
        return Native.GetWindowRect(window, out var bounds) && (Native.IsIconic(window) || bounds.Width >= 160 && bounds.Height >= 120)
            ? WindowRole.Tiled : WindowRole.Ignored;
    }
}

/// <summary>
/// Midna's own window manager. Every display has a separate arrangement in every Windows space, so switching spaces never
/// moves a window: nothing on a space is touched while it is out of sight, and its places are kept as they were.
/// Runs on its own thread, so neither a slow app nor a busy shell can hold up the other.
/// </summary>
internal sealed partial class WindowManager : IDisposable
{
    internal const double GapDip = 5;
    private const double SmallestColumnDip = 480, SmallestRowDip = 320, SmallestTileDip = 160;
    private readonly record struct Place(Guid Space, string Display);

    private sealed class Managed(nint handle, uint process, uint thread)
    {
        internal nint Handle { get; } = handle;
        internal uint Process { get; } = process;
        internal uint Thread { get; } = thread;
        internal Place Home;
        internal Tile? Tile;
        internal bool Floating => Tile is null;
        /// <summary>Where it was last asked to be, and where it actually settled when it refuses that exact size.</summary>
        internal Native.Rect Target, Settled;
        internal int Attempts;
        internal long AttemptsSince;
        internal long StrayedSince;
        internal bool Refuses;
    }

    private readonly WindowSystem system;
    private readonly string? file;
    private readonly Dictionary<nint, Managed> windows = [];
    private readonly Dictionary<Place, TileTree> trees = [];
    private readonly Dictionary<Place, nint> lastFocus = [];
    private readonly Thread? thread;
    private Dispatcher dispatcher = null!;
    private DispatcherTimer? pending, poll;
    private WinEventProc? callback;
    private readonly List<nint> hooks = [];
    private IReadOnlyList<Native.Display> displays = [];
    private long displaysChanged;
    private Guid space, previousSpace;
    private bool first = true, dirty, stopped;
    private volatile bool paused;
    private volatile HashSet<nint> tiledNow = [];
    private const uint DockMoving = 0x0091;

    /// <param name="file">Remembers the arrangement across Midna restarts; null keeps nothing.</param>
    internal WindowManager(WindowSystem system, string? file, bool ownThread = true)
    {
        this.system = system;
        this.file = file;
        if (!ownThread) { dispatcher = Dispatcher.CurrentDispatcher; return; }
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Midna windows" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
    }

    internal void Start(bool shortcuts, bool barKeys) => Post(() =>
    {
        if (callback is not null) return;
        // Windows' own drag-to-edge snapping would fight the drop preview. This lasts for the session and is put back on exit.
        SystemParametersInfo(DockMoving, 0, 0, 0);
        callback = OnEvent;
        foreach (var (from, to) in new (uint, uint)[] { (0x0003, 0x0003), (0x000A, 0x000B), (0x0016, 0x0017), (0x8001, 0x8003), (0x8017, 0x8018) })
            hooks.Add(SetWinEventHook(from, to, 0, callback, 0, 0, 2)); // Skips Midna's own windows.
        pending = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        pending.Tick += (_, _) => { pending.Stop(); Sync(); };
        poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        poll.Tick += (_, _) => Sync();
        poll.Start();
        SetShortcuts(shortcuts, barKeys);
        Sync();
    });

    /// <summary>Leaves every window alone while the desktop is locked or a game needs the PC.</summary>
    internal bool Paused
    {
        get => paused;
        set { if (paused == value) return; paused = value; if (!value) Refresh(); }
    }

    /// <summary>Arranges again shortly, after the bar or dock changed how much room windows have.</summary>
    internal void Refresh() => Post(() => Soon(60));

    internal bool Tiles(nint window) => tiledNow.Contains(window);

    private void Post(Action action) => dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (!stopped) action(); }));

    private void Soon(int milliseconds)
    {
        if (pending is null) return;
        pending.Stop();
        pending.Interval = TimeSpan.FromMilliseconds(milliseconds);
        pending.Start();
    }

    private void OnEvent(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (stopped || window == 0 || objectId != 0 || childId != 0) return;
        switch (kind)
        {
            case 0x0003: Post(() => Focused(window)); break;
            case 0x000A: Post(() => BeginDrag(window, byKeyboardModifier: false)); break;
            case 0x000B: Post(() => EndDrag(window)); break;
            // Several windows often minimize or come back together, so wait for all of them.
            case 0x0016 or 0x0017: Soon(140); break;
            case 0x8002: if (Native.GetAncestor(window, 2) == window) Soon(50); break;
            default: if (windows.ContainsKey(window)) Soon(50); break;
        }
    }

    private void Focused(nint window)
    {
        if (windows.TryGetValue(window, out var managed)) lastFocus[managed.Home] = window;
        else Soon(50);
        if (system.Space() != space) Soon(1);
    }

    /// <summary>Reads what changed on the desktop and puts windows on the visible space where they belong.</summary>
    internal void Sync()
    {
        if (stopped || paused || drag is not null) return;
        var found = system.Displays();
        if (found.Count == 0) return; // Asleep or on the secure desktop.
        if (!found.SequenceEqual(displays)) { displays = found; displaysChanged = Environment.TickCount64; }
        var current = system.Space();
        if (current != space) (previousSpace, space) = (space, current);
        if (first) Load();
        Forget();
        var adopted = new List<Managed>();
        foreach (nint handle in system.Windows())
        {
            if (windows.ContainsKey(handle) || system.Role(handle) != WindowRole.Tiled) continue;
            uint owner = Native.GetWindowThreadProcessId(handle, out uint process);
            var managed = new Managed(handle, process, owner) { Home = new(system.SpaceOf(handle) ?? space, DisplayOf(handle).Device) };
            windows[handle] = managed;
            adopted.Add(managed);
        }
        if (first) TakeOver(adopted);
        else foreach (var managed in adopted) Adopt(managed);
        first = false;
        FollowMoves();
        Arrange();
        if (dirty) Save();
    }

    private static bool Same(Managed managed) =>
        Native.GetWindowThreadProcessId(managed.Handle, out uint process) == managed.Thread && process == managed.Process;

    private void Forget()
    {
        foreach (var managed in windows.Values.ToArray())
        {
            if (!Same(managed)) { Release(managed); windows.Remove(managed.Handle); continue; }
            bool away = !Native.IsWindowVisible(managed.Handle) || Native.IsIconic(managed.Handle);
            if (managed.Tile is not { } tile) continue;
            if (tile.Away != away) { tile.Away = away; dirty = true; }
            if (!away && system.Floats(managed.Handle)) Release(managed);
        }
        foreach (var place in trees.Keys.Where(place => !trees[place].Tiles.Any()).ToArray()) trees.Remove(place);
    }

    private void Release(Managed managed)
    {
        if (managed.Tile is not { } tile) return;
        trees[managed.Home].Remove(tile);
        managed.Tile = null;
        dirty = true;
    }

    private Native.Display DisplayOf(nint window)
    {
        nint monitor = Native.MonitorFromWindow(window, 2);
        if (Native.TryVisibleBounds(window, out var bounds) && !Native.IsIconic(window))
            foreach (var display in displays)
                if (Inside(display.Bounds, new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2))) return display;
        return displays.FirstOrDefault(display => display.Handle == monitor) ?? displays[0];
    }

    private static bool Inside(Native.Rect area, Native.Point point) =>
        point.X >= area.Left && point.X < area.Right && point.Y >= area.Top && point.Y < area.Bottom;

    private Native.Rect Area(Native.Display display)
    {
        int gap = display.Pixels(GapDip);
        var work = system.WorkArea(display);
        return new(work.Left + gap, work.Top + gap, work.Right - gap, work.Bottom - gap);
    }

    private TileTree Tree(Place place)
    {
        if (trees.TryGetValue(place, out var tree)) return tree;
        tree = new TileTree();
        // A tall display stacks windows by default.
        if (displays.FirstOrDefault(display => display.Device == place.Display) is { } shown)
            tree.Root.Vertical = shown.Bounds.Height > shown.Bounds.Width;
        return trees[place] = tree;
    }

    /// <summary>
    /// The first look at a desktop that was already in use. Windows that already form an arrangement keep it to the pixel.
    /// Loose windows are arranged only where the user can see it happen; on other spaces they stay as they are.
    /// </summary>
    private void TakeOver(List<Managed> adopted)
    {
        foreach (var group in adopted.GroupBy(managed => managed.Home))
        {
            var place = group.Key;
            var display = displays.First(display => display.Device == place.Display);
            var area = Area(display);
            var open = group.Where(managed => !Native.IsIconic(managed.Handle) && !Native.IsZoomed(managed.Handle)).ToList();
            var bounds = open.Select(managed => (managed.Handle, Native.TryVisibleBounds(managed.Handle, out var visible) ? visible : default)).ToList();
            if (!trees.ContainsKey(place) && TileTree.Read(bounds, area, display.Pixels(GapDip), display.Pixels(8)) is { } tree)
            {
                trees[place] = tree;
                foreach (var managed in open) managed.Tile = tree.Find(managed.Handle);
            }
            foreach (var managed in group)
                if (managed.Tile is null && place.Space == space) Adopt(managed);
        }
        dirty = true;
    }

    private void Adopt(Managed managed)
    {
        var display = displays.FirstOrDefault(display => display.Device == managed.Home.Display) ?? displays[0];
        managed.Home = managed.Home with { Display = display.Device };
        var tree = Tree(managed.Home);
        tree.Arrange(Area(display), display.Pixels(GapDip));
        var tile = managed.Tile = NewTile(managed.Handle);
        tile.Away = Native.IsIconic(managed.Handle);
        var near = lastFocus.TryGetValue(managed.Home, out nint focus) && focus != managed.Handle ? tree.Find(focus) : null;
        tree.Add(tile, near is { Away: false } ? near : null, display.Pixels(SmallestColumnDip), display.Pixels(SmallestRowDip));
        dirty = true;
    }

    private Tile NewTile(nint window)
    {
        var tile = new Tile(window);
        ReadMinimum(tile);
        return tile;
    }

    // Raises what is known already: a window can also refuse sizes it says it accepts.
    private void ReadMinimum(Tile tile)
    {
        var (width, height) = system.Minimum(tile.Window);
        (tile.MinWidth, tile.MinHeight) = (Math.Max(tile.MinWidth, width), Math.Max(tile.MinHeight, height));
    }

    /// <summary>Follows windows the user sent to another space in Task View, or to another display with a shortcut.</summary>
    private void FollowMoves()
    {
        long now = Environment.TickCount64;
        foreach (var managed in windows.Values)
        {
            if (!Native.IsWindowVisible(managed.Handle)) continue;
            if (system.SpaceOf(managed.Handle) is { } actual && actual != managed.Home.Space) MoveHome(managed, managed.Home with { Space = actual });
            if (managed.Home.Space != space || Native.IsIconic(managed.Handle)) continue;
            string shown = DisplayOf(managed.Handle).Device;
            bool connected = displays.Any(display => display.Device == managed.Home.Display);
            if (managed.Floating) { managed.Home = managed.Home with { Display = shown }; continue; }
            // Windows shuffles windows itself while displays connect, wake or change size. Those are put back, not followed,
            // and the places on a display that is unplugged wait for it to return.
            if (!connected || shown == managed.Home.Display || now - displaysChanged < 6000) { managed.StrayedSince = 0; continue; }
            if (managed.StrayedSince == 0) { managed.StrayedSince = now; Soon(250); }
            else if (now - managed.StrayedSince >= 200 && managed.Settled != default) MoveHome(managed, managed.Home with { Display = shown });
        }
    }

    private void MoveHome(Managed managed, Place home)
    {
        bool tiled = !managed.Floating;
        Release(managed);
        managed.Home = home;
        managed.StrayedSince = 0;
        managed.Settled = managed.Target = default;
        if (tiled) Adopt(managed);
    }

    private void Arrange()
    {
        var shown = new HashSet<nint>();
        var foreground = system.Foreground();
        int again = 0;
        foreach (var display in displays)
        {
            var place = new Place(space, display.Device);
            if (!trees.TryGetValue(place, out var tree)) continue;
            foreach (var tile in tree.Tiles) if (!tile.Away) shown.Add(tile.Window);
            // A game can change the display's resolution: leave everything as it is until it closes.
            if (foreground != 0 && !(windows.TryGetValue(foreground, out var front) && front.Tile is { Fullscreen: true }) &&
                Native.IsFullscreen(foreground, display)) continue;
            tree.Arrange(Area(display), display.Pixels(GapDip));
            // A copy: Put takes a window out of the tree when Windows refuses to move it.
            foreach (var tile in tree.Tiles.ToArray())
                if (!tile.Away && windows.TryGetValue(tile.Window, out var managed) && Put(managed, display)) again = Math.Max(again, Math.Max(1, managed.Attempts));
        }
        tiledNow = shown;
        if (again > 0) Soon(again * 110); // A busy app gets longer each time before its size counts as a refusal.
    }

    /// <summary>Returns true when it moved the window and wants to see where it ended up.</summary>
    private bool Put(Managed managed, Native.Display display)
    {
        var tile = managed.Tile!;
        nint window = managed.Handle;
        // A maximized or fullscreen window covers its place for now and returns to it by itself.
        if (managed.Refuses || Native.IsZoomed(window) || !tile.Fullscreen && Native.IsFullscreen(window, display)) return false;
        var target = tile.Fullscreen ? display.Bounds : tile.Bounds;
        if (target.Width <= 0 || !Native.GetWindowRect(window, out var outer) || !Native.TryVisibleBounds(window, out var visible)) return false;
        if (Near(visible, target)) { (managed.Target, managed.Settled, managed.Attempts) = (target, visible, 0); return false; }
        long now = Environment.TickCount64;
        if (managed.Target != target) (managed.Settled, managed.Attempts, managed.AttemptsSince) = (default, 0, now);
        else if (managed.Settled != default && Near(visible, managed.Settled)) return false;
        else if (now - managed.AttemptsSince > 10_000) (managed.Attempts, managed.AttemptsSince) = (0, now);
        if (managed.Attempts >= 4)
        {
            // It will not take this size. Accept what it chose, and give it the room when it needs more.
            managed.Settled = visible;
            int slack = display.Pixels(24);
            int width = visible.Width > target.Width + slack ? visible.Width : tile.MinWidth, height = visible.Height > target.Height + slack ? visible.Height : tile.MinHeight;
            if (tile.Fullscreen || (width, height) == (tile.MinWidth, tile.MinHeight)) return false;
            (tile.MinWidth, tile.MinHeight) = (width, height);
            return true;
        }
        managed.Target = target;
        managed.Attempts++;
        return Move(managed, target, outer, visible);
    }

    private bool Move(Managed managed, Native.Rect target, Native.Rect outer, Native.Rect visible)
    {
        // Grow by the invisible resize borders so the visible frame lands exactly on the place.
        const uint flags = 0x0004 | 0x0010 | 0x0200 | 0x4000; // NOZORDER, NOACTIVATE, NOOWNERZORDER, ASYNCWINDOWPOS
        int left = target.Left - (visible.Left - outer.Left), top = target.Top - (visible.Top - outer.Top);
        int right = target.Right + (outer.Right - visible.Right), bottom = target.Bottom + (outer.Bottom - visible.Bottom);
        if (Native.SetWindowPos(managed.Handle, 0, left, top, right - left, bottom - top, flags)) return true;
        // Windows does not let Midna move an app that runs as administrator. Leave it, and close the gap it would leave.
        managed.Refuses = true;
        Release(managed);
        return true;
    }

    private static bool Near(Native.Rect a, Native.Rect b) =>
        Math.Abs(a.Left - b.Left) <= 1 && Math.Abs(a.Top - b.Top) <= 1 && Math.Abs(a.Right - b.Right) <= 1 && Math.Abs(a.Bottom - b.Bottom) <= 1;

    /// <summary>Moves a window that has just opened to the display the user picked for it.</summary>
    internal Task<bool> MoveToDisplay(nint window, nint monitor)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            Sync();
            var display = displays.FirstOrDefault(display => display.Handle == monitor);
            if (stopped || display is null || !windows.TryGetValue(window, out var managed) || managed.Floating) { done.SetResult(false); return; }
            if (managed.Home.Display != display.Device) MoveHome(managed, managed.Home with { Display = display.Device });
            Sync();
            done.SetResult(true);
        }));
        return done.Task;
    }

    private sealed record SavedNode(long Window, uint Process, uint Thread, bool Away, bool Vertical, double Share, SavedNode[]? Children);
    private sealed record SavedPlace(Guid Space, string Display, SavedNode Root);
    private sealed record SavedLayout(SavedPlace[] Places, SavedNode[] Floating);

    private void Save()
    {
        dirty = false;
        if (file is null) return;
        try
        {
            var layout = new SavedLayout(trees.Select(pair => new SavedPlace(pair.Key.Space, pair.Key.Display, Node(pair.Value.Root))).ToArray(),
                windows.Values.Where(managed => managed.Floating).Select(managed => new SavedNode(managed.Handle, managed.Process, managed.Thread, false, false, 1, null)).ToArray());
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(layout));
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        SavedNode Node(TileNode node) => node is TileSplit split
            ? new(0, 0, 0, false, split.Vertical, split.Share, split.Children.Select(Node).ToArray())
            : new(((Tile)node).Window, windows[((Tile)node).Window].Process, windows[((Tile)node).Window].Thread, ((Tile)node).Away, false, node.Share, null);
    }

    /// <summary>Picks up the arrangement from before Midna restarted, for windows that are still the same ones.</summary>
    private void Load()
    {
        if (file is null) return;
        try
        {
            if (!File.Exists(file) || JsonSerializer.Deserialize<SavedLayout>(File.ReadAllText(file)) is not { Places: not null } layout) return;
            foreach (var saved in layout.Places)
            {
                var place = new Place(saved.Space, saved.Display);
                var tree = new TileTree();
                if (saved.Root is null || Node(saved.Root, tree, place) is not TileSplit root) continue;
                tree.Root = root;
                foreach (var tile in tree.Tiles.ToArray())
                    if (Same(windows[tile.Window])) { windows[tile.Window].Tile = tile; ReadMinimum(tile); }
                    else { tree.Remove(tile); windows.Remove(tile.Window); }
                if (tree.Tiles.Any()) trees[place] = tree;
            }
            foreach (var saved in layout.Floating ?? [])
            {
                var managed = new Managed((nint)saved.Window, saved.Process, saved.Thread);
                if (Same(managed) && windows.TryAdd(managed.Handle, managed)) managed.Home = new(system.SpaceOf(managed.Handle) ?? space, DisplayOf(managed.Handle).Device);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            windows.Clear();
            trees.Clear();
        }

        TileNode? Node(SavedNode saved, TileTree tree, Place place)
        {
            double share = double.IsFinite(saved.Share) && saved.Share > 0 ? saved.Share : 1;
            if (saved.Children is null)
            {
                var managed = new Managed((nint)saved.Window, saved.Process, saved.Thread) { Home = place };
                return windows.TryAdd(managed.Handle, managed) ? new Tile(managed.Handle) { Share = share, Away = saved.Away } : null;
            }
            var split = new TileSplit(saved.Vertical) { Share = share };
            foreach (var child in saved.Children)
                if (Node(child, tree, place) is { } node) { node.Parent = split; split.Children.Add(node); }
            return split;
        }
    }

    public void Dispose()
    {
        if (stopped) return;
        if (thread is null) { Stop(); return; }
        try { dispatcher.Invoke(Stop, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2)); }
        catch (Exception error) when (error is TimeoutException or TaskCanceledException) { }
        dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
        thread.Join(TimeSpan.FromSeconds(1));
    }

    private void Stop()
    {
        if (stopped) return;
        CancelDrag();
        stopped = true;
        pending?.Stop();
        poll?.Stop();
        foreach (nint hook in hooks) if (hook != 0) UnhookWinEvent(hook);
        hooks.Clear();
        SetShortcuts(false);
        if (callback is not null) RestoreEdgeSnapping();
        if (!first) Save();
    }

    /// <summary>Puts Windows' drag-to-edge snapping back to the user's own setting; also run after a crash.</summary>
    internal static void RestoreEdgeSnapping()
    {
        using var desktop = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        SystemParametersInfo(DockMoving, desktop?.GetValue("DockMoving") as string == "0" ? 0u : 1u, 0, 0);
    }

    private delegate void WinEventProc(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(uint action, uint parameter, nint value, uint flags);
}
