using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Media;

namespace Midna;

internal sealed record MenuEntry(string Label, Action? Action = null, IReadOnlyList<MenuEntry>? Children = null, bool Enabled = true, string? Glyph = null, ImageSource? Image = null, string? Shortcut = null,
    MenuLoader? Loader = null)
{
    internal static MenuEntry Separator { get; } = new("");
}

internal sealed class MenuLoader(Func<CancellationToken, IReadOnlyList<MenuEntry>> read)
{
    private sealed record Snapshot(IReadOnlyList<MenuEntry> Entries, long Expires);
    private readonly object gate = new();
    private Snapshot? snapshot;

    internal IReadOnlyList<MenuEntry>? Cached
    {
        get
        {
            var current = Volatile.Read(ref snapshot);
            return current is not null && Environment.TickCount64 < current.Expires ? current.Entries : null;
        }
    }

    internal IReadOnlyList<MenuEntry> Load(CancellationToken cancellation)
    {
        lock (gate)
        {
            if (cancellation.IsCancellationRequested) return [];
            if (Cached is { } cached) return cached;
            var commands = read(cancellation);
            if (commands.Count > 0 && !cancellation.IsCancellationRequested)
                Volatile.Write(ref snapshot, new Snapshot(commands, Environment.TickCount64 + 20_000));
            return commands;
        }
    }
}

internal static class AppMenus
{
    internal static IReadOnlyList<MenuEntry> Read(DesktopWindow window, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return [];
        var native = Native.GetMenu(window.Handle);
        var classic = native == 0 ? [] : ReadNative(window.Handle, native, 0);
        if (classic.Any(IsAppCommand)) return classic;
        var accessible = AppMenuAutomation.Read(window, cancellation);
        if (classic.Count == 0) return accessible;
        if (!accessible.Any(IsAppCommand)) return classic;
        return accessible.Any(IsWindowMenu) ? accessible : [.. accessible, .. classic.Where(IsWindowMenu)];
    }

    internal static bool IsWindowMenu(MenuEntry entry) =>
        entry.Label.Equals("Window", StringComparison.OrdinalIgnoreCase) ||
        entry.Label.Equals("Fenêtre", StringComparison.OrdinalIgnoreCase);

    internal static bool IsAppCommand(MenuEntry entry) => entry.Enabled && entry.Label.Length > 0 && !IsWindowMenu(entry);

    internal static bool IsMidnaSettings(DesktopWindow? window) => window?.AppKey is "midna.settings" or "winos.settings";

    private static IReadOnlyList<MenuEntry> ReadNative(nint window, nint menu, int depth)
    {
        if (depth > 5) return [];
        var items = new List<MenuEntry>();
        int count = Math.Min(Native.GetMenuItemCount(menu), 100);
        for (uint index = 0; index < count; index++)
        {
            const uint byPosition = 0x400;
            uint state = Native.GetMenuState(menu, index, byPosition);
            var submenu = Native.GetSubMenu(menu, (int)index);
            if (state == uint.MaxValue) continue;
            if (submenu == 0 && (state & 0x800) != 0)
            {
                if (items.Count > 0 && items[^1] != MenuEntry.Separator) items.Add(MenuEntry.Separator);
                continue;
            }
            var text = new StringBuilder(256);
            Native.GetMenuString(menu, index, text, text.Capacity, byPosition);
            var parts = text.ToString().Split('\t', 2);
            string label = parts[0].Replace("&&", "\u0001").Replace("&", "").Replace('\u0001', '&');
            if (string.IsNullOrWhiteSpace(label)) continue;
            var command = Native.GetMenuItemID(menu, (int)index);
            bool enabled = (state & 3) == 0;
            string? shortcut = parts.Length == 2 ? MenuAppearance.NormalizeShortcut(parts[1]) : null;
            items.Add(submenu != 0 ? new MenuEntry(label, Children: ReadNative(window, submenu, depth + 1), Enabled: enabled)
                : new MenuEntry(label, () => Native.PostMessage(window, Native.WmCommand, (nint)command, 0), Enabled: enabled && command != uint.MaxValue, Shortcut: shortcut));
        }
        if (items.Count > 0 && items[^1] == MenuEntry.Separator) items.RemoveAt(items.Count - 1);
        return items;
    }

