using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Midna;

internal sealed class WindowsKeyGesture
{
    private int down;
    private bool chord;
    internal bool WindowsHeld => down != 0;

    /// <summary>The Windows key was used for something, so letting go of it opens nothing.</summary>
    internal void NoteChord() { if (down != 0) chord = true; }

    internal bool Update(uint key, bool released, bool anotherKeyHeld = false)
    {
        int bit = key == 0x5B ? 1 : key == 0x5C ? 2 : 0;
        if (bit == 0)
        {
            NoteChord();
            return false;
        }
        if (!released)
        {
            if (down == 0) chord = anotherKeyHeld;
            else if ((down & bit) == 0) chord = true;
            down |= bit;
            return false;
        }
        if ((down & bit) == 0) return false;
        down &= ~bit;
        return down == 0 && !chord && !anotherKeyHeld;
    }
}

internal sealed class WindowsKeyHook : IDisposable
{
    private volatile Action? tapped;
    private readonly Func<uint, bool, bool>? fileGesture;
    private readonly Action<BarPanelKind>? shortcut;
    private readonly Action<bool>? search;
    private readonly Func<uint, uint, bool, bool>? expandSnippet;
    private readonly Dispatcher owner;
    private readonly Thread thread;
    private readonly WindowsKeyGesture gesture = new();
    private readonly HashSet<uint> held = [];
    private readonly HookProcedure callback;
    private Dispatcher? inputDispatcher;
    private nint hook;
    private bool disposed, interceptedSpace, spaceStartedSearch, searchChord;
    private volatile bool searchChordEnabled;
    // Windows key and drag: a mouse hook that exists only while the key is held, so it costs nothing otherwise.
    private readonly HookProcedure mouseCallback;
    private volatile Func<Native.Point, bool>? carry;
    private volatile Action? carryEnded;
    private nint mouseHook;
    // Set when Windows was kept from seeing what the Windows key was used for.
    private bool carrying, hidden;
    private uint panelKey;
    private volatile bool panelChordEnabled;
    internal bool Installed => hook != 0;

