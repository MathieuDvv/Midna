using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace Midna;

internal static class Native
{
    internal const int ToolWindow = 0x80;
    internal const int NoActivate = 0x08000000;
    internal const int AppWindow = 0x40000;
    internal const int TopmostStyle = 0x8;
    internal const int WmCommand = 0x0111;
    internal const int WmClose = 0x0010;
    internal const int WmSysCommand = 0x0112;
    private const int WindowCornerPreference = 33;
    internal const int RoundedCorners = 2;
    internal static readonly nint Topmost = -1;
    internal static readonly nint NotTopmost = -2;

    [StructLayout(LayoutKind.Sequential)]
    internal record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    internal record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
        internal Rect Offset(int x, int y) => new(Left + x, Top + y, Right + x, Bottom + y);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal Rect Bounds, Work;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device;
    }

    internal record Display(nint Handle, string Device, Rect Bounds, int Dpi, bool IsPrimary)
    {
        internal int Pixels(double dip) => (int)Math.Round(dip * Dpi / 96.0);
        internal double Dips(int pixels) => pixels * 96.0 / Dpi;
    }

    internal delegate bool WindowCallback(nint window, nint unused);
    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint unused);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out int x, out int y);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] internal static extern bool EnumChildWindows(nint window, WindowCallback callback, nint data);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern nint GetShellWindow();
    [DllImport("user32.dll")] internal static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] internal static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] internal static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] internal static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool GetClipCursor(out Rect bounds);
    [DllImport("user32.dll")] private static extern bool ClipCursor(ref Rect bounds);
    [DllImport("user32.dll")] private static extern bool ClipCursor(nint bounds);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint LoadCursor(nint instance, nint cursor);
    [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint window, nint region);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] internal static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] internal static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] internal static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindow(string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] internal static extern nint SendMessageTimeout(nint window,
        int message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetBounds(nint window, int attribute, out Rect value, int size);
    [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
    [DllImport("user32.dll")] internal static extern nint GetMenu(nint window);
    [DllImport("user32.dll")] internal static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] internal static extern nint GetSubMenu(nint menu, int index);
    [DllImport("user32.dll")] internal static extern uint GetMenuItemID(nint menu, int index);
    [DllImport("user32.dll")] internal static extern uint GetMenuState(nint menu, uint index, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetMenuString(nint menu, uint index, StringBuilder result, int count, uint flags);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);

    [StructLayout(LayoutKind.Sequential)] private record struct Margins(int Left, int Right, int Top, int Bottom);
    [StructLayout(LayoutKind.Sequential)] private struct Input { internal uint Type; internal InputData Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData
    {
        [FieldOffset(0)] internal KeyboardInput Keyboard;
        [FieldOffset(0)] internal MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] private record struct KeyboardInput(ushort Key, ushort Scan, uint Flags, uint Time, nint Extra);
    [StructLayout(LayoutKind.Sequential)] private record struct MouseInput(int X, int Y, uint Data, uint Flags, uint Time, nint Extra);

    internal static nint Handle(Window window) => new WindowInteropHelper(window).Handle;
    internal static int WindowStyle(nint window) => GetWindowLong(window, -20);
    internal static int StandardWindowStyle(nint window) => GetWindowLong(window, -16);
    internal static void IgnoreMouse(nint window) => SetWindowLong(window, -20, WindowStyle(window) | 0x20);
    internal static void MakeToolWindow(nint window)
    {
        SetWindowLong(window, -20, (WindowStyle(window) | ToolWindow | NoActivate) & ~AppWindow);
        int exempt = 1;
        DwmSetWindowAttribute(window, 12, ref exempt, sizeof(int));
    }

    internal static void AllowActivation(nint window, bool allow)
    {
        int style = WindowStyle(window);
        int next = allow ? style & ~NoActivate : style | NoActivate;
        if (next != style) SetWindowLong(window, -20, next);
    }

    internal static bool IsCloaked(nint window) => DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
    internal static bool TryVisibleBounds(nint window, out Rect bounds) =>
        DwmGetBounds(window, 9, out bounds, Marshal.SizeOf<Rect>()) >= 0 || GetWindowRect(window, out bounds);

    internal static bool IsFullscreen(nint window, Display display)
    {
        if (window == 0 || window == GetShellWindow() || !IsWindowVisible(window) || IsIconic(window) ||
            IsCloaked(window) || Class(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;

        // Fullscreen transitions can retain both WS_MAXIMIZE and the caption style on custom frames.
        const int caption = 0x00C00000;
        bool maximizedWithCaption = IsZoomed(window) && (StandardWindowStyle(window) & caption) == caption;
        if (!maximizedWithCaption && TryVisibleBounds(window, out var frame) && Covers(frame)) return true;
        if (!GetClientRect(window, out var client)) return false;
        Point topLeft = new(client.Left, client.Top), bottomRight = new(client.Right, client.Bottom);
        return ClientToScreen(window, ref topLeft) && ClientToScreen(window, ref bottomRight) &&
            Covers(new(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y));

        bool Covers(Rect bounds)
        {
            var screen = display.Bounds;
            int tolerance = display.Pixels(2);
            return bounds.Left <= screen.Left + tolerance && bounds.Top <= screen.Top + tolerance &&
                bounds.Right >= screen.Right - tolerance && bounds.Bottom >= screen.Bottom - tolerance;
        }
    }

    internal static bool TryGetCornerPreference(nint window, out int preference) =>
        DwmGetWindowAttribute(window, WindowCornerPreference, out preference, sizeof(int)) >= 0;

    internal static bool SetCornerPreference(nint window, int preference) =>
        DwmSetWindowAttribute(window, WindowCornerPreference, ref preference, sizeof(int)) >= 0;

    internal static string Title(nint window)
    {
        var text = new StringBuilder(512);
        GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    internal static string Class(nint window)
    {
        var text = new StringBuilder(256);
        GetClassName(window, text, text.Capacity);
        return text.ToString();
    }

    internal static IReadOnlyList<Display> Displays()
    {
        var displays = new List<Display>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var dpi = GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? x : 96;
                displays.Add(new Display(monitor, info.Device, info.Bounds, dpi, (info.Flags & 1) != 0));
            }
            return true;
        }, 0);
        return displays;
    }

    internal static nint RootWindowAt(Point point) => GetAncestor(WindowFromPoint(point), 2);

    internal static Rect WorkArea(Display display) => WorkArea(display.Handle, display.Bounds);

    internal static Rect WorkArea(nint monitor, Rect fallback)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) ? info.Work : fallback;
    }

    /// <summary>The configured tint strength for shell surfaces and wallpaper blur.</summary>
    internal static double AcrylicStrength { get; set; } = 1;

    internal static bool SupportsSystemBackdrop => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    internal static bool ApplySystemBackdrop(HwndSource source, int material)
    {
        if (!SupportsSystemBackdrop || SystemParameters.HighContrast || (WindowStyle(source.Handle) & 0x80000) != 0) return false;
        var frame = new Margins(-1, -1, -1, -1);
        int dark = Theme.IsDark ? 1 : 0;
        DwmSetWindowAttribute(source.Handle, 20, ref dark, sizeof(int));
        if (DwmExtendFrameIntoClientArea(source.Handle, ref frame) < 0 ||
            DwmSetWindowAttribute(source.Handle, 38, ref material, sizeof(int)) < 0) return false;
        if (source.CompositionTarget is { } target) target.BackgroundColor = System.Windows.Media.Colors.Transparent;
        SetCornerPreference(source.Handle, RoundedCorners);
        return true;
    }

    internal static void RoundRegion(nint window, int width, int height, int radius)
    {
        SetCornerPreference(window, 1);
        int noBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(window, 34, ref noBorder, sizeof(int));
        SetRoundedRegion(window, width, height, radius);
    }

    internal static bool SetRoundedRegion(nint window, int width, int height, int radius)
    {
        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
        if (region == 0) return false;
        if (SetWindowRgn(window, region, true) != 0) return true;
        DeleteObject(region);
        return false;
    }

    internal static void ClearWindowRegion(nint window) => SetWindowRgn(window, 0, true);

    internal static bool HasWindowRegion(nint window)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        if (region == 0) return true;
        try { return GetWindowRgn(window, region) != 0; }
        finally { DeleteObject(region); }
    }

    internal static void ShowArrowCursor() => SetCursor(LoadCursor(0, 32512));

    internal static void Place(nint window, Rect rect) =>
        SetWindowPos(window, Topmost, rect.Left, rect.Top, rect.Width, rect.Height, 0x0010 | 0x0200);

    internal static void MoveWithoutRestacking(nint window, Rect rect) =>
        SetWindowPos(window, 0, rect.Left, rect.Top, rect.Width, rect.Height, 0x0004 | 0x0010 | 0x0200);

    internal static void Restack(nint window, nint after) =>
        SetWindowPos(window, after, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200 | 0x4000);

    internal static void WindowsShortcut(ushort? key = null)
    {
        const ushort windows = 0x5B;
        Shortcut(key is ushort code ? [windows, code] : [windows]);
    }

    internal static void Shortcut(params ushort[] codes)
    {
        var inputs = new Input[codes.Length * 2];
        for (int index = 0; index < codes.Length; index++)
        {
            var code = codes[index];
            bool extended = code is 0x5B or 0x5C or 0x5D or 0xA3 or 0xA5 or >= 0x21 and <= 0x2E;
            inputs[index] = Keyboard(code, false, extended);
            inputs[inputs.Length - index - 1] = Keyboard(code, true, extended);
        }
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    internal static async Task TrayMenuShortcut(ushort[] keys)
    {
        // Explorer moves the pointer to the focused notification icon for keyboard context requests.
        // Confine it only for the dispatch, then release on a worker even if the UI thread is busy.
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        var desktop = new Rect(left, top, left + GetSystemMetrics(78), top + GetSystemMetrics(79));
        if (!GetClipCursor(out var previous) || previous != desktop || !GetCursorPos(out var point))
        {
            Shortcut(keys);
            return;
        }
        var atPointer = new Rect(point.X, point.Y, point.X + 1, point.Y + 1);
        if (!ClipCursor(ref atPointer))
        {
            Shortcut(keys);
            return;
        }
        try
        {
            Shortcut(keys);
            await Task.Delay(90).ConfigureAwait(false);
        }
        finally
        {
            if (GetClipCursor(out var current) && current == atPointer) ClipCursor(0);
        }
    }

    private static Input Keyboard(ushort key, bool up, bool extended = false) => new()
    {
        Type = 1,
        Data = new InputData { Keyboard = new KeyboardInput(key, 0, (up ? 2u : 0u) | (extended ? 1u : 0u), 0, 0) }
    };

    internal static bool ReplaceTypedText(int erase, string value)
    {
        var inputs = new Input[(erase + value.Length) * 2];
        for (int index = 0; index < erase; index++)
        {
            inputs[index * 2] = Keyboard(8, false);
            inputs[index * 2 + 1] = Keyboard(8, true);
        }
        for (int index = 0; index < value.Length; index++)
        {
            int at = (erase + index) * 2;
            inputs[at] = new() { Type = 1, Data = new() { Keyboard = new(0, value[index], 4, 0, 0) } };
            inputs[at + 1] = new() { Type = 1, Data = new() { Keyboard = new(0, value[index], 6, 0, 0) } };
        }
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    /// <summary>
    /// Brings one of Midna's own windows to the front for something the user just asked for. Windows refuses this when the
    /// request arrived through another program, unless the thread in front shares its input for a moment.
    /// </summary>
    internal static void TakeForeground(nint window)
    {
        SetForegroundWindow(window);
        nint front = GetForegroundWindow();
        if (front == window) return;
        uint other = front == 0 ? 0 : GetWindowThreadProcessId(front, out _), own = GetCurrentThreadId();
        if (other == 0 || other == own || !AttachThreadInput(own, other, true)) return;
        try { SetForegroundWindow(window); }
        finally { AttachThreadInput(own, other, false); }
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint thread, uint other, bool attach);

    /// <summary>Presses an unassigned key, so releasing the Windows key doesn't open Start.</summary>
    internal static void MaskWindowsKey() => Shortcut(0xE8);

    internal static bool ReleaseWindowsTap(ushort key, bool extended)
    {
        // Mask the bare release with an unassigned key so Explorer sees a completed chord.
        const ushort mask = 0xE8;
        Input[] inputs = [Keyboard(mask, false), Keyboard(mask, true), Keyboard(key, true, extended)];
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    internal static void Activate(nint window)
    {
        if (!IsWindow(window)) return;
        if (IsIconic(window)) ShowWindowAsync(window, 9);
        SetForegroundWindow(window);
    }
}
