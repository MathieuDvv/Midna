using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

internal sealed class OverlayApps(DesktopApps apps, Preferences preferences, GlazeLayout glaze) : IDisposable
{
    private readonly Dictionary<nint, uint> promoted = [];
    private readonly CancellationTokenSource lifetime = new();
    private HashSet<nint> known = [];
    private long nextGlazeCheck;
    private Task? sync;

    internal bool Excludes(string key) => key.Equals("onbun", StringComparison.OrdinalIgnoreCase) ||
        preferences.OverlayApps.Contains(key, StringComparer.OrdinalIgnoreCase);

    internal bool Tracks(nint handle) => known.Contains(handle) || promoted.ContainsKey(handle);

    internal void Refresh(IReadOnlySet<nint> chrome)
    {
        var configured = preferences.OverlayApps.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (configured.Count == 0)
        {
            foreach (var handle in promoted.Keys.ToArray()) Restore(handle);
            known.Clear();
            return;
        }
        var matches = new HashSet<nint>();
        var stack = new List<nint>();
        bool midnaAbove = false;
        Native.EnumWindows((handle, _) =>
        {
            if (chrome.Contains(handle)) { midnaAbove = true; return true; }
            if (apps.Read(handle, includeToolWindows: true) is not { } window || !configured.Contains(window.AppKey)) return true;
            if (window.AppKey == "onbun" && !window.Title.Contains("Island", StringComparison.OrdinalIgnoreCase)) return true;
            matches.Add(handle);
            if (!Native.IsIconic(handle) && (midnaAbove || (Native.WindowStyle(handle) & Native.TopmostStyle) == 0)) stack.Add(handle);
            return true;
        }, 0);
        foreach (var window in promoted.Keys.Where(handle => !matches.Contains(handle)).ToArray()) Restore(window);
        foreach (var window in stack.AsEnumerable().Reverse())
        {
            if ((Native.WindowStyle(window) & Native.TopmostStyle) == 0)
            {
                Native.GetWindowThreadProcessId(window, out uint owner);
                if (owner != 0) promoted.TryAdd(window, owner);
            }
            Native.Restack(window, Native.Topmost);
        }

        var now = Environment.TickCount64;
        if (sync is { IsCompleted: false } || (now < nextGlazeCheck && known.SetEquals(matches))) return;
        known = matches;
        nextGlazeCheck = now + 3200;
        sync = glaze.IgnoreOverlays(matches, lifetime.Token);
    }

    private void Restore(nint window)
    {
        if (!promoted.Remove(window, out uint previous) || !Native.IsWindow(window)) return;
        Native.GetWindowThreadProcessId(window, out uint owner);
        if (owner == previous) Native.Restack(window, Native.NotTopmost);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        foreach (var window in promoted.Keys.ToArray()) Restore(window);
        lifetime.Dispose();
    }
}
