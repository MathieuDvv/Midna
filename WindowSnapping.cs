using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Midna;

internal enum SnapPosition
{
    LeftHalf, RightHalf, TopHalf, BottomHalf, Fill, Center,
    LeftThird, CenterThird, RightThird, LeftTwoThirds, RightTwoThirds,
    TopLeft, TopRight, BottomLeft, BottomRight, PreviousDisplay, NextDisplay, Restore
}

/// <summary>
/// Keyboard and menu window layouts for when Midna is not arranging windows itself. Windows land inside the work area,
/// which already leaves room for Midna's menu bar and dock, with a small gap.
/// </summary>
internal static class WindowSnapping
{
    private const double GapDip = 6;
    private static readonly Dictionary<nint, Native.Rect> Unsnapped = [];

    /// <summary>On while snapping is enabled and Midna is not arranging windows.</summary>
    internal static bool Available { get; set; }

    internal static readonly (string Label, SnapPosition Position, string? Shortcut)[] Choices =
    [
        ("Left Half", SnapPosition.LeftHalf, "Ctrl+Alt+Left"),
        ("Right Half", SnapPosition.RightHalf, "Ctrl+Alt+Right"),
        ("Top Half", SnapPosition.TopHalf, "Ctrl+Alt+Up"),
        ("Bottom Half", SnapPosition.BottomHalf, "Ctrl+Alt+Down"),
        ("Fill", SnapPosition.Fill, "Ctrl+Alt+Enter"),
        ("Center", SnapPosition.Center, null),
        ("Left Third", SnapPosition.LeftThird, null),
        ("Center Third", SnapPosition.CenterThird, null),
        ("Right Third", SnapPosition.RightThird, null),
        ("Left Two Thirds", SnapPosition.LeftTwoThirds, null),
        ("Right Two Thirds", SnapPosition.RightTwoThirds, null),
        ("Top Left", SnapPosition.TopLeft, "Ctrl+Alt+Home"),
        ("Top Right", SnapPosition.TopRight, "Ctrl+Alt+PgUp"),
        ("Bottom Left", SnapPosition.BottomLeft, "Ctrl+Alt+End"),
        ("Bottom Right", SnapPosition.BottomRight, "Ctrl+Alt+PgDn"),
        ("Previous Display", SnapPosition.PreviousDisplay, "Ctrl+Alt+Shift+Left"),
        ("Next Display", SnapPosition.NextDisplay, "Ctrl+Alt+Shift+Right"),
        ("Restore", SnapPosition.Restore, "Ctrl+Alt+Backspace")
    ];

