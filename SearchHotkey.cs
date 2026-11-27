using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Midna;

internal sealed class SearchHotkey : IDisposable
{
    private readonly HwndSource source;
    private readonly Action invoke;
    internal bool Installed { get; }

    internal SearchHotkey(uint modifiers, Action invoke)
    {
        this.invoke = invoke;
        source = new HwndSource(new HwndSourceParameters("Midna Search shortcut") { ParentWindow = (nint)(-3) });
        source.AddHook(Receive);
        Installed = RegisterHotKey(source.Handle, 1, modifiers | 0x4000, 0x20);
    }

    private nint Receive(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == 1)
        {
            handled = true;
            invoke();
        }
        return 0;
    }

    public void Dispose()
    {
        if (Installed) UnregisterHotKey(source.Handle, 1);
        source.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}
