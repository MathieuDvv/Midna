using System;
using System.Linq;
using System.Threading;

namespace Midna;

/// <summary>Something that just changed, for the menu bar clock to show for a moment.</summary>
/// <param name="Level">Draws a meter filled this far, from 0 to 1.</param>
/// <param name="Space">Draws a dot for each space, with the current one, counted from one, stretched.</param>
internal sealed record FeedbackNote(string Glyph, string Text, double? Level = null, (int Current, int Count)? Space = null,
    ErrandStatus? Rupee = null, int Milliseconds = FeedbackNote.Glance)
{
    internal const int Glance = 1800, Announcement = 5000;
}

/// <summary>
/// Notices changes worth a glance: the volume, the audio output, the microphone, the space, the focus timer and Rupee's errands.
/// It also handles the volume keys, so that Windows does not show its own volume popup at the bottom of the screen as well.
/// </summary>
internal sealed class DesktopFeedback : IDisposable
{
    private const int Interval = 120, Resting = 1500;
    internal readonly record struct Reading(SystemVolume.State? Output, SystemVolume.State? Microphone, (int Current, int Count) Spaces);

    private readonly Action<FeedbackNote> show;
    private readonly SystemVolume output = new(), microphone = new(microphone: true);
    private readonly object gate = new();
    private readonly Timer timer;
    private Reading? last;
    private (double? Focus, ErrandStatus? Rupee)? lastStatus;
    private volatile bool paused = true, hasOutput;
    private bool disposed;

    /// <param name="show">Called on a background thread.</param>
    internal DesktopFeedback(Action<FeedbackNote> show)
    {
        this.show = show;
        timer = new Timer(_ => Refresh(), null, 0, Interval);
    }

    /// <summary>Set while no menu bar can show anything. Windows gets the volume keys back.</summary>
    internal bool Paused
    {
        set
        {
            if (paused == value) return;
            paused = value;
            try { timer.Change(0, value ? Resting : Interval); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>What the shell knows. Focus is how much of the timer has passed, and is null while none is set.</summary>
    internal void Update(double? focus, ErrandStatus? rupee)
    {
        var before = lastStatus;
        lastStatus = (focus, rupee);
        if (before is not { } previous || paused) return;
        if (StatusNote(previous, (focus, rupee)) is { } note) show(note);
    }

    internal static FeedbackNote? StatusNote((double? Focus, ErrandStatus? Rupee) before, (double? Focus, ErrandStatus? Rupee) now)
    {
        if (now.Focus >= 1 && before.Focus < 1) return new("\uE916", "Focus done", Milliseconds: FeedbackNote.Announcement);
        if (now.Rupee == before.Rupee) return null;
        return now.Rupee switch
        {
            ErrandStatus.Done => new("", "Rupee done", Rupee: now.Rupee, Milliseconds: FeedbackNote.Announcement),
            ErrandStatus.Failed => new("", "Rupee failed", Rupee: now.Rupee, Milliseconds: FeedbackNote.Announcement),
            _ => null
        };
    }

    /// <summary>The most telling difference between two readings, if any.</summary>
    internal static FeedbackNote? ChangeNote(Reading before, Reading now, Func<string, string?> deviceName)
    {
        if (now.Output is { } output && before.Output is { } earlier)
        {
            // Another output has its own volume, so its name says more than the level.
            if (output.Device != earlier.Device) return new("\uE7F5", deviceName(output.Device) ?? "Audio output");
            if (Math.Abs(output.Level - earlier.Level) > .001f || output.Muted != earlier.Muted) return VolumeNote(output);
        }
        if (now.Microphone is { } mic && before.Microphone is { } earlierMic && mic.Device == earlierMic.Device && mic.Muted != earlierMic.Muted)
            return mic.Muted ? new("\uF781", "Mic muted") : new("\uE720", "Mic on");
        if (now.Spaces.Current != before.Spaces.Current && now.Spaces.Current > 0 && before.Spaces.Current > 0)
            return new("", "Space " + now.Spaces.Current, Space: now.Spaces);
        return null;
    }

    internal static FeedbackNote VolumeNote(SystemVolume.State state) => state.Muted
        ? new("\uE74F", "Muted")
        : new(VolumeGlyph(state.Level), Math.Round(state.Level * 100).ToString(System.Globalization.CultureInfo.CurrentCulture), Level: state.Level);

    internal static string VolumeGlyph(double level) => level <= 0 ? "\uE992" : level < .34 ? "\uE993" : level < .67 ? "\uE994" : "\uE995";

    private void Refresh()
    {
        // Volume keys and the timer meet here. Whoever comes second has nothing new to read.
        if (!Monitor.TryEnter(gate)) return;
        try { if (!disposed) Compare(); }
        finally { Monitor.Exit(gate); }
    }

    private void Compare()
    {
        var now = new Reading(output.ReadState(), microphone.ReadState(), KeyboardBar.ReadSpaces());
        hasOutput = now.Output is not null;
        var before = last;
        last = now;
        if (before is not { } earlier || paused) return;
        if (ChangeNote(earlier, now, id => MicrophoneActivity.PlaybackDevices().FirstOrDefault(device => device.Target == id)?.Name) is { } note) show(note);
    }

    /// <summary>Called by the keyboard hook for every key. Takes the volume keys while the clock can show the volume.</summary>
    internal bool HandleKey(uint key, bool released)
    {
        const uint mute = 0xAD, down = 0xAE, up = 0xAF;
        if (key is not (mute or down or up) || paused || !hasOutput) return false;
        if (released) return true;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            lock (gate)
            {
                if (disposed) return;
                if (key != mute) output.Step(up: key == up);
                else if (output.ReadState() is { } state) output.SetMuted(!state.Muted);
                if (output.ReadState() is not { } result) return;
                // At either end nothing changes, but the key still deserves an answer.
                if (last is { } reading) last = reading with { Output = result };
                if (!paused) show(VolumeNote(result));
            }
        });
        return true;
    }

    public void Dispose()
    {
        timer.Dispose();
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            output.Dispose();
            microphone.Dispose();
        }
    }
}