    internal static SnapPosition? Parse(string name) => Choices.FirstOrDefault(choice =>
        choice.Position.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)) is { Label: not null } found ? found.Position : null;

    /// <summary>The Snap submenu for an app's Window menu.</summary>
    internal static MenuEntry Menu(nint window) => new("Snap", Children: Choices.Select(choice =>
        new MenuEntry(choice.Label, () => Snap(window, choice.Position), Shortcut: choice.Shortcut))
        .SelectMany((entry, index) => index is 5 or 11 or 15 or 17 ? new[] { MenuEntry.Separator, entry } : [entry]).ToArray());

    /// <summary>Moves <paramref name="window"/>; pressing Left or Right half again steps through ½, ⅔ and ⅓.</summary>
    internal static bool Snap(nint window, SnapPosition position)
    {
        if (!Movable(window)) return false;
        if (position == SnapPosition.Restore)
        {
            if (!Unsnapped.Remove(window, out var original)) return false;
            if (Native.IsZoomed(window)) ShowWindow(window, 9);
            return Place(window, original, frame: false);
        }
        if (Native.IsIconic(window) || Native.IsZoomed(window)) ShowWindow(window, 9); // SW_RESTORE
        if (!Native.GetWindowRect(window, out var current)) return false;
        var visible = VisibleBounds(window, current);

        var displays = Native.Displays();
        nint monitor = Native.MonitorFromWindow(window, 2);
        int index = Math.Max(0, displays.ToList().FindIndex(display => display.Handle == monitor));
        if (displays.Count == 0) return false;
        if (position is SnapPosition.NextDisplay or SnapPosition.PreviousDisplay)
        {
            if (displays.Count < 2) return false;
            var ordered = displays.OrderBy(display => display.Bounds.Left).ThenBy(display => display.Bounds.Top).ToList();
            int at = Math.Max(0, ordered.FindIndex(display => display.Handle == monitor));
            var from = Native.WorkArea(ordered[at]);
            var to = Native.WorkArea(ordered[(at + (position == SnapPosition.NextDisplay ? 1 : ordered.Count - 1)) % ordered.Count]);
            Remember(window, current);
            // Keep the window's relative place and size in the new work area.
            double sx = to.Width / (double)Math.Max(1, from.Width), sy = to.Height / (double)Math.Max(1, from.Height);
            int left = to.Left + (int)Math.Round((visible.Left - from.Left) * sx), top = to.Top + (int)Math.Round((visible.Top - from.Top) * sy);
            int width = Math.Min(to.Width, (int)Math.Round(visible.Width * sx)), height = Math.Min(to.Height, (int)Math.Round(visible.Height * sy));
            left = Math.Clamp(left, to.Left, to.Right - width);
            top = Math.Clamp(top, to.Top, to.Bottom - height);
            return Place(window, new Native.Rect(left, top, left + width, top + height), frame: true);
        }

        var display = displays[index];
        var area = Native.WorkArea(display);
        int gap = display.Pixels(GapDip);
        var inner = new Native.Rect(area.Left + gap, area.Top + gap, area.Right - gap, area.Bottom - gap);
        // Step through sizes when the same key is pressed again, as Rectangle does on macOS.
        if (position is SnapPosition.LeftHalf or SnapPosition.RightHalf)
        {
            bool left = position == SnapPosition.LeftHalf;
            var cycle = left ? new[] { SnapPosition.LeftHalf, SnapPosition.LeftTwoThirds, SnapPosition.LeftThird }
                : [SnapPosition.RightHalf, SnapPosition.RightTwoThirds, SnapPosition.RightThird];
            int step = Array.FindIndex(cycle, candidate => Near(visible, Layout(candidate, inner, gap), gap));
            position = cycle[(step + 1) % cycle.Length];
        }
        Remember(window, current);
        return Place(window, Layout(position, inner, gap), frame: true);
    }

    private static Native.Rect Layout(SnapPosition position, Native.Rect area, int gap)
    {
        int half = gap / 2;
        int Column(double fraction) => area.Left + (int)Math.Round(area.Width * fraction);
        int Row(double fraction) => area.Top + (int)Math.Round(area.Height * fraction);
        Native.Rect Span(double left, double top, double right, double bottom) => new(
            Column(left) + (left > 0 ? half : 0), Row(top) + (top > 0 ? half : 0),
            Column(right) - (right < 1 ? gap - half : 0), Row(bottom) - (bottom < 1 ? gap - half : 0));
        return position switch
        {
            SnapPosition.LeftHalf => Span(0, 0, .5, 1),
            SnapPosition.RightHalf => Span(.5, 0, 1, 1),
            SnapPosition.TopHalf => Span(0, 0, 1, .5),
            SnapPosition.BottomHalf => Span(0, .5, 1, 1),
            SnapPosition.LeftThird => Span(0, 0, 1 / 3d, 1),
            SnapPosition.CenterThird => Span(1 / 3d, 0, 2 / 3d, 1),
            SnapPosition.RightThird => Span(2 / 3d, 0, 1, 1),
            SnapPosition.LeftTwoThirds => Span(0, 0, 2 / 3d, 1),
            SnapPosition.RightTwoThirds => Span(1 / 3d, 0, 1, 1),
            SnapPosition.TopLeft => Span(0, 0, .5, .5),
            SnapPosition.TopRight => Span(.5, 0, 1, .5),
            SnapPosition.BottomLeft => Span(0, .5, .5, 1),
            SnapPosition.BottomRight => Span(.5, .5, 1, 1),
            SnapPosition.Center => Span(1 / 6d, 1 / 8d, 5 / 6d, 7 / 8d),
            _ => area
        };
    }

    private static bool Near(Native.Rect a, Native.Rect b, int tolerance) =>
        Math.Abs(a.Left - b.Left) <= tolerance && Math.Abs(a.Top - b.Top) <= tolerance &&
        Math.Abs(a.Right - b.Right) <= tolerance && Math.Abs(a.Bottom - b.Bottom) <= tolerance;

    private static void Remember(nint window, Native.Rect bounds)
    {
        if (Unsnapped.Count > 64)
            foreach (var stale in Unsnapped.Keys.Where(handle => !Native.IsWindow(handle)).ToArray()) Unsnapped.Remove(stale);
        Unsnapped.TryAdd(window, bounds);
    }

    /// <summary>Places the visible frame at <paramref name="target"/>, growing the window by its invisible resize borders.</summary>
    private static bool Place(nint window, Native.Rect target, bool frame)
    {
        if (frame && Native.GetWindowRect(window, out var outer))
        {
            var visible = VisibleBounds(window, outer);
            target = new Native.Rect(target.Left - (visible.Left - outer.Left), target.Top - (visible.Top - outer.Top),
                target.Right + (outer.Right - visible.Right), target.Bottom + (outer.Bottom - visible.Bottom));
        }
        const uint flags = 0x0004 | 0x0010 | 0x0200; // SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER
        return Native.SetWindowPos(window, 0, target.Left, target.Top, target.Width, target.Height, flags);
    }

    private static Native.Rect VisibleBounds(nint window, Native.Rect fallback) =>
        DwmGetWindowAttribute(window, 9, out var bounds, Marshal.SizeOf<Native.Rect>()) == 0 && bounds.Width > 0 ? bounds : fallback;

    /// <summary>Ordinary top-level app windows only: not Midna's, the desktop, or fixed-size dialogs.</summary>
    internal static bool Movable(nint window)
    {
        if (window == 0 || !Native.IsWindow(window) || !Native.IsWindowVisible(window) || window == Native.GetShellWindow()) return false;
        Native.GetWindowThreadProcessId(window, out uint process);
        if (process == Environment.ProcessId) return false;
        if (Native.Class(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        const int thickFrame = 0x00040000;
        return (Native.StandardWindowStyle(window) & thickFrame) != 0;
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Native.Rect value, int size);
}

/// <summary>Registers the snapping shortcuts on one hidden window; shortcuts another app owns are skipped.</summary>
internal sealed class SnapHotkeys : IDisposable
{
    private const uint Alt = 0x1, Control = 0x2, Shift = 0x4;
    private static readonly (uint Modifiers, uint Key, SnapPosition Position)[] Bindings =
    [
        (Control | Alt, 0x25, SnapPosition.LeftHalf), (Control | Alt, 0x27, SnapPosition.RightHalf),
        (Control | Alt, 0x26, SnapPosition.TopHalf), (Control | Alt, 0x28, SnapPosition.BottomHalf),
        (Control | Alt, 0x0D, SnapPosition.Fill), (Control | Alt, 0x08, SnapPosition.Restore),
        (Control | Alt, 0x24, SnapPosition.TopLeft), (Control | Alt, 0x21, SnapPosition.TopRight),
        (Control | Alt, 0x23, SnapPosition.BottomLeft), (Control | Alt, 0x22, SnapPosition.BottomRight),
        (Control | Alt | Shift, 0x25, SnapPosition.PreviousDisplay), (Control | Alt | Shift, 0x27, SnapPosition.NextDisplay)
    ];
    private readonly HwndSource source;
    private readonly bool[] installed = new bool[Bindings.Length];
    private readonly Func<bool> enabled;

    internal SnapHotkeys(Func<bool> enabled)
    {
        this.enabled = enabled;
        source = new HwndSource(new HwndSourceParameters("Midna window snapping") { ParentWindow = (nint)(-3) });
        source.AddHook(Receive);
        for (int i = 0; i < Bindings.Length; i++)
            installed[i] = RegisterHotKey(source.Handle, i + 1, Bindings[i].Modifiers | 0x4000, Bindings[i].Key);
    }

    internal int Installed => installed.Count(value => value);
    internal IEnumerable<KeyboardShortcut> ActiveShortcuts =>
        Bindings.Where((_, index) => installed[index]).Select(binding => new KeyboardShortcut(binding.Modifiers, binding.Key, "snap"));

    private nint Receive(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0312 || wParam is < 1 || (int)wParam > Bindings.Length) return 0;
        handled = true;
        if (enabled()) WindowSnapping.Snap(Native.GetForegroundWindow(), Bindings[(int)wParam - 1].Position);
        return 0;
    }

    public void Dispose()
    {
        for (int i = 0; i < Bindings.Length; i++)
            if (installed[i]) UnregisterHotKey(source.Handle, i + 1);
        source.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}
