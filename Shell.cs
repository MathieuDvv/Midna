using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Midna;

internal sealed class AppBar : IDisposable
{
    private const uint New = 0, Remove = 1, QueryPosition = 2, SetPosition = 3;
    private static readonly uint Callback = Native.RegisterWindowMessage("Midna.AppBar.Position");
    private readonly HwndSource source;
    private readonly Action changed;
    private bool registered;
    private bool positioned;
    private Native.Rect? lastRequest;
    private Native.Rect lastResult;

    internal AppBar(Action changed)
    {
        this.changed = changed;
        source = new HwndSource(new HwndSourceParameters("Midna work-area reservation", 1, 1)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = Native.ToolWindow | Native.NoActivate
        });
        source.AddHook(Message);
    }

    internal Native.Rect Reserve(Native.Display display, int height, bool bottom)
    {
        var bounds = display.Bounds;
        var rect = bottom ? bounds with { Top = bounds.Bottom - height } : bounds with { Bottom = bounds.Top + height };
        if (!registered)
        {
            Native.Place(source.Handle, rect);
            var registration = Data(source.Handle);
            registration.Callback = Callback;
            registered = Send(New, ref registration) != 0;
            if (!registered) return rect;
        }

        if (lastRequest == rect) return lastResult;
        var position = Data(source.Handle);
        position.Edge = bottom ? 3u : 1u;
        position.Rect = bounds;
        Send(QueryPosition, ref position);
        if (bottom) position.Rect.Top = position.Rect.Bottom - height;
        else position.Rect.Bottom = position.Rect.Top + height;
        if (!positioned || lastResult != position.Rect)
        {
            Send(SetPosition, ref position);
            Native.Place(source.Handle, position.Rect);
            positioned = true;
        }
        lastRequest = rect;
        return lastResult = position.Rect;
    }

    internal void Release()
    {
        if (!registered) return;
        registered = false;
        positioned = false;
        lastRequest = null;
        var data = Data(source.Handle);
        Send(Remove, ref data);
    }

    internal void ExplorerRestarted()
    {
        registered = false;
        positioned = false;
        lastRequest = null;
    }

    private nint Message(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == Callback && wParam == 1 && registered)
        {
            // Position changes are broadcast to all AppBars; unchanged positions need no new reservation.
            lastRequest = null;
            changed();
        }
        return 0;
    }

    public void Dispose()
    {
        Release();
        source.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AppBarData
    {
        internal uint Size;
        internal nint Window;
        internal uint Callback, Edge;
        internal Native.Rect Rect;
        internal nint Param;
    }

    internal static AppBarData Data(nint window) => new() { Size = (uint)Marshal.SizeOf<AppBarData>(), Window = window };
    [DllImport("shell32.dll", EntryPoint = "SHAppBarMessage")] internal static extern nuint Send(uint message, ref AppBarData data);
}

internal sealed class TaskbarLease : IDisposable
{
    private readonly string recovery;
    private uint? original;

    internal TaskbarLease(string directory)
    {
        recovery = Path.Combine(directory, "taskbar-state");
        if (File.Exists(recovery) && uint.TryParse(File.ReadAllText(recovery), out uint previous))
        {
            original = previous;
            Restore();
        }
    }

    internal bool Hide()
    {
        var shell = Native.FindWindow("Shell_TrayWnd", null);
        if (shell == 0) return false;
        var data = AppBar.Data(shell);
        var state = (uint)AppBar.Send(4, ref data);
        if ((state & 1) != 0) return true;

        if (original is null)
        {
            File.WriteAllText(recovery, state.ToString(System.Globalization.CultureInfo.InvariantCulture));
            original = state;
        }
        data.Param = (nint)(state | 1);
        AppBar.Send(10, ref data);
        return ((uint)AppBar.Send(4, ref data) & 1) != 0;
    }

    internal void Restore()
    {
        if (original is not uint state) return;
        var shell = Native.FindWindow("Shell_TrayWnd", null);
        if (shell == 0) return;
        var data = AppBar.Data(shell);
        var current = (uint)AppBar.Send(4, ref data);
        data.Param = (nint)((current & ~1u) | (state & 1));
        if ((current & 1) != (state & 1)) AppBar.Send(10, ref data);
        if (((uint)AppBar.Send(4, ref data) & 1) != (state & 1)) return;
        File.Delete(recovery);
        original = null;
    }

    public void Dispose() => Restore();
}
