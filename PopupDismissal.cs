using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Midna;

internal static class PopupDismissal
{
    private sealed record Entry(Func<Native.Rect?> Bounds, Func<Native.Rect?> Anchor, Action? Close);
    private static readonly List<Entry> Entries = [];
    private static readonly MouseProcedure Procedure = MouseInput;
    private static Dispatcher? dispatcher;
    private static nint hook;

    internal static Action Watch(FrameworkElement visual, UIElement? anchor, Action? close)
    {
        return Watch(() => PresentationSource.FromVisual(visual) is HwndSource source &&
                Native.GetWindowRect(source.Handle, out var bounds) ? bounds : null,
            () => anchor is FrameworkElement target ? ElementBounds(target) : null, close);
    }

    internal static Action Watch(Func<Native.Rect?> bounds, Func<Native.Rect?> anchor, Action? close)
    {
        var entry = new Entry(bounds, anchor, close);
        Entries.Add(entry);
        if (hook == 0)
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            hook = SetWindowsHookEx(14, Procedure, GetModuleHandle(null), 0);
        }
        return () =>
        {
            Entries.Remove(entry);
            if (Entries.Count == 0 && hook != 0)
            {
                UnhookWindowsHookEx(hook);
                hook = 0;
            }
        };
    }

    internal static Native.Rect? ElementBounds(FrameworkElement visual)
    {
        if (!visual.IsVisible || PresentationSource.FromVisual(visual) is null) return null;
        var first = visual.PointToScreen(new Point());
        var last = visual.PointToScreen(new Point(visual.ActualWidth, visual.ActualHeight));
        return new Native.Rect((int)first.X, (int)first.Y, (int)last.X, (int)last.Y);
    }

    private static nint MouseInput(int code, nint message, nint data)
    {
        if (code >= 0 && message is 0x0201 or 0x0204 or 0x0207 or 0x020B && dispatcher is { } ui)
        {
            var point = Marshal.PtrToStructure<Native.Point>(data);
            var candidates = Entries.ToArray();
            ui.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (candidates.Any(entry => Entries.Contains(entry) && Contains(entry.Bounds(), point))) return;
                foreach (var entry in candidates)
                {
                    if (entry.Close is not null && Entries.Contains(entry) && !Contains(entry.Anchor(), point)) entry.Close();
                }
            }));
        }
        return CallNextHookEx(0, code, message, data);
    }

    private static bool Contains(Native.Rect? rect, Native.Point point) => rect is { } bounds &&
        point.X >= bounds.Left && point.X < bounds.Right && point.Y >= bounds.Top && point.Y < bounds.Bottom;

    private delegate nint MouseProcedure(int code, nint message, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SetWindowsHookEx(int kind, MouseProcedure callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? module);
}
