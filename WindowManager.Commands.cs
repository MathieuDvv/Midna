using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Midna;

/// <summary>Keyboard shortcuts and Search commands for the window manager.</summary>
internal sealed partial class WindowManager
{
    private const uint Alt = 0x1, Shift = 0x4;
    private HwndSource? shortcutWindow;
    private readonly List<string> shortcuts = [];

    private bool shortcutBarKeys;
    private volatile KeyboardShortcut[] activeShortcuts = [];

    /// <summary>The shortcuts Windows accepted, for the keyboard's lights.</summary>
    internal IReadOnlyList<KeyboardShortcut> ActiveShortcuts => activeShortcuts;

    private static IEnumerable<(uint Modifiers, uint Key, string Command)> Bindings(bool barKeys)
    {
        foreach (var (letter, arrow, direction) in new (uint, uint, string)[] { ('H', 0x25, "left"), ('L', 0x27, "right"), ('K', 0x26, "up"), ('J', 0x28, "down") })
        {
            yield return (Alt, letter, "focus --direction " + direction);
            yield return (Alt, arrow, "focus --direction " + direction);
            yield return (Alt | Shift, letter, "move --direction " + direction);
            yield return (Alt | Shift, arrow, "move --direction " + direction);
        }
        foreach (var (key, command) in new (uint, string)[] { ('U', "resize width -2"), ('P', "resize width 2"), ('O', "resize height 2"), ('I', "resize height -2"),
            ('V', "toggle-tiling-direction"), ('T', "toggle-tiling"), ('F', "toggle-fullscreen"), ('M', "minimize"),
            ('S', "focus --next-space"), ('A', "focus --previous-space"), ('D', "focus --recent-space") })
            yield return (Alt, key, command);
        yield return (Alt | Shift, 0x20, "toggle-tiling");
        yield return (Alt | Shift, 'Q', "close");
        yield return (Alt | Shift, 'W', "arrange");
        for (uint number = 1; number <= 9; number++)
        {
            yield return (Alt, '0' + number, "focus --space " + number);
            yield return (Alt | Shift, '0' + number, "move --space " + number);
        }
        if (!barKeys) yield break;
        // Insert, Delete, Page Up and Page Down show the first four spaces from the top, so they go there too.
        foreach (var (key, number) in new (uint, int)[] { (0x2D, 1), (0x2E, 2), (0x21, 3), (0x22, 4) })
        {
            yield return (Alt, key, "focus --space " + number);
            yield return (Alt | Shift, key, "move --space " + number);
        }
    }

    internal void UseShortcuts(bool enabled, bool barKeys) => Post(() => SetShortcuts(enabled, barKeys));

    private void SetShortcuts(bool enabled, bool barKeys = false)
    {
        if (enabled && shortcutWindow is not null && barKeys != shortcutBarKeys) SetShortcuts(false);
        if (enabled == shortcutWindow is not null) return;
        shortcutBarKeys = barKeys;
        activeShortcuts = [];
        if (!enabled)
        {
            for (int id = 1; id <= shortcuts.Count; id++) UnregisterHotKey(shortcutWindow!.Handle, id);
            shortcuts.Clear();
            shortcutWindow!.Dispose();
            shortcutWindow = null;
            return;
        }
        shortcutWindow = new HwndSource(new HwndSourceParameters("Midna window shortcuts") { ParentWindow = -3 });
        shortcutWindow.AddHook((nint window, int message, nint id, nint data, ref bool handled) =>
        {
            if (message != 0x0312 || id < 1 || id > shortcuts.Count) return 0;
            handled = true;
            if (!paused) Run(shortcuts[(int)id - 1], system.Foreground());
            return 0;
        });
        // A shortcut that another app already owns is skipped. Holding a key repeats only where that is useful.
        var active = new List<KeyboardShortcut>();
        foreach (var (modifiers, key, command) in Bindings(barKeys))
        {
            shortcuts.Add(command);
            if (RegisterHotKey(shortcutWindow.Handle, shortcuts.Count, modifiers | (command.StartsWith("resize", StringComparison.Ordinal) ? 0 : 0x4000u), key))
                active.Add(new(modifiers, key, command));
        }
        activeShortcuts = [.. active];
    }

    internal void Command(string command, nint window) => Post(() => Run(command, window));

    private void Run(string command, nint window)
    {
        if (drag is not null) return;
        Sync();
        windows.TryGetValue(window, out var managed);
        string[] parts = command.Split(' ');
        switch (parts)
        {
            case ["focus", "--direction", var direction] when Direction(direction) is { } side: Focus(managed, side); break;
            case ["move", "--direction", var direction] when Direction(direction) is { } side: Shove(managed, side); break;
            case ["focus", "--space" or "--workspace", var number]: GoTo(Numbered(number)); break;
            case ["move", "--space" or "--workspace", var number] when Numbered(number) is { } target && window != 0:
                if (VirtualDesktops.Move(window, target)) { GoTo(target); Native.SetForegroundWindow(window); }
                break;
            case ["focus", "--next-space"]: VirtualDesktops.Step(true); break;
            case ["focus", "--previous-space"]: VirtualDesktops.Step(false); break;
            case ["focus", "--recent-space"] when previousSpace != default: GoTo(previousSpace); break;
            case ["resize", "width" or "height", var amount] when managed?.Tile is { } tile && int.TryParse(amount, out int percent):
                Grow(managed, tile, parts[1] == "height", percent);
                break;
            case ["toggle-tiling-direction"] when managed?.Tile?.Parent is { } row: row.Vertical = !row.Vertical; dirty = true; break;
            case ["toggle-tiling"] when managed is not null: ToggleTiling(managed); break;
            case ["toggle-fullscreen"] when managed?.Tile is { } tile: tile.Fullscreen = !tile.Fullscreen; break;
            case ["toggle-fullscreen"] when window != 0: Native.ShowWindowAsync(window, Native.IsZoomed(window) ? 9 : 3); break;
            case ["minimize"] when window != 0: Native.ShowWindowAsync(window, 6); break;
            case ["close"] when window != 0: Native.PostMessage(window, Native.WmClose, 0, 0); break;
            case ["arrange"]:
                foreach (var item in windows.Values) (item.Settled, item.Attempts) = (default, 0);
                break;
        }
        Sync();
    }

