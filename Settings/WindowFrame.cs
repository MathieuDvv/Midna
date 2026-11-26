using System.Runtime.InteropServices;

namespace Midna.Settings;

internal static class WindowFrame
{
    private static readonly WindowProcedure FrameProcedure = RemoveNonClientArea;
    private static readonly WindowProcedure RoundedProcedure = KeepRoundedFrame;

    internal static void Remove(nint window)
    {
        const int FrameStyles = 0x00C00000 | 0x00040000;
        SetWindowLong(window, -16, GetWindowLong(window, -16) & ~FrameStyles);
        SetWindowSubclass(window, FrameProcedure, 1, 0);
        SetWindowPos(window, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
        SetAttribute(window, 2, 1);
        SetAttribute(window, 34, unchecked((int)0xFFFFFFFE)); // DWMWA_COLOR_NONE.
    }

    internal static void Round(nint window)
    {
        // Keep the one-pixel non-client frame that DWM needs for anti-aliased window corners.
        SetWindowLong(window, -16, GetWindowLong(window, -16) | 0x00040000);
        SetWindowSubclass(window, RoundedProcedure, 1, 0);
        SetAttribute(window, 2, 2);
        SetAttribute(window, 33, 2);
        SetAttribute(window, 34, unchecked((int)0xFFFFFFFE));
        SetWindowPos(window, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
    }

    internal static void SetAttribute(nint window, int attribute, int value) =>
        DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));

    internal static void HideFromTaskbar(nint window)
    {
        const int extendedStyle = -20, toolWindow = 0x80, appWindow = 0x40000;
        SetWindowLong(window, extendedStyle, (GetWindowLong(window, extendedStyle) | toolWindow) & ~appWindow);
    }

    private static nint RemoveNonClientArea(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x0083) return 0; // WM_NCCALCSIZE: use the entire window as the client area.
        if (message == 0x0082) RemoveWindowSubclass(window, FrameProcedure, id);
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private static nint KeepRoundedFrame(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x0083) // The first rectangle is the proposed client area in both forms of WM_NCCALCSIZE.
        {
            for (int offset = 0; offset < 16; offset += 4)
                Marshal.WriteInt32(lParam, offset, Marshal.ReadInt32(lParam, offset) + (offset < 8 ? 1 : -1));
            return 0;
        }
        if (message == 0x0082) RemoveWindowSubclass(window, RoundedProcedure, id);
        nint result = DefSubclassProc(window, message, wParam, lParam);
        return message == 0x0084 && result is >= 10 and <= 17 ? 1 : result;
    }

    private delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, WindowProcedure handler, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, WindowProcedure handler, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
