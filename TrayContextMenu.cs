using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Midna;

internal sealed class TrayContextMenu : IDisposable
{
    private const string MenuClass = "#32768";
    private const uint ByPosition = 0x400;
    private const uint Highlighted = 0x80;
    private static readonly Condition MenuItems = new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Separator));

    private readonly TrayIcon icon;
    private readonly FlyoutAnchor anchor;
    private readonly CancellationToken cancellation;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly HashSet<nint> previousWindows = VisibleWindows().ToHashSet();
    private readonly ShellFlyouts.OpeningMask mask;
    private nint popup;
    private AutomationElement[]? accessibleItems;
    private uint menuThread;
    private uint expectedProcess;
    private Native.Point? alternatePoint;

    internal TrayContextMenu(TrayIcon icon, FlyoutAnchor anchor, CancellationToken cancellation)
    {
        this.icon = icon;
        this.anchor = anchor;
        this.cancellation = cancellation;
        mask = new ShellFlyouts.OpeningMask(window =>
            !previousWindows.Contains(window) &&
            (Native.Class(window) == MenuClass || IsElectronPopup(window) || IsKnownCustomPopup(window)) &&
            (menuThread != 0 ? Native.GetWindowThreadProcessId(window, out _) == menuThread :
                Native.GetCursorPos(out var pointer) && Near(window, pointer)));
    }

    internal void ExpectProcessMenu(uint process) => expectedProcess = process;
    internal void ExpectNear(Native.Point point) => alternatePoint = point;

    internal async Task<bool> InvokeParsecQuit(nint owner, Native.Point point)
    {
        if (!await FindPopup(point) || menuThread == 0 ||
            Native.GetWindowThreadProcessId(owner, out uint process) != menuThread || process != expectedProcess) return false;
        nint menu = MenuHandle(popup);
        if (menu == 0) return false;
        for (int index = 0; index < Math.Min(Native.GetMenuItemCount(menu), 100); index++)
        {
            var item = NativeEntry(menu, index);
            if (!item.Enabled || item.Submenu != 0 || item.Label is not ("Quit" or "Quit Parsec" or "Quitter" or "Exit")) continue;
            uint id = Native.GetMenuItemID(menu, index);
            if (id == uint.MaxValue || !Native.PostMessage(owner, 0x001F, 0, 0)) return false; // WM_CANCELMODE
            for (int attempt = 0; attempt < 20 && Native.IsWindowVisible(popup); attempt++) await Task.Delay(20);
            // libmatoya retains the menu after it closes and dispatches its native command IDs.
            return !Native.IsWindowVisible(popup) && Native.GetWindowThreadProcessId(owner, out uint current) == menuThread &&
                current == process && Native.PostMessage(owner, Native.WmCommand, (nint)id, 0);
        }
        return false;
    }

    private bool IsElectronPopup(nint window)
    {
        if (expectedProcess == 0 || !Native.Class(window).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) ||
            ((uint)Native.StandardWindowStyle(window) & 0x80000000) == 0) return false;
        Native.GetWindowThreadProcessId(window, out uint process);
        return process == expectedProcess;
    }

    internal async Task<IReadOnlyList<MenuEntry>> Read(Native.Point point)
    {
        if (!await FindPopup(point)) return [];
        var menu = MenuHandle(popup);
        var entries = menu != 0 ? ReadNative(menu, []) : [];
        if (entries.Count != 0) return entries;
        try
        {
            return await Task.Run(() => ReadAccessible(accessibleItems ?? AccessibleItems(popup)), cancellation)
                .WaitAsync(TimeSpan.FromMilliseconds(600), cancellation);
        }
        catch (TimeoutException) { return []; }
    }

    internal async Task<bool> FindPopup(Native.Point point)
    {
        if (popup != 0 && Native.IsWindowVisible(popup)) return true;
        var attempted = new HashSet<nint>();
        for (int attempt = 0; attempt < 20; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            var nearby = VisibleWindows().Where(window => !previousWindows.Contains(window) && Near(window, point) &&
                (expectedProcess == 0 || IsElectronPopup(window) || IsExpectedNativeMenu(window))).ToArray();
            foreach (nint window in nearby)
            {
                if (Native.Class(window) != MenuClass) continue;
                mask.Hide(window);
                if (MenuHandle(window) == 0) continue;
                popup = window;
                menuThread = Native.GetWindowThreadProcessId(window, out _);
                return true;
            }
            if (attempt >= 3)
            {
                foreach (var candidate in nearby.Where(IsAccessiblePopup))
                {
                    if (!attempted.Add(candidate)) continue;
                    AutomationElement[] items;
                    try
                    {
                        items = await Task.Run(() => AccessibleItems(candidate), cancellation)
                            .WaitAsync(TimeSpan.FromMilliseconds(300), cancellation);
                    }
                    catch (TimeoutException) { continue; }
                    if (items.Length == 0) continue;
                    popup = candidate;
                    accessibleItems = items;
                    if (Native.Class(popup) == MenuClass) menuThread = Native.GetWindowThreadProcessId(popup, out _);
                    mask.Hide(popup);
                    return true;
                }
            }
            await Task.Delay(22, cancellation);
        }
        return false;
    }

    private readonly record struct NativeItem(int Index, string Label, nint Submenu, uint State, string? Shortcut)
    {
        internal bool Enabled => (State & 3) == 0;
        internal bool Separator => Submenu == 0 && (State & 0x800) != 0;
        internal NativeKey Key => new(Index, Label, Submenu != 0);
    }

    private readonly record struct NativeKey(int Index, string Label, bool Submenu);

    private static NativeItem NativeEntry(nint menu, int index)
    {
        uint state = Native.GetMenuState(menu, (uint)index, ByPosition);
        var submenu = Native.GetSubMenu(menu, index);
        var text = new StringBuilder(512);
        Native.GetMenuString(menu, (uint)index, text, text.Capacity, ByPosition);
        var parts = text.ToString().Split('\t', 2);
        string label = parts[0].Replace("&&", "\u0001").Replace("&", "").Replace('\u0001', '&').Trim();
        string? shortcut = parts.Length == 2 ? MenuAppearance.NormalizeShortcut(parts[1]) : null;
        return new NativeItem(index, label, submenu, state, shortcut);
    }

    private IReadOnlyList<MenuEntry> ReadNative(nint menu, NativeKey[] path)
    {
        var entries = new List<MenuEntry>();
        for (int index = 0; index < Math.Min(Native.GetMenuItemCount(menu), 100); index++)
        {
            var item = NativeEntry(menu, index);
            if (item.State == uint.MaxValue) continue;
            if (item.Separator) { AddSeparator(entries); continue; }
            if (item.Label.Length == 0) continue;
            NativeKey[] next = [.. path, item.Key];
            string glyph = (item.State & 8) != 0 ? "\uE73E" : "";
            if (item.Submenu != 0 && path.Length < 5)
                entries.Add(new MenuEntry(item.Label, Enabled: item.Enabled, Glyph: glyph, Shortcut: item.Shortcut,
                    Children: ReadNative(item.Submenu, next)));
            else
                entries.Add(new MenuEntry(item.Label, () => StartCommand(() => ReplayNative(next)),
                    Enabled: item.Enabled && item.Submenu == 0, Glyph: glyph, Shortcut: item.Shortcut));
        }
        return Trim(entries);
    }

    private Task<IReadOnlyList<MenuEntry>> ReplayNative(NativeKey[] path) =>
        Tray.WithContextMenu(icon, anchor, CancellationToken.None, async (capture, point) =>
        {
            if (!await capture.FindPopup(point)) return [];
            nint window = capture.popup;
            nint menu = MenuHandle(window);
            foreach (var key in path)
            {
                if (menu == 0) return [];
                var item = NativeEntry(menu, key.Index);
                if (item.State == uint.MaxValue || !item.Enabled || item.Key != key ||
                    !await capture.Highlight(window, menu, key.Index)) return [];
                if (item.Submenu == 0)
                {
                    if (capture.MenuHasFocus()) Native.Shortcut(0x0D);
                    await Task.Delay(55);
                    return [];
                }
                if (!capture.MenuHasFocus()) return [];
                Native.Shortcut(0x27);
                window = await capture.FindSubmenu(item.Submenu);
                menu = MenuHandle(window);
            }
            return [];
        });

    private async Task<bool> Highlight(nint window, nint menu, int index)
    {
        int count = Math.Min(Native.GetMenuItemCount(menu), 100);
        for (int step = 0; step <= count; step++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Native.IsWindowVisible(window) || !MenuHasFocus()) return false;
            uint state = Native.GetMenuState(menu, (uint)index, ByPosition);
            if (state == uint.MaxValue) return false;
            if ((state & Highlighted) != 0) return true;
            Native.Shortcut(step == 0 ? (ushort)0x24 : (ushort)0x28);
            await Task.Delay(18, cancellation);
        }
        return false;
    }

    private async Task<nint> FindSubmenu(nint menu)
    {
        for (int attempt = 0; attempt < 20 && MenuHasFocus(); attempt++)
        {
            foreach (nint window in VisibleWindows())
            {
                if (Native.Class(window) != MenuClass || Native.GetWindowThreadProcessId(window, out _) != menuThread) continue;
                if (MenuHandle(window) != menu) continue;
                mask.Hide(window);
                return window;
            }
            await Task.Delay(15, cancellation);
        }
        return 0;
    }

    private bool MenuHasFocus() => menuThread != 0 && MenuOwner(menuThread) is var owner && owner != 0 && MenuOwner(0) == owner;

    private static AutomationElement[] AccessibleItems(nint window)
    {
        try
        {
            var root = AutomationElement.FromHandle(window);
            var menuType = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu);
            var menu = root.Current.ControlType == ControlType.Menu ? root : root.FindFirst(TreeScope.Descendants, menuType);
            return (menu ?? root).FindAll(menu is null ? TreeScope.Descendants : TreeScope.Children, MenuItems)
                .Cast<AutomationElement>().Take(80).ToArray();
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { return []; }
    }

    private IReadOnlyList<MenuEntry> ReadAccessible(AutomationElement[] nodes)
    {
        var entries = new List<MenuEntry>();
        var occurrences = new Dictionary<(string, string), int>();
        foreach (var node in nodes)
        {
            try
            {
                var info = node.Current;
                if (info.ControlType == ControlType.Separator) { AddSeparator(entries); continue; }
                var (label, shortcut) = MenuAppearance.Text(info.Name, info.AcceleratorKey);
                if (label.Length == 0) continue;
                var key = (info.Name, info.AutomationId);
                occurrences.TryGetValue(key, out int occurrence);
                occurrences[key] = occurrence + 1;
                bool enabled = info.IsEnabled && (node.TryGetCurrentPattern(InvokePattern.Pattern, out _) ||
                    node.TryGetCurrentPattern(TogglePattern.Pattern, out _) || node.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _));
                string glyph = node.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) &&
                    ((TogglePattern)toggle).Current.ToggleState == ToggleState.On ? "\uE73E" : "";
                entries.Add(new MenuEntry(label, () => StartCommand(() => ReplayAccessible(key, occurrence)),
                    Enabled: enabled, Glyph: glyph, Shortcut: shortcut));
            }
            catch (Exception error) when (AppMenus.Unavailable(error)) { }
        }
        return Trim(entries);
    }

    private Task<IReadOnlyList<MenuEntry>> ReplayAccessible((string Name, string Id) key, int occurrence) =>
        Tray.WithContextMenu(icon, anchor, CancellationToken.None, async (capture, point) =>
        {
            if (!await capture.FindPopup(point)) return [];
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
            try
            {
                await Task.Run(() =>
                {
                    var node = (capture.accessibleItems ?? AccessibleItems(capture.popup))
                        .Where(item => item.Current.ControlType == ControlType.MenuItem &&
                            item.Current.Name == key.Name && item.Current.AutomationId == key.Id).Skip(occurrence).FirstOrDefault();
                    if (node?.Current.IsEnabled == true && !timeout.IsCancellationRequested && Native.IsWindowVisible(capture.popup))
                        AppMenuAutomation.TryInvoke(node);
                }, timeout.Token).WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) { }
            return [];
        });

    private void StartCommand(Func<Task<IReadOnlyList<MenuEntry>>> run)
    {
        _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            try { await run(); }
            catch (Exception error) when (AppMenus.Unavailable(error)) { }
        }));
    }

    internal async Task Dismiss(Native.Point? point)
    {
        if (popup == 0 && point is { } location)
        {
            popup = VisibleWindows().FirstOrDefault(window => !previousWindows.Contains(window) && Near(window, location) &&
                (expectedProcess == 0 ? Native.Class(window) == MenuClass || IsKnownCustomPopup(window) :
                    IsElectronPopup(window) || IsExpectedNativeMenu(window)));
            if (popup != 0 && Native.Class(popup) == MenuClass) menuThread = Native.GetWindowThreadProcessId(popup, out _);
        }
        if (popup == 0 || !Native.IsWindowVisible(popup)) return;
        mask.Hide(popup);
        if (menuThread != 0 && MenuOwner(menuThread) is var owner && owner != 0)
            Native.PostMessage(owner, 0x001F, 0, 0); // WM_CANCELMODE
        else if (HasForeground(popup))
            Native.Shortcut(0x1B);
        else
            Native.PostMessage(popup, 0x001F, 0, 0);
        for (int attempt = 0; attempt < 12 && Native.IsWindowVisible(popup); attempt++) await Task.Delay(15);
    }

    private bool IsExpectedNativeMenu(nint window)
    {
        Native.GetWindowThreadProcessId(window, out uint process);
        return process == expectedProcess && Native.Class(window) == MenuClass;
    }

    private static bool HasForeground(nint window)
    {
        Native.GetWindowThreadProcessId(window, out uint owner);
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint process);
        return owner != 0 && process == owner;
    }

    private bool IsKnownCustomPopup(nint window)
    {
        var app = System.IO.Path.GetFileNameWithoutExtension(icon.Executable);
        return Native.Class(window) switch
        {
            "VanguardTrayContextMenuHostClass" => string.Equals(app, "vgtray", StringComparison.OrdinalIgnoreCase),
            "SDL_app" => string.Equals(app, "steam", StringComparison.OrdinalIgnoreCase) &&
                ((uint)Native.StandardWindowStyle(window) & 0x80C00000) == 0x80000000,
            _ => false
        };
    }

    private bool IsAccessiblePopup(nint window)
    {
        string type = Native.Class(window);
        if (type is "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow") return false;
        return type == MenuClass || IsKnownCustomPopup(window) || ((uint)Native.StandardWindowStyle(window) & 0x80000000) != 0;
    }

    public void Dispose() => mask.Dispose();

    private bool Near(nint window, Native.Point point)
    {
        int margin = anchor.Display.Pixels(64);
        return Native.GetWindowRect(window, out var bounds) && bounds.Width > 0 && bounds.Height > 0 &&
            (Contains(bounds, point) || alternatePoint is { } alternate && Contains(bounds, alternate));

        bool Contains(Native.Rect bounds, Native.Point location) =>
            location.X >= bounds.Left - margin && location.X <= bounds.Right + margin &&
            location.Y >= bounds.Top - margin && location.Y <= bounds.Bottom + margin;
    }

    private static nint[] VisibleWindows()
    {
        var windows = new List<nint>();
        Native.EnumWindows((window, _) =>
        {
            if (Native.IsWindowVisible(window) && !Native.IsCloaked(window))
            {
                Native.GetWindowThreadProcessId(window, out uint process);
                if (process != Environment.ProcessId) windows.Add(window);
            }
            return true;
        }, 0);
        return [.. windows];
    }

    private static void AddSeparator(List<MenuEntry> entries)
    {
        if (entries.Count > 0 && entries[^1] != MenuEntry.Separator) entries.Add(MenuEntry.Separator);
    }

    private static IReadOnlyList<MenuEntry> Trim(List<MenuEntry> entries)
    {
        if (entries.Count > 0 && entries[^1] == MenuEntry.Separator) entries.RemoveAt(entries.Count - 1);
        return entries;
    }

    private static nint MenuHandle(nint window)
    {
        if (window == 0 || Native.Class(window) != MenuClass) return 0;
        var info = new MenuBarInfo { Size = (uint)Marshal.SizeOf<MenuBarInfo>() };
        if (GetMenuBarInfo(window, -4, 0, ref info) && info.Menu != 0) return info.Menu; // OBJID_CLIENT
        return Native.SendMessageTimeout(window, 0x01E1, 0, 0, 2, 80, out var menu) != 0 ? menu : 0;
    }

    private static nint MenuOwner(uint thread)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(thread, ref info) ? info.MenuOwner : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal Native.Rect CaretBounds;
    }

    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuBarInfo
    {
        internal uint Size;
        internal Native.Rect Bounds;
        internal nint Menu, Popup;
        internal uint Flags;
    }

    [DllImport("user32.dll")] private static extern bool GetMenuBarInfo(nint window, int obj, int item, ref MenuBarInfo info);
}
