using System;
using System.Linq;
using System.Threading;

namespace Midna;

/// <summary>
/// Turns Insert, Delete, Page Up and Page Down into a small display. It shows, most urgent first: the volume just after it
/// changes, the space just switched to, Rupee's errand, the focus timer, and otherwise which space is current.
/// </summary>
internal sealed class KeyboardBar : IDisposable
{
    internal const int Keys = 4;
    private const int Interval = 100, Glance = 1800, Announcement = 5000;
    private static readonly byte[] Empty = [14, 14, 18], VolumeColor = [0, 150, 255], FocusColor = [255, 90, 0], WorkingColor = [255, 170, 0],
        DoneColor = [0, 255, 40], FailedColor = [255, 0, 0], SpaceColor = [70, 25, 128], CurrentSpaceColor = [190, 90, 255];

    /// <summary>What the shell last reported. Focus is how much of the timer has passed, and is null while none is set.</summary>
    internal sealed record Status(double? Focus, ErrandStatus? Rupee);
    internal readonly record struct Reading(float? Volume, (int Current, int Count) Spaces);

    private readonly KeyboardLights lights;
    private readonly SystemVolume volume = new();
    private readonly Timer timer;
    private readonly object gate = new();
    private volatile Status status = new(null, null);
    private volatile bool paused;
    private bool disposed;

    internal KeyboardBar(KeyboardLights lights)
    {
        this.lights = lights;
        timer = new Timer(_ => Refresh(), null, 0, Interval);
    }

    internal void Update(Status value) => status = value;

    internal bool Paused
    {
        set
        {
            if (paused == value) return;
            paused = value;
            if (value) lights.ShowBar(null);
        }
    }

    /// <summary>The current space, counted from one, and how many there are.</summary>
    internal static (int Current, int Count) ReadSpaces()
    {
        var all = VirtualDesktops.All();
        return (all.ToList().IndexOf(VirtualDesktops.Current()) + 1, all.Count);
    }

    private void Refresh()
    {
        if (!Monitor.TryEnter(gate)) return;
        try
        {
            if (disposed || paused) return;
            var bar = Compose(Environment.TickCount64, status, new(volume.Read(), ReadSpaces()));
            if (!paused) lights.ShowBar(bar);
        }
        finally { Monitor.Exit(gate); }
    }

    // What was seen last, and until when a change is worth showing.
    private float? lastVolume;
    private int lastSpace;
    private Status? lastStatus;
    private long volumeUntil, spaceUntil, rupeeUntil, focusUntil;

    internal byte[][]? Compose(long now, Status status, Reading reading)
    {
        if (reading.Volume is { } level)
        {
            if (lastVolume is { } previous && Math.Abs(level - previous) > 0.001f) volumeUntil = now + Glance;
            lastVolume = level;
        }
        if (reading.Spaces.Current != lastSpace)
        {
            if (lastSpace > 0 && reading.Spaces.Current > 0) spaceUntil = now + Glance;
            lastSpace = reading.Spaces.Current;
        }
        if (lastStatus is { } before)
        {
            if (status.Rupee != before.Rupee) rupeeUntil = status.Rupee is ErrandStatus.Done or ErrandStatus.Failed ? now + Announcement : 0;
            // Reaching the end counts; opening Midna with a finished timer does not.
            if (status.Focus >= 1 && before.Focus < 1) focusUntil = now + Announcement;
            else if (status.Focus is null or < 1) focusUntil = 0;
        }
        lastStatus = status;

        if (now < volumeUntil) return Fill(lastVolume ?? 0, VolumeColor);
        if (now < spaceUntil) return Spaces(reading.Spaces);
        if (now < focusUntil) return Fill(now / 400 % 2 == 0 ? 1 : 0, FocusColor);
        if (now < rupeeUntil) return Fill(1, status.Rupee == ErrandStatus.Done ? DoneColor : FailedColor);
        if (status.Rupee == ErrandStatus.Running)
        {
            // Rupee cannot say how far it is, so a light travels up and down.
            int step = (int)(now / 200 % 6), key = step < Keys ? step : 6 - step;
            return [.. Enumerable.Range(0, Keys).Select(index => index == key ? WorkingColor : Empty)];
        }
        if (status.Focus is { } passed and < 1) return Fill(passed, FocusColor);
        return reading.Spaces.Count > 1 ? Spaces(reading.Spaces) : null;
    }

    /// <summary>A meter that rises from the bottom key. The key it has reached glows as far as it is filled.</summary>
    internal static byte[][] Fill(double fraction, byte[] color) => [.. Enumerable.Range(0, Keys).Select(index =>
    {
        double level = Math.Clamp(fraction * Keys - (Keys - 1 - index), 0, 1);
        return Enumerable.Range(0, 3).Select(channel => (byte)(Empty[channel] + (color[channel] - Empty[channel]) * level)).ToArray();
    })];

    private static byte[][] Spaces((int Current, int Count) spaces) => [.. Enumerable.Range(1, Keys).Select(space =>
        space > spaces.Count ? Empty : space == spaces.Current ? CurrentSpaceColor : SpaceColor)];

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            volume.Dispose();
        }
        timer.Dispose();
        lights.ShowBar(null);
    }
}
