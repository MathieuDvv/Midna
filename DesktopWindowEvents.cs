using System;
using System.Runtime.InteropServices;

namespace Midna;

// Out-of-context WinEvents arrive on the dispatcher thread that registered them.
internal sealed class DesktopWindowEvents(Action<bool, bool> changed, Func<nint, bool> tracked) : IDisposable
{
    private const uint Foreground = 0x0003;
    private const uint MinimizeStart = 0x0016, MinimizeEnd = 0x0017;
    private const uint Destroy = 0x8001, Hide = 0x8003, NameChange = 0x800C;
    private WinEventProc? callback;
    private nint[] hooks = [];

    internal bool Listening => hooks.Length > 0 && Array.TrueForAll(hooks, hook => hook != 0);

    internal void Start()
    {
        callback = OnEvent;
        hooks = [Hook(Foreground, Foreground), Hook(MinimizeStart, MinimizeEnd), Hook(Destroy, Hide), Hook(NameChange, NameChange)];
    }

    private nint Hook(uint first, uint last) => SetWinEventHook(first, last, 0, callback!, 0, 0, 2);

    private void OnEvent(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (window == 0 || objectId != 0 || childId != 0) return;
        if (kind == Foreground) changed(true, true);
        else if (kind == Destroy ? tracked(window) : Native.GetAncestor(window, 2) == window) changed(false, kind != NameChange);
    }

    public void Dispose()
    {
        foreach (nint hook in hooks)
            if (hook != 0) UnhookWinEvent(hook);
        hooks = [];
        callback = null;
    }

    private delegate void WinEventProc(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
}
