using System;
using System.Runtime.InteropServices;
using System.Threading;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace Midna;

/// <summary>
/// Follows the timeline of a media session. Windows replaces the object behind GetTimelineProperties without a lock, so a call
/// made during a change can return a freed object, which closes Midna when .NET releases it. Windows reports a change from the
/// thread that made it, which makes its callback the safe place to read. Nothing else may call GetTimelineProperties.
/// </summary>
internal sealed class MediaTimeline : IDisposable
{
    internal sealed record Reading(TimeSpan Start, TimeSpan End, TimeSpan Position, DateTimeOffset Updated);

    private readonly Session session;
    private readonly Action changed;
    private readonly Timer quiet;
    private readonly object gate = new();
    private Reading? latest;
    private volatile bool disposed;

    /// <param name="changed">Called on a background thread after each new reading.</param>
    internal MediaTimeline(Session session, Action changed)
    {
        this.session = session;
        this.changed = changed;
        // A paused player may have nothing to report. Once it has stayed quiet for a while, no change is expected under this read.
        quiet = new Timer(_ => Read(onlyFirst: true));
        session.TimelinePropertiesChanged += Report;
        quiet.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    /// <summary>What Windows last reported, or null before the first reading.</summary>
    internal Reading? Latest => Volatile.Read(ref latest);

    private void Report(Session sender, Windows.Media.Control.TimelinePropertiesChangedEventArgs args) => Read(onlyFirst: false);

    private void Read(bool onlyFirst)
    {
        lock (gate)
        {
            if (disposed || onlyFirst && latest is not null) return;
            try
            {
                if (session.GetTimelineProperties() is not { } value) return;
                Volatile.Write(ref latest, new(value.StartTime, value.EndTime, value.Position, value.LastUpdatedTime));
            }
            catch (Exception error) when (error is COMException or InvalidOperationException) { return; } // The player closed.
        }
        changed();
    }

    public void Dispose()
    {
        disposed = true;
        quiet.Dispose();
        session.TimelinePropertiesChanged -= Report;
    }
}
