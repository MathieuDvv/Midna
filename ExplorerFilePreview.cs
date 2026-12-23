using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Midna;

internal sealed class ExplorerFilePreview : IDisposable
{
    internal const uint Space = 0x20;
    private readonly Dispatcher dispatcher;
    // Built once the shell is up: its window is only needed when a file is first previewed.
    private FilePreview? created;
    private FilePreview panel => created ??= new();
    private readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly HashSet<uint> consumed = []; // Accessed only on the keyboard hook thread.
    private volatile Hold? held;
    private volatile uint binding;
    private ExplorerSelection.Selection? selection;
    private Hold? current;
    private bool reading;
    private long nextRead;
    private int index;
    private bool disposed;

    private sealed class Hold(ExplorerSelection.Context context)
    {
        internal ExplorerSelection.Context Context { get; } = context;
        internal long Started { get; } = Environment.TickCount64;
        internal volatile bool Visible;
        internal volatile bool Markdown;
        internal volatile bool Cancelled;
    }

    internal ExplorerFilePreview(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        pulse.Tick += (_, _) => Tick();
    }

    /// <summary>Builds the preview window ahead of its first use.</summary>
    internal void Prepare() { if (!disposed && binding != 0) _ = panel; }

    internal void Configure(bool enabled, uint key)
    {
        uint next = enabled ? key : 0;
        if (binding == next) return;
        binding = next;
        Cancel();
    }

    internal bool HandleKey(uint key, bool released)
    {
        if (released && consumed.Remove(key)) return true;
        if (!released && key is 0x1B or 0x0D && consumed.Contains(key)) return true;
        if (held is { } hold)
        {
            if (released && key == holdKey)
            {
                hold.Cancelled = true;
                held = null;
                dispatcher.BeginInvoke(DispatcherPriority.Input, () => Stop(hold));
                return false; // The first down went to Explorer, so its up must arrive too.
            }
            if (released || hold.Cancelled) return false;
            if (key == holdKey && hold.Visible) return true;
            if (key == holdKey) return false;
            bool sameView = ExplorerSelection.FocusedView() == hold.Context;
            if (hold.Visible && sameView && (key is 0x25 or 0x27 or 0x0D || key == 0x09 && hold.Markdown))
            {
                consumed.Add(key);
                dispatcher.BeginInvoke(DispatcherPriority.Input, () => MoveOrOpen(hold, key));
                return true;
            }
            hold.Cancelled = true;
            dispatcher.BeginInvoke(DispatcherPriority.Input, () => Stop(hold));
            if (hold.Visible && sameView && key == 0x1B)
            {
                consumed.Add(key);
                return true;
            }
            return false;
        }
        if (released || key != binding || Modified() || ExplorerSelection.FocusedView() is not { } context) return false;
        holdKey = key;
        var next = new Hold(context);
        held = next;
        dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (next.Cancelled || disposed || held != next) return;
            current = next;
            selection = null;
            index = 0;
            nextRead = 0;
            pulse.Start();
            Tick();
        });
        return false;
    }

    private uint holdKey;

    private static bool Modified() => (Native.GetAsyncKeyState(0x10) & 0x8000) != 0 ||
        (Native.GetAsyncKeyState(0x11) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x12) & 0x8000) != 0 ||
        (Native.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x5C) & 0x8000) != 0;

    private void Tick()
    {
        if (current is not { } hold) return;
        if (hold.Cancelled || ExplorerSelection.FocusedView() != hold.Context) { Stop(hold); return; }
        long now = Environment.TickCount64;
        if (!reading && now >= nextRead)
        {
            reading = true;
            _ = ReadSelection(hold);
        }
        if (!hold.Visible && selection is not null && now - hold.Started >= 250) Show(hold);
    }

    private async Task ReadSelection(Hold hold)
    {
        try
        {
            var latest = await Task.Run(() => ExplorerSelection.Read(hold.Context, () => hold.Cancelled));
            if (current != hold || hold.Cancelled) return;
            if (latest is null || selection is { } original &&
                (original.Folder != latest.Folder || !original.Files.SequenceEqual(latest.Files, StringComparer.OrdinalIgnoreCase)))
            {
                Stop(hold);
                return;
            }
            selection ??= latest;
            nextRead = Environment.TickCount64 + 115;
        }
        finally { reading = false; }
    }

    private void Show(Hold hold)
    {
        if (selection is not { } files) return;
        var path = files.Files[index];
        hold.Markdown = System.IO.Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase);
        panel.Present(path, hold.Context.Frame, index, files.Files.Length, () => MoveOrOpen(hold, 0x0D), () => Stop(hold));
        hold.Visible = panel.IsShowing;
    }

    private void MoveOrOpen(Hold hold, uint key)
    {
        if (hold.Cancelled || current != hold || !hold.Visible || selection is not { } files) return;
        if (key == 0x09) { panel.ToggleSource(); return; }
        if (key == 0x0D)
        {
            var path = files.Files[index];
            Stop(hold);
            DesktopApps.Launch(path);
            return;
        }
        int next = Math.Clamp(index + (key == 0x25 ? -1 : 1), 0, files.Files.Length - 1);
        if (next == index) return;
        index = next;
        Show(hold);
    }

    private void Stop(Hold hold)
    {
        hold.Cancelled = true;
        hold.Visible = false;
        if (current != hold) return;
        current = null;
        selection = null;
        pulse.Stop();
        created?.Dismiss();
    }

    internal void Cancel()
    {
        if (held is { } hold) Stop(hold);
        if (current is { } shown) Stop(shown);
    }

    public void Dispose()
    {
        disposed = true;
        binding = 0;
        Cancel();
        created?.Close();
    }
}