    internal WindowsKeyHook(Dispatcher owner, Action? tapped, Action<BarPanelKind>? shortcut = null,
        Func<uint, bool, bool>? fileGesture = null, Action<bool>? search = null, Func<uint, uint, bool, bool>? expandSnippet = null)
    {
        this.owner = owner;
        this.tapped = tapped;
        this.shortcut = shortcut;
        this.fileGesture = fileGesture;
        this.search = search;
        this.expandSnippet = expandSnippet;
        callback = Handle;
        mouseCallback = HandleMouse;
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            inputDispatcher = Dispatcher.CurrentDispatcher;
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            ready.Set();
            if (hook == 0) return;
            try { Dispatcher.Run(); }
            finally { UnhookWindowsHookEx(hook); hook = 0; WatchMouse(false); }
        }) { IsBackground = true, Name = "Midna keyboard gestures" };
        thread.Start();
        ready.Wait();
    }

    internal void SetWindowsTap(Action? handler) => tapped = handler;
    /// <summary>Windows+A and Windows+N open Midna's panels, unless no menu bar is on screen to hang them from.</summary>
    internal void EnablePanelChords(bool enabled) => panelChordEnabled = enabled;
    internal void EnableSearchChord(bool enabled) => searchChordEnabled = enabled;

    /// <summary>Lets a drag with the Windows key held move a window from anywhere inside it.</summary>
    internal void SetCarry(Func<Native.Point, bool>? start, Action ended) => (carryEnded, carry) = (ended, start);

    private void WatchMouse(bool watch)
    {
        if (watch == (mouseHook != 0)) return;
        if (watch) mouseHook = SetWindowsHookEx(14, mouseCallback, GetModuleHandle(null), 0);
        else { UnhookWindowsHookEx(mouseHook); mouseHook = 0; }
    }

    private nint HandleMouse(int code, nint message, nint data)
    {
        if (code >= 0 && !disposed)
        {
            if (message == 0x0201 && !carrying && gesture.WindowsHeld && !Held(0x11) && !Held(0x12) &&
                carry?.Invoke(Marshal.PtrToStructure<Native.Point>(data)) == true)
            {
                carrying = hidden = true;
                gesture.NoteChord();
                return 1;
            }
            if (message == 0x0202 && carrying)
            {
                carrying = false;
                carryEnded?.Invoke();
                if (!gesture.WindowsHeld) WatchMouse(false);
                return 1;
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    private nint Handle(int code, nint message, nint data)
    {
        if (code >= 0 && !disposed)
        {
            var key = Marshal.PtrToStructure<KeyboardEvent>(data);
            if ((key.Flags & 0x80) == 0 && key.Key is 0x4B or 0x50 or 0x56 && (Held(0x5B) || Held(0x5C))) NativePanelGuard.AllowBriefly();
            if ((key.Flags & 0x10) != 0)
            {
                // Mouse and macro software press these too.
                if (key.Key is 0x41 or 0x4E && HandlePanelChord(key.Key, (key.Flags & 0x80) != 0, Held(0x5B) || Held(0x5C)))
                {
                    if (key.Key == panelKey) Native.MaskWindowsKey();
                    return 1;
                }
            }
            else // Other injected events must pass through, including Midna's own shortcuts.
            {
                bool released = (key.Flags & 0x80) != 0;
                var handleTap = tapped;
                bool windows = key.Key is 0x5B or 0x5C;
                bool modified = Held(0x10) || Held(0x11) || Held(0x12);
                if (key.Key == ExplorerFilePreview.Space && search is not null && (searchChordEnabled || interceptedSpace || spaceStartedSearch))
                {
                    if (interceptedSpace || searchChordEnabled && !released && !Held((int)ExplorerFilePreview.Space) &&
                        gesture.WindowsHeld && !modified && !held.Any(code => Held((int)code)))
                    {
                        gesture.Update(key.Key, released);
                        interceptedSpace = !released;
                        if (!released) StartSearchChord();
                        return 1;
                    }
                    if (spaceStartedSearch)
                    {
                        if (!released) return 1; // The initial Space down reached the focused app.
                        spaceStartedSearch = false;
                    }
                }
                if (windows && !released && !gesture.WindowsHeld && search is not null && searchChordEnabled &&
                    !spaceStartedSearch && !modified && Held((int)ExplorerFilePreview.Space) &&
                    !Held(1) && !Held(2) && !held.Any(code => code != ExplorerFilePreview.Space && Held((int)code)))
                {
                    spaceStartedSearch = true;
                    StartSearchChord();
                }
                if (fileGesture?.Invoke(key.Key, released) == true) return 1;
                if (expandSnippet?.Invoke(key.Key, key.Scan, released) == true) return 1;
                if (key.Key is 0x41 or 0x4E && HandlePanelChord(key.Key, released, gesture.WindowsHeld)) return 1;
                if (!windows)
                {
                    if (released) held.Remove(key.Key);
                    else if (held.Add(key.Key) && handleTap is not null && gesture.WindowsHeld && !modified)
                    {
                        if (key.Key is 0x42 or 0x54)
                            owner.BeginInvoke(DispatcherPriority.Normal, new Action(ShellFlyouts.AllowNativeTaskbar));
                    }
                }
                bool another = windows && (modified || Held(1) || Held(2) ||
                    Held((int)ExplorerFilePreview.Space) || held.Any(code => Held((int)code)));
                bool tappedWindows = gesture.Update(key.Key, released, another);
                if (windows) WatchMouse(carrying || gesture.WindowsHeld && carry is not null);
                if (windows && released && !gesture.WindowsHeld && hidden)
                {
                    // Windows never saw the click or the key, so without this the release would open its Start menu.
                    hidden = false;
                    if (Native.ReleaseWindowsTap((ushort)key.Key, (key.Flags & 1) != 0)) return 1;
                }
                if (windows && released && !gesture.WindowsHeld && searchChord)
                {
                    searchChord = false;
                    bool masked = Native.ReleaseWindowsTap((ushort)key.Key, (key.Flags & 1) != 0);
                    owner.BeginInvoke(DispatcherPriority.Send, new Action(() => search!(true)));
                    if (masked) return 1;
                }
                else if (tappedWindows && handleTap is not null && Native.ReleaseWindowsTap((ushort)key.Key, (key.Flags & 1) != 0))
                {
                    owner.BeginInvoke(DispatcherPriority.Input, handleTap);
                    return 1;
                }
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    /// <summary>Midna's own panels take the place of Windows' quick settings and notifications.</summary>
    private bool HandlePanelChord(uint key, bool released, bool windowsHeld)
    {
        if (shortcut is null) return false;
        if (panelKey == key)
        {
            if (released) panelKey = 0;
            return true;
        }
        if (released || !panelChordEnabled || !windowsHeld || Held(0x10) || Held(0x11) || Held(0x12)) return false;
        panelKey = key;
        if (gesture.WindowsHeld)
        {
            gesture.NoteChord();
            hidden = true;
        }
        var panel = key == 0x41 ? BarPanelKind.ControlCenter : BarPanelKind.Notifications;
        owner.BeginInvoke(DispatcherPriority.Normal, new Action(() => shortcut(panel)));
        return true;
    }

    private void StartSearchChord()
    {
        if (searchChord) return;
        searchChord = true;
        owner.BeginInvoke(DispatcherPriority.Send, new Action(() => search!(false)));
    }

    private static bool Held(int key) => (Native.GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        inputDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        thread.Join(TimeSpan.FromMilliseconds(400));
    }

    [StructLayout(LayoutKind.Sequential)] private struct KeyboardEvent { internal uint Key, Scan, Flags, Time; internal nint Extra; }
    private delegate nint HookProcedure(int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")] private static extern nint SetWindowsHookEx(int hookType, HookProcedure callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? module);
}

internal sealed class DesktopPeek
{
    private readonly DispatcherTimer hover = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(380) };
    private readonly Func<IReadOnlyList<DesktopWindow>> windows;
    private Task pending = Task.CompletedTask;
    private Session? preview;
    private Session? shown;

    private sealed class Session(nint foreground)
    {
        internal nint Foreground { get; } = foreground;
        internal List<MinimizedWindow> Windows { get; } = [];
        internal long Started;
        internal bool Leaving;
    }

    private readonly record struct MinimizedWindow(nint Handle, uint Process, uint Thread, bool Maximized);

    internal DesktopPeek(Func<IReadOnlyList<DesktopWindow>> windows)
    {
        this.windows = windows;
        hover.Tick += (_, _) =>
        {
            hover.Stop();
            if (shown is { } previous && (!pending.IsCompleted || !DesktopWasLeft(previous))) return;
            shown = null;
            preview = Reveal();
        };
    }

    internal void Begin()
    {
        if (preview is null) hover.Start();
    }

    internal void End()
    {
        hover.Stop();
        var session = preview;
        preview = null;
        if (session is not null)
        {
            session.Leaving = true;
            pending = Restore(pending, session);
        }
    }

    internal void Finish() => End();

    internal void Toggle()
    {
        hover.Stop();
        if (preview is not null)
        {
            shown = preview;
            preview = null;
        }
        else if (shown is { } previous)
        {
            shown = null;
            pending = Restore(pending, previous);
        }
        else shown = Reveal();
    }

    private bool DesktopWasLeft(Session session)
    {
        if (session.Windows.Any(item => SameWindow(item) && Visible(item.Handle))) return true;
        nint foreground = Native.GetForegroundWindow();
        return Visible(foreground) && windows().Any(window => window.Handle == foreground);
    }

    private static bool Visible(nint handle) => Native.IsWindowVisible(handle) && !Native.IsIconic(handle) && !Native.IsCloaked(handle);

    private static bool SameWindow(MinimizedWindow item) =>
        Native.GetWindowThreadProcessId(item.Handle, out uint process) == item.Thread && process == item.Process;

    private Session Reveal()
    {
        var session = new Session(Native.GetForegroundWindow());
        pending = Minimize(pending, session);
        return session;
    }

    private async Task Minimize(Task previous, Session session)
    {
        await previous;
        if (session.Leaving) return;
        var candidates = new List<MinimizedWindow>();
        foreach (var handle in windows().Select(window => window.Handle).Distinct())
        {
            if (!Visible(handle)) continue;
            uint thread = Native.GetWindowThreadProcessId(handle, out uint process);
            if (thread != 0) candidates.Add(new MinimizedWindow(handle, process, thread, Native.IsZoomed(handle)));
        }
        session.Started = Environment.TickCount64;
        // Keep focus on the current app until the other windows have moved out of view.
        foreach (var item in candidates.OrderBy(item => item.Handle == session.Foreground))
        {
            if (session.Leaving) break;
            if (Native.ShowWindowAsync(item.Handle, 7)) session.Windows.Add(item); // SW_SHOWMINNOACTIVE
        }
    }

    private async Task Restore(Task previous, Session session)
    {
        await previous;
        bool recent = Environment.TickCount64 - session.Started < 500;
        bool restored = false;
        foreach (var item in session.Windows.AsEnumerable().Reverse().OrderBy(item => item.Handle == session.Foreground))
        {
            if (!SameWindow(item)) continue;
            if (!Native.IsWindowVisible(item.Handle) || Native.IsCloaked(item.Handle) || !recent && !Native.IsIconic(item.Handle)) continue;
            restored |= Native.ShowWindowAsync(item.Handle, item.Maximized ? 3 : 4);
        }
        if (restored && session.Windows.Any(item => item.Handle == session.Foreground))
            Native.SetForegroundWindow(session.Foreground);
    }
}
