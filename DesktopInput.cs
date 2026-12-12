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

    internal bool Update(uint key, bool released, bool anotherKeyHeld = false)
    {
        int bit = key == 0x5B ? 1 : key == 0x5C ? 2 : 0;
        if (bit == 0)
        {
            if (down != 0) chord = true;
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
    private readonly Action<ShellPanel>? shortcut;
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
    private volatile Action<bool>? switchSpace;
    private uint spaceArrow;
    internal bool Installed => hook != 0;

    internal WindowsKeyHook(Dispatcher owner, Action? tapped, Action<ShellPanel>? shortcut = null,
        Func<uint, bool, bool>? fileGesture = null, Action<bool>? search = null, Func<uint, uint, bool, bool>? expandSnippet = null)
    {
        this.owner = owner;
        this.tapped = tapped;
        this.shortcut = shortcut;
        this.fileGesture = fileGesture;
        this.search = search;
        this.expandSnippet = expandSnippet;
        callback = Handle;
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            inputDispatcher = Dispatcher.CurrentDispatcher;
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            ready.Set();
            if (hook == 0) return;
            try { Dispatcher.Run(); }
            finally { UnhookWindowsHookEx(hook); hook = 0; }
        }) { IsBackground = true, Name = "Midna keyboard gestures" };
        thread.Start();
        ready.Wait();
    }

    internal void SetWindowsTap(Action? handler) => tapped = handler;
    internal void EnableSearchChord(bool enabled) => searchChordEnabled = enabled;
    // Ctrl+Win+Left/Right switch the tiling WM's workspaces instead of Windows virtual desktops, which it can't track.
    internal void SetSpaceSwitch(Action<bool>? handler) => switchSpace = handler;

    private nint Handle(int code, nint message, nint data)
    {
        if (code >= 0 && !disposed)
        {
            var key = Marshal.PtrToStructure<KeyboardEvent>(data);
            if ((key.Flags & 0x10) == 0) // Injected events must pass through, including Midna's own shortcuts.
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
                if (key.Key is 0x25 or 0x27 && (spaceArrow == key.Key || !released && switchSpace is not null &&
                    gesture.WindowsHeld && Held(0x11) && !Held(0x10) && !Held(0x12)))
                {
                    if (released) spaceArrow = 0;
                    else if (spaceArrow != key.Key && switchSpace is { } handler)
                    {
                        spaceArrow = key.Key;
                        bool next = key.Key == 0x27;
                        owner.BeginInvoke(DispatcherPriority.Input, new Action(() => handler(next)));
                    }
                    gesture.Update(key.Key, released); // The arrow makes this a chord, not a Windows key tap.
                    return 1;
                }
                if (fileGesture?.Invoke(key.Key, released) == true) return 1;
                if (expandSnippet?.Invoke(key.Key, key.Scan, released) == true) return 1;
                if (!windows)
                {
                    if (released) held.Remove(key.Key);
                    else if (held.Add(key.Key) && handleTap is not null && gesture.WindowsHeld && !modified)
                    {
                        if (key.Key is 0x41 or 0x4E && shortcut is not null)
                        {
                            var panel = key.Key == 0x41 ? ShellPanel.QuickSettings : ShellPanel.Notifications;
                            owner.BeginInvoke(DispatcherPriority.Normal, new Action(() => shortcut(panel)));
                        }
                        else if (key.Key is 0x42 or 0x54)
                            owner.BeginInvoke(DispatcherPriority.Normal, new Action(ShellFlyouts.AllowNativeTaskbar));
                    }
                }
                bool another = windows && (modified || Held(1) || Held(2) ||
                    Held((int)ExplorerFilePreview.Space) || held.Any(code => Held((int)code)));
                bool tappedWindows = gesture.Update(key.Key, released, another);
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
    private GlazeLayout? layout;
    private Func<string, bool>? isExcluded;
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

    private readonly record struct MinimizedWindow(nint Handle, uint Process, uint Thread, bool Maximized, Guid? Managed);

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

    internal void UseLayout(GlazeLayout manager, Func<string, bool> excluded)
    {
        layout = manager;
        isExcluded = excluded;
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
        var managed = layout is null ? null : await layout.ReadDesktopWindows();
        if (session.Leaving) return;
        var handles = windows().Select(window => window.Handle);
        if (managed is not null)
            handles = handles.Concat(managed.Where(pair => pair.Value.Displayed && !pair.Value.Minimized &&
                (pair.Value.ProcessName is not { } name || isExcluded?.Invoke(name) != true)).Select(pair => pair.Key));
        var candidates = new List<MinimizedWindow>();
        foreach (var handle in handles.Distinct())
        {
            if (!Visible(handle)) continue;
            uint thread = Native.GetWindowThreadProcessId(handle, out uint process);
            if (thread == 0 || layout is not null && process == Environment.ProcessId) continue;
            Guid? id = null;
            if (managed?.TryGetValue(handle, out var window) == true)
            {
                if (!window.Displayed || window.Minimized) continue;
                id = window.Id;
            }
            candidates.Add(new MinimizedWindow(handle, process, thread, Native.IsZoomed(handle), id));
        }
        session.Started = Environment.TickCount64;
        // Keep focus on the current app until the other windows have moved out of view.
        foreach (var item in candidates.OrderBy(item => item.Handle == session.Foreground))
        {
            if (session.Leaving) break;
            if (item.Managed is { } id && layout is { } manager && await manager.SetDesktopMinimized(id, true))
                session.Windows.Add(item);
            else if (Native.ShowWindowAsync(item.Handle, 7)) // SW_SHOWMINNOACTIVE
                session.Windows.Add(item with { Managed = null });
        }
    }

    private async Task Restore(Task previous, Session session)
    {
        await previous;
        var managed = layout is not null && session.Windows.Any(item => item.Managed.HasValue) ?
            await layout.ReadDesktopWindows() : null;
        bool recent = Environment.TickCount64 - session.Started < 500;
        bool restored = false;
        foreach (var item in session.Windows.AsEnumerable().Reverse().OrderBy(item => item.Handle == session.Foreground))
        {
            if (!SameWindow(item)) continue;
            if (item.Managed is { } id && managed?.TryGetValue(item.Handle, out var window) == true && window.Id == id)
            {
                if (!window.Minimized) continue;
                if (layout is { } manager && await manager.SetDesktopMinimized(id, false)) { restored = true; continue; }
            }
            if (!Native.IsWindowVisible(item.Handle) || Native.IsCloaked(item.Handle) || !recent && !Native.IsIconic(item.Handle)) continue;
            restored |= Native.ShowWindowAsync(item.Handle, item.Maximized ? 3 : 4);
        }
        if (restored && session.Windows.Any(item => item.Handle == session.Foreground))
            Native.SetForegroundWindow(session.Foreground);
    }
}
