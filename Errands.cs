using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

internal enum ErrandStatus { Queued, Running, Done, Failed, Stopped }
// Values are stored in errands.json: only append.
internal enum ErrandCadence { Once, Daily, Weekdays, Weekly, AppOpens, DriveConnects, NetworkConnects, Unlocks }

internal sealed record ErrandAttachment(string Name, string Text);
internal sealed record ErrandRun(Guid Id, string Prompt, DateTimeOffset Started, ErrandStatus Status, string Result, bool? Acknowledged = null)
{
    internal bool Pending => Status is ErrandStatus.Queued or ErrandStatus.Running;
    internal bool NeedsAcknowledgement => Acknowledged != true && Status is ErrandStatus.Done or ErrandStatus.Failed;
}
internal sealed record ErrandRoutine(Guid Id, string Prompt, ErrandCadence Cadence, TimeOnly Time, DayOfWeek Day, DateOnly LastDay,
    string Target = "")
{

    /// <summary>A short description such as "Weekdays 08:00" or "When Spotify opens".</summary>
    internal string Describe() => Cadence switch
    {
        ErrandCadence.Weekly => $"{Day} {Time:HH\\:mm}",
        ErrandCadence.AppOpens => Target.Length == 0 ? "When an app opens" : $"When {Target} opens",
        ErrandCadence.DriveConnects => Target.Length == 0 ? "When a drive connects" : $"When drive {Target} connects",
        ErrandCadence.NetworkConnects => Target.Length == 0 ? "When a network connects" : $"When {Target} connects",
        ErrandCadence.Unlocks => "When I unlock the PC",
        _ => $"{Cadence} {Time:HH\\:mm}"
    };

    internal bool Matches(ErrandCadence trigger, string subject, string? alias) => Cadence == trigger && (Target.Length == 0 ||
        subject.Contains(Target, StringComparison.CurrentCultureIgnoreCase) ||
        alias?.Contains(Target, StringComparison.CurrentCultureIgnoreCase) == true);

    internal bool IsDue(DateTime now)
    {
        if (DateOnly.FromDateTime(now) <= LastDay || TimeOnly.FromDateTime(now) < Time) return false;
        return Cadence switch
        {
            ErrandCadence.Daily => true,
            ErrandCadence.Weekdays => now.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
            ErrandCadence.Weekly => now.DayOfWeek == Day,
            _ => false
        };
    }
}

// Owned by the desktop dispatcher so all displays and Search use the same queue.
internal sealed class Errands : IDisposable
{
    internal const int PromptLimit = 2000;
    internal const int AttachmentLimit = 3500;
    private const int QueueLimit = 8;
    private const int HistoryLimit = 40;
    private readonly string archivePath;
    private readonly RupeeAgent agent;
    private readonly Queue<(Guid Id, ErrandAttachment? Attachment, ErrandContext? Context)> queue = new();
    private readonly List<ErrandRun> runs = [];
    private readonly List<ErrandRoutine> routines = [];
    private readonly Func<bool> isLocked;
    private CancellationTokenSource? work;
    private Guid? activeRun;
    private (string Prompt, ErrandAttachment? Attachment, ErrandContext? Context)? setupRetry;
    private bool disposed, stopRequested;
    private DateTime lastScheduleCheck;
    private readonly Dictionary<Guid, DateTime> lastTriggered = [];

    private sealed record Archive(List<ErrandRun> Runs, List<ErrandRoutine> Routines);