    private static Side? Direction(string name) => name switch
    {
        "left" => Side.Left, "right" => Side.Right, "up" => Side.Top, "down" => Side.Bottom, _ => null
    };

    private static Guid? Numbered(string text)
    {
        var all = VirtualDesktops.All();
        return int.TryParse(text, out int number) && number >= 1 && number <= all.Count ? all[number - 1] : null;
    }

    private static void GoTo(Guid? target)
    {
        if (target is not { } wanted || wanted == VirtualDesktops.Current() || VirtualDesktops.Switch(wanted)) return;
        // Without Explorer's own interface, walk there with the Windows shortcut.
        var all = VirtualDesktops.All().ToList();
        int steps = all.IndexOf(wanted) - all.IndexOf(VirtualDesktops.Current());
        for (int step = 0; step < Math.Abs(steps); step++) VirtualDesktops.Step(steps > 0);
    }

    private IEnumerable<Tile> Shown => displays.Where(display => trees.ContainsKey(new(space, display.Device)))
        .SelectMany(display => trees[new(space, display.Device)].Tiles).Where(tile => !tile.Away);

    private void Focus(Managed? managed, Side side)
    {
        var from = managed?.Tile?.Bounds ?? default;
        if (from.Width <= 0 && !Native.TryVisibleBounds(system.Foreground(), out from)) return;
        if (TileTree.Neighbour(from, Shown, side) is { } tile) Native.SetForegroundWindow(tile.Window);
    }

    /// <summary>Trades places with the neighbour in that direction, or moves on to the next display.</summary>
    private void Shove(Managed? managed, Side side)
    {
        if (managed?.Tile is not { } tile) return;
        var tree = trees[managed.Home];
        dirty = true;
        if (TileTree.Neighbour(tile.Bounds, tree.Tiles.Where(item => !item.Away), side) is { } neighbour) { TileTree.Swap(tile, neighbour); return; }
        var here = displays.First(display => display.Device == managed.Home.Display).Bounds;
        var next = displays.Where(display => display.Device != managed.Home.Display && side switch
        {
            Side.Left => display.Bounds.Right <= here.Left, Side.Right => display.Bounds.Left >= here.Right,
            Side.Top => display.Bounds.Bottom <= here.Top, _ => display.Bounds.Top >= here.Bottom
        }).MinBy(display => Math.Abs(display.Bounds.Left - here.Left) + Math.Abs(display.Bounds.Top - here.Top));
        if (next is null)
        {
            // At the outer edge: leave the current row for a full row or column of its own.
            if (tree.Tiles.Count() < 2) return;
            tree.Remove(tile);
            tree.AddAtEdge(tile, side);
            return;
        }
        tree.Remove(tile);
        managed.Home = managed.Home with { Display = next.Device };
        Tree(managed.Home).AddAtEdge(tile, side switch { Side.Left => Side.Right, Side.Right => Side.Left, Side.Top => Side.Bottom, _ => Side.Top });
    }

    private void Grow(Managed managed, Tile tile, bool height, int percent)
    {
        var display = displays.FirstOrDefault(display => display.Device == managed.Home.Display);
        if (display is null) return;
        var area = Area(display);
        int delta = (height ? area.Height : area.Width) * percent / 100, gap = display.Pixels(GapDip), smallest = display.Pixels(SmallestTileDip);
        var tree = trees[managed.Home];
        if (tree.MoveEdge(tile, height ? Side.Bottom : Side.Right, delta, gap, smallest) ||
            tree.MoveEdge(tile, height ? Side.Top : Side.Left, -delta, gap, smallest)) dirty = true;
    }

    private void ToggleTiling(Managed managed)
    {
        if (managed.Floating)
        {
            if (!managed.Refuses) Adopt(managed);
            return;
        }
        Release(managed);
        var display = displays.FirstOrDefault(display => display.Device == managed.Home.Display) ?? displays[0];
        var area = Area(display);
        if (!Native.GetWindowRect(managed.Handle, out var outer) || !Native.TryVisibleBounds(managed.Handle, out var visible)) return;
        int width = Math.Min(visible.Width, area.Width * 3 / 5), height = Math.Min(visible.Height, area.Height * 3 / 4);
        int left = area.Left + (area.Width - width) / 2, top = area.Top + (area.Height - height) / 2;
        Move(managed, new(left, top, left + width, top + height), outer, visible);
        Native.SetWindowPos(managed.Handle, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x4000); // On top of the arranged windows.
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}
