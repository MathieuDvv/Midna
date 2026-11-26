using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace Midna.Settings;

internal sealed class DockMaterialWindow : DesktopAcrylicSurface
{
    private const uint PlaceMessage = 0x8000 + 41;
    private const uint TintMessage = 0x8000 + 42;
    private readonly nint dock;
    private readonly WindowProcedure procedure;

    internal DockMaterialWindow(Process owner, nint dock) : base("Midna dock Acrylic", 100)
    {
        this.dock = dock;
        procedure = HandleWindow;
        if (!SetWindowSubclass(Handle, procedure, 1, 0))
        {
            Close();
            throw new NotSupportedException("The dock's Acrylic window could not be positioned.");
        }
        Closed += (_, _) =>
        {
            owner.Dispose();
            Application.Current.Exit();
        };
        owner.Exited += (_, _) => DispatcherQueue.TryEnqueue(Close);
        owner.EnableRaisingEvents = true;
    }

    private nint HandleWindow(nint window, uint message, nuint position, nint size, nuint id, nuint data)
    {
        if (message == PlaceMessage)
        {
            int width = (ushort)size;
            int height = (ushort)((long)size >> 16);
            if (width == 0 || height == 0)
            {
                HideSurface();
                return 1;
            }
            double scale = GetDpiForWindow(dock) / 96d;
            int radius = (int)Math.Round(19 * scale);
            int edgeInset = Math.Max(1, (int)Math.Ceiling(scale));
            return PlaceBehind(dock, (short)position, (short)(position >> 16), width, height, radius,
                edgeInset, spanAnchorWidth: true) ? 1 : 0;
        }
        if (message == TintMessage)
        {
            SetOpacity((int)Math.Min(position, 100));
            return 0;
        }
        if (message == 0x0084) return -1; // HTTRANSPARENT.
        if (message == 0x0082) RemoveWindowSubclass(window, procedure, id);
        return DefSubclassProc(window, message, position, size);
    }

    private delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, WindowProcedure handler, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, WindowProcedure handler, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