    internal static bool Unavailable(Exception error) => error is ElementNotAvailableException or COMException or ArgumentException or InvalidOperationException or InvalidCastException or UnauthorizedAccessException;

    internal static void RunAutomation(Action action) => _ = System.Threading.Tasks.Task.Run(() =>
    {
        try { action(); }
        catch (Exception error) when (Unavailable(error)) { }
    });

    internal static IReadOnlyList<MenuEntry> WindowMenu(DesktopWindow window) =>
    [
        new("Bring to front", () => Native.Activate(window.Handle)),
        new("Minimize", () => Native.PostMessage(window.Handle, Native.WmSysCommand, 0xF020, 0)),
        new(Native.IsZoomed(window.Handle) ? "Restore" : "Maximize", () => Native.PostMessage(window.Handle, Native.WmSysCommand,
            Native.IsZoomed(window.Handle) ? 0xF120 : 0xF030, 0)),
        MenuEntry.Separator,
        new("Close window", () => Native.PostMessage(window.Handle, Native.WmClose, 0, 0)),
        .. WindowSnapping.Available && WindowSnapping.Movable(window.Handle) ? [MenuEntry.Separator, WindowSnapping.Menu(window.Handle)] : Array.Empty<MenuEntry>()
    ];

    internal static IReadOnlyList<MenuEntry> Shortcuts(DesktopWindow window)
    {
        const ushort ctrl = 0x11, shift = 0x10, alt = 0x12;
        MenuEntry Entry(string label, params ushort[] keys) => new(label, async () =>
        {
            Native.Activate(window.Handle);
            await System.Threading.Tasks.Task.Delay(75);
            if (Native.GetForegroundWindow() == window.Handle) Native.Shortcut(keys);
        }, Shortcut: string.Join("+", keys.Select(key => key switch
        {
            ctrl => "Ctrl",
            shift => "Shift",
            alt => "Alt",
            0x25 => "Left",
            0x27 => "Right",
            0xBB => "+",
            0xBC => ",",
            0xBD => "-",
            >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
            _ => ((char)key).ToString()
        })));
        return window.AppKey switch
        {
            "msedge" or "chrome" or "firefox" or "brave" or "vivaldi" or "dia" or "arc" =>
            [
                new("File", Children: [Entry("New tab", ctrl, 'T'), Entry("New window", ctrl, 'N'), Entry("Reopen closed tab", ctrl, shift, 'T'), Entry("Close tab", ctrl, 'W')]),
                new("View", Children: [Entry("Zoom in", ctrl, 0xBB), Entry("Zoom out", ctrl, 0xBD), Entry("Reset zoom", ctrl, '0'), Entry("Full screen", 0x7A)]),
                new("History", Children: [Entry("Back", alt, 0x25), Entry("Forward", alt, 0x27), Entry("Open history", ctrl, 'H')])
            ],
            "explorer" =>
            [
                new("File", Children: [Entry("New window", ctrl, 'N'), Entry("New tab", ctrl, 'T'), Entry("New folder", ctrl, shift, 'N')]),
                new("View", Children: [Entry("Address bar", alt, 'D'), Entry("Search", ctrl, 'E'), Entry("Preview pane", alt, 'P'), Entry("Refresh", 0x74)])
            ],
            "code" or "cursor" =>
            [
                new("File", Children: [Entry("New file", ctrl, 'N'), Entry("Open file", ctrl, 'O'), Entry("Save", ctrl, 'S')]),
                new("View", Children: [Entry("Command palette", ctrl, shift, 'P'), Entry("Quick open", ctrl, 'P'), Entry("Toggle sidebar", ctrl, 'B')])
            ],
            "notepad" =>
            [
                new("File", Children: [Entry("New", ctrl, 'N'), Entry("Open…", ctrl, 'O'), Entry("Save", ctrl, 'S')]),
                new("Edit", Children: [Entry("Undo", ctrl, 'Z'), Entry("Find…", ctrl, 'F'), Entry("Select all", ctrl, 'A')])
            ],
            "windowsterminal" => [new("Terminal", Children: [Entry("New tab", ctrl, shift, 'T'), Entry("Command palette", ctrl, shift, 'P'), Entry("Settings", ctrl, 0xBC)])],
            _ => []
        };
    }
}