    internal Errands(string directory, Func<IReadOnlyList<DesktopWindow>> windows, Func<bool> isLocked)
    {
        this.isLocked = isLocked;
        archivePath = Path.Combine(directory, "errands.json");
        NotesFolder = Path.Combine(directory, "Errand Notes");
        agent = new(directory, NotesFolder, windows, isLocked);
        Voice = new(directory);
        try
        {
            if (File.Exists(archivePath) && JsonSerializer.Deserialize<Archive>(File.ReadAllText(archivePath)) is { } archive)
            {
                runs.AddRange((archive.Runs ?? []).Take(HistoryLimit).Select((run, index) =>
                    run.Pending ? run with { Status = ErrandStatus.Stopped, Result = "Interrupted when Midna closed.", Acknowledged = true }
                        : run with { Acknowledged = run.Acknowledged ?? (index != 0) }));
                routines.AddRange((archive.Routines ?? []).Take(24));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { Trace.WriteLine(error); }
    }

    internal event Action? Changed;
    internal event Action? Completed;
    internal IReadOnlyList<ErrandRun> Runs => runs;
    internal IEnumerable<ErrandRun> Inbox => runs.Where(run => run.Pending || run.NeedsAcknowledgement);
    internal IReadOnlyList<ErrandRoutine> Routines => routines;
    internal string NotesFolder { get; }
    internal RupeeVoice Voice { get; }
    /// <summary>Shows the composer's microphone for push-to-talk.</summary>
    internal bool VoiceEnabled { get; set; } = true;
    internal Action<int>? StartFocusTimer { set => agent.StartFocusTimer = value; }
    internal Action? ShowMidnaSettings { set => agent.ShowMidnaSettings = value; }
    internal RupeeModel Model
    {
        get => agent.Model;
        set
        {
            if (agent.Model == value) return;
            agent.Model = value;
            Setup = RupeeSetup.None;
            Changed?.Invoke();
        }
    }
    internal string Stage { get; private set; } = "";
    internal RupeeSetup Setup { get; private set; }
    internal bool Busy => work is not null;
    internal bool CanRetrySetup => !Busy && Setup != RupeeSetup.Model && setupRetry is not null;
    internal ErrandStatus? Status => Busy || queue.Count != 0 ? ErrandStatus.Running : runs.FirstOrDefault(run => run.NeedsAcknowledgement)?.Status;
    internal string? StorageError { get; private set; }

    internal bool Submit(string prompt, ErrandAttachment? attachment = null, ErrandContext? context = null)
    {
        if (disposed || isLocked() || queue.Count >= QueueLimit || !ValidPrompt(prompt)) return false;
        Enqueue(prompt.Trim(), attachment, context);
        Save();
        StartNext();
        return true;
    }

    internal void RetrySetup()
    {
        if (CanRetrySetup && setupRetry is { } retry) Submit(retry.Prompt, retry.Attachment, retry.Context);
    }

    internal void Acknowledge(Guid id)
    {
        int index = runs.FindIndex(run => run.Id == id && run.NeedsAcknowledgement);
        if (index < 0) return;
        runs[index] = runs[index] with { Acknowledged = true };
        Save();
        Changed?.Invoke();
    }

    internal bool Schedule(string prompt, ErrandCadence cadence, TimeOnly time, DayOfWeek day)
    {
        if (disposed || isLocked() || !ValidPrompt(prompt) || cadence == ErrandCadence.Once || routines.Count >= 24) return false;
        var now = DateTime.Now;
        var dayOfLastRun = DateOnly.FromDateTime(TimeOnly.FromDateTime(now) < time ? now.AddDays(-1) : now);
        routines.Insert(0, new(Guid.NewGuid(), prompt.Trim(), cadence, time, day, dayOfLastRun));
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Adds a routine that runs when something happens, such as an app opening. An empty target matches anything.</summary>
    internal bool ScheduleTrigger(string prompt, ErrandCadence trigger, string target)
    {
        if (disposed || isLocked() || !ValidPrompt(prompt) || trigger < ErrandCadence.AppOpens || routines.Count >= 24) return false;
        target = target.Trim();
        if (target.Length > 80) return false;
        routines.Insert(0, new(Guid.NewGuid(), prompt.Trim(), trigger, default, default, DateOnly.MinValue, target));
        Save();
        Changed?.Invoke();
        return true;
    }

    internal bool Watches(ErrandCadence trigger) => !disposed && routines.Any(routine => routine.Cadence == trigger);

    /// <summary>Runs the routines waiting for <paramref name="trigger"/>, at most once every two minutes each.</summary>
    internal void Notify(ErrandCadence trigger, string subject, string? alias = null)
    {
        if (disposed || isLocked()) return;
        // The subject comes from outside (an app or network name): keep it short and plain before quoting it.
        string plain = new string(subject.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or ':' or '\\').ToArray()).Trim();
        if (plain.Length > 48) plain = plain[..48];
        var now = DateTime.UtcNow;
        bool queued = false;
        foreach (var routine in routines.Where(routine => routine.Matches(trigger, subject, alias)))
        {
            if (queue.Count >= QueueLimit) break;
            if (lastTriggered.TryGetValue(routine.Id, out var last) && now - last < TimeSpan.FromMinutes(2)) continue;
            lastTriggered[routine.Id] = now;
            string reason = trigger switch
            {
                ErrandCadence.AppOpens => $"the app \"{plain}\" opened",
                ErrandCadence.DriveConnects => $"the drive \"{plain}\" connected",
                ErrandCadence.NetworkConnects => $"the PC connected to the network \"{plain}\"",
                _ => "the PC was unlocked"
            };
            Enqueue($"{routine.Prompt}\n\n(This routine started because {reason}.)", null, null);
            queued = true;
        }
        if (!queued) return;
        Save();
        StartNext();
    }

    internal void RemoveRoutine(Guid id)
    {
        if (routines.RemoveAll(routine => routine.Id == id) == 0) return;
        Save();
        Changed?.Invoke();
    }

    internal void CheckSchedule(DateTime now)
    {
        if (disposed || isLocked()) return;
        if (now >= lastScheduleCheck && now - lastScheduleCheck < TimeSpan.FromSeconds(15)) return;
        lastScheduleCheck = now;
        bool changed = false;
        for (int i = 0; i < routines.Count && queue.Count < QueueLimit; i++)
        {
            var routine = routines[i];
            if (!routine.IsDue(now)) continue;
            routines[i] = routine with { LastDay = DateOnly.FromDateTime(now) };
            Enqueue(routine.Prompt, null, null);
            changed = true;
        }
        if (changed) Save();
        if (queue.Count > 0 && (!Busy || changed)) StartNext();
    }

    internal void Stop()
    {
        stopRequested = true;
        foreach (var item in queue) Update(item.Id, ErrandStatus.Stopped, "Cancelled.");
        queue.Clear();
        work?.Cancel();
        Save();
        Changed?.Invoke();
    }

    internal async Task DownloadModel()
    {
        if (disposed || isLocked() || Busy) return;
        using var request = new CancellationTokenSource(TimeSpan.FromHours(2));
        work = request;
        stopRequested = false;
        Stage = "Downloading the local model…";
        Changed?.Invoke();
        try
        {
            await agent.DownloadModel(progress => { Stage = progress; Changed?.Invoke(); }, request.Token);
            Setup = RupeeSetup.None;
            Stage = "Model ready. Send an errand to begin.";
        }
        catch (RupeeException error) { Setup = error.Setup; Stage = error.Message; }
        catch (OperationCanceledException)
        {
            Stage = stopRequested ? "Model download stopped." : "Model download timed out. Try again.";
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            Stage = "Rupee couldn’t download the model.";
        }
        finally
        {
            work = null;
            if (!disposed)
            {
                Changed?.Invoke();
                StartNext();
            }
        }
    }

    private static bool ValidPrompt(string prompt) => !string.IsNullOrWhiteSpace(prompt) && prompt.Length <= PromptLimit;

    private void Enqueue(string prompt, ErrandAttachment? attachment, ErrandContext? context)
    {
        var id = Guid.NewGuid();
        runs.Insert(0, new(id, prompt, DateTimeOffset.Now, ErrandStatus.Queued, "", false));
        if (runs.Count > HistoryLimit)
        {
            int oldest = runs.FindLastIndex(run => run.Status is not (ErrandStatus.Running or ErrandStatus.Queued));
            if (oldest >= 0) runs.RemoveAt(oldest);
        }
        queue.Enqueue((id, attachment, context));
    }

    private void StartNext()
    {
        if (disposed || Busy || isLocked() || !queue.TryDequeue(out var item))
        {
            Changed?.Invoke();
            return;
        }
        _ = Run(item.Id, item.Attachment, item.Context);
    }

    private async Task Run(Guid id, ErrandAttachment? attachment, ErrandContext? context)
    {
        using var request = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        work = request;
        activeRun = id;
        stopRequested = false;
        setupRetry = null;
        Setup = RupeeSetup.None;
        Stage = "Starting the local model…";
        var run = runs.First(item => item.Id == id);
        Update(id, ErrandStatus.Running, "");
        Save();
        Changed?.Invoke();
        try
        {
            var result = await agent.Run(run.Prompt, attachment, context, stage => { Stage = stage; Changed?.Invoke(); }, request.Token);
            Update(id, result.HadToolError ? ErrandStatus.Failed : ErrandStatus.Done, result.Text);
        }
        catch (OperationCanceledException)
        {
            bool timedOut = request.IsCancellationRequested && !stopRequested;
            Update(id, timedOut ? ErrandStatus.Failed : ErrandStatus.Stopped,
                timedOut ? "The local model timed out." : "The errand was stopped.");
        }
        catch (RupeeException error)
        {
            Setup = error.Setup;
            if (Setup != RupeeSetup.None) setupRetry = (run.Prompt, attachment, context);
            Update(id, ErrandStatus.Failed, error.Message);
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            Update(id, ErrandStatus.Failed, "Rupee couldn’t complete the errand.");
        }
        finally
        {
            work = null;
            activeRun = null;
            Stage = "";
            bool finished = runs.Any(item => item.Id == id && item.NeedsAcknowledgement);
            if (!disposed)
            {
                Save();
                StartNext();
                if (finished) Completed?.Invoke();
            }
        }
    }

    private void Update(Guid id, ErrandStatus status, string result)
    {
        int i = runs.FindIndex(run => run.Id == id);
        if (i >= 0) runs[i] = runs[i] with { Status = status, Result = result };
    }

    private void Save()
    {
        try
        {
            var temporary = archivePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Archive(runs, routines)));
            File.Move(temporary, archivePath, overwrite: true);
            StorageError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error);
            StorageError = "Midna couldn’t save the errand history.";
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (activeRun is { } id) Update(id, ErrandStatus.Stopped, "Interrupted when Midna closed.");
        if (Busy) Stop();
    }
}
