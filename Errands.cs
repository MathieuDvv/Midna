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
internal enum ErrandCadence { Once, Daily, Weekdays, Weekly }

internal sealed record ErrandAttachment(string Name, string Text);
internal sealed record ErrandRun(Guid Id, string Prompt, DateTimeOffset Started, ErrandStatus Status, string Result, bool? Acknowledged = null)
{
    internal bool Pending => Status is ErrandStatus.Queued or ErrandStatus.Running;
    internal bool NeedsAcknowledgement => Acknowledged != true && Status is ErrandStatus.Done or ErrandStatus.Failed;
}
internal sealed record ErrandRoutine(Guid Id, string Prompt, ErrandCadence Cadence, TimeOnly Time, DayOfWeek Day, DateOnly LastDay)
{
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
    private readonly Queue<(Guid Id, ErrandAttachment? Attachment)> queue = new();
    private readonly List<ErrandRun> runs = [];
    private readonly List<ErrandRoutine> routines = [];
    private readonly Func<bool> isLocked;
    private CancellationTokenSource? work;
    private Guid? activeRun;
    private (string Prompt, ErrandAttachment? Attachment)? setupRetry;
    private bool disposed, stopRequested;
    private DateTime lastScheduleCheck;

    private sealed record Archive(List<ErrandRun> Runs, List<ErrandRoutine> Routines);

    internal Errands(string directory, Func<IReadOnlyList<DesktopWindow>> windows, Func<bool> isLocked)
    {
        this.isLocked = isLocked;
        archivePath = Path.Combine(directory, "errands.json");
        NotesFolder = Path.Combine(directory, "Errand Notes");
        agent = new(directory, NotesFolder, windows, isLocked);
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

    internal bool Submit(string prompt, ErrandAttachment? attachment = null)
    {
        if (disposed || isLocked() || queue.Count >= QueueLimit || !ValidPrompt(prompt)) return false;
        Enqueue(prompt.Trim(), attachment);
        Save();
        StartNext();
        return true;
    }

    internal void RetrySetup()
    {
        if (CanRetrySetup && setupRetry is { } retry) Submit(retry.Prompt, retry.Attachment);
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
            Enqueue(routine.Prompt, null);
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

    private void Enqueue(string prompt, ErrandAttachment? attachment)
    {
        var id = Guid.NewGuid();
        runs.Insert(0, new(id, prompt, DateTimeOffset.Now, ErrandStatus.Queued, "", false));
        if (runs.Count > HistoryLimit)
        {
            int oldest = runs.FindLastIndex(run => run.Status is not (ErrandStatus.Running or ErrandStatus.Queued));
            if (oldest >= 0) runs.RemoveAt(oldest);
        }
        queue.Enqueue((id, attachment));
    }

    private void StartNext()
    {
        if (disposed || Busy || isLocked() || !queue.TryDequeue(out var item))
        {
            Changed?.Invoke();
            return;
        }
        _ = Run(item.Id, item.Attachment);
    }

    private async Task Run(Guid id, ErrandAttachment? attachment)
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
            var result = await agent.Run(run.Prompt, attachment, stage => { Stage = stage; Changed?.Invoke(); }, request.Token);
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
            if (Setup != RupeeSetup.None) setupRetry = (run.Prompt, attachment);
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
