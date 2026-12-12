using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

/// <summary>
/// Reversible system changes while a game runs: a faster power plan or power mode, a higher priority for the game,
/// and a lower priority for background apps the user listed. Each change is written to a journal next to settings.json
/// before it is made, so Midna, its taskbar guard, or the next start can undo it after a crash.
/// Nothing here needs administrator rights; a change Windows refuses is skipped.
/// </summary>
internal sealed class GamingBoost : IDisposable
{
    internal const string JournalName = "gaming-restore.json";
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid BestPerformanceOverlay = new("ded574b5-45a0-4f42-8737-46345c09c238");
    private const uint NormalPriority = 0x20, BelowNormalPriority = 0x4000, AboveNormalPriority = 0x8000;
    private static readonly int CurrentSession = Process.GetCurrentProcess().SessionId;

    private readonly string journalPath;
    private readonly object gate = new(), chain = new();
    private Journal? journal;
    private Task work = Task.CompletedTask;
    private long nextBackgroundScan;

    internal GamingBoost(string directory) => journalPath = Path.Combine(directory, JournalName);

    /// <summary>Applies or releases the boost for the given game processes. Runs off the UI thread, in order.</summary>
    internal void Update(IReadOnlyCollection<uint> games, string lowerApps)
    {
        var ids = games.ToArray();
        var names = ParseNames(lowerApps);
        long now = Environment.TickCount64;
        bool rescan = now >= nextBackgroundScan;
        if (rescan) nextBackgroundScan = now + 10_000;
        lock (chain) work = work.ContinueWith(_ => Apply(ids, names, rescan), TaskScheduler.Default);
    }

    internal void Release()
    {
        lock (chain) work = work.ContinueWith(_ => Restore(), TaskScheduler.Default);
    }

    private void Apply(uint[] games, HashSet<string> lowerApps, bool rescan)
    {
        lock (gate)
        {
            try
            {
                if (games.Length == 0) { Restore(); return; }
                journal ??= new Journal { Owner = Environment.ProcessId, OwnerStart = StartTime((uint)Environment.ProcessId) ?? 0 };
                if (!journal.PowerApplied)
                {
                    journal.PowerApplied = true;
                    BoostPower(journal);
                }
                foreach (uint game in games)
                    if (journal.Processes.All(item => item.Id != game)) Reprioritize(game, AboveNormalPriority, journal);
                if (rescan && lowerApps.Count != 0)
                {
                    foreach (var name in lowerApps)
                    {
                        Process[] processes;
                        try { processes = Process.GetProcessesByName(name); }
                        catch (InvalidOperationException) { continue; }
                        foreach (var process in processes)
                        {
                            using (process)
                            {
                                uint id = (uint)process.Id;
                                if (games.Contains(id) || journal.Processes.Any(item => item.Id == id)) continue;
                                try { if (process.SessionId != CurrentSession) continue; }
                                catch (InvalidOperationException) { continue; }
                                Reprioritize(id, BelowNormalPriority, journal);
                            }
                        }
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        }
    }

    private void Reprioritize(uint id, uint priority, Journal state)
    {
        using var process = OpenProcess(0x1000 | 0x0200, false, id);
        if (process.IsInvalid) return;
        uint current = GetPriorityClass(process);
        // Leave a priority the user or the app chose alone.
        if (current != NormalPriority || StartTime(process) is not { } start) return;
        state.Processes.Add(new ProcessChange { Id = id, Start = start, Priority = current });
        Save(state);
        if (!SetPriorityClass(process, priority))
        {
            state.Processes.RemoveAt(state.Processes.Count - 1);
            Save(state);
        }
    }

    private void BoostPower(Journal state)
    {
        if (PowerGetActiveScheme(0, out nint pointer) != 0 || pointer == 0) return;
        Guid active = Marshal.PtrToStructure<Guid>(pointer);
        LocalFree(pointer);
        if (active == HighPerformance || active == UltimatePerformance) return;
        if (active == Balanced)
        {
            // Windows 11's power mode (an overlay on the balanced plan): Best performance until the game closes.
            if (PowerGetActualOverlayScheme(out Guid overlay) != 0 || overlay == BestPerformanceOverlay) return;
            state.Overlay = overlay;
            Save(state);
            if (PowerSetActiveOverlayScheme(BestPerformanceOverlay) != 0) { state.Overlay = null; Save(state); }
            return;
        }
        state.Scheme = active;
        Save(state);
        var high = HighPerformance;
        if (PowerSetActiveScheme(0, ref high) != 0) { state.Scheme = null; Save(state); }
    }

    private void Restore()
    {
        lock (gate)
        {
            if (journal is not { } state) return;
            journal = null;
            Undo(state);
            try { File.Delete(journalPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Undo(Journal state)
    {
        if (state.Scheme is { } scheme) PowerSetActiveScheme(0, ref scheme);
        if (state.Overlay is { } overlay && PowerGetActualOverlayScheme(out Guid mode) == 0 && mode == BestPerformanceOverlay)
            PowerSetActiveOverlayScheme(overlay);
        foreach (var change in state.Processes)
        {
            using var process = OpenProcess(0x1000 | 0x0200, false, change.Id);
            // A process id can be reused: only touch the process that was changed.
            if (process.IsInvalid || StartTime(process) != change.Start) continue;
            uint current = GetPriorityClass(process);
            if (current is AboveNormalPriority or BelowNormalPriority) SetPriorityClass(process, change.Priority);
        }
    }

    private void Save(Journal state)
    {
        try
        {
            string temporary = journalPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, journalPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Undoes a journal left behind by a Midna that stopped without restoring it.
    /// With <paramref name="deadOwner"/>, only that process's journal is undone; otherwise any journal whose owner is gone.
    /// </summary>
    internal static void Recover(string directory, int? deadOwner = null)
    {
        string path = Path.Combine(directory, JournalName);
        try
        {
            if (!File.Exists(path)) return;
            var state = JsonSerializer.Deserialize<Journal>(File.ReadAllText(path));
            if (state is null) { File.Delete(path); return; }
            if (deadOwner is { } owner ? state.Owner != owner : state.Owner != Environment.ProcessId && IsRunning(state.Owner, state.OwnerStart)) return;
            Undo(state);
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    /// <summary>Whether the journal's owner still runs; an exited process can linger while another process holds its handle.</summary>
    private static bool IsRunning(int id, long start)
    {
        using var process = OpenProcess(0x1000 | 0x00100000, false, (uint)id);
        return !process.IsInvalid && StartTime(process) == start && WaitForSingleObject(process, 0) == 0x102;
    }

    private static HashSet<string> ParseNames(string value) => value
        .Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name)
        .Where(name => name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            !name.Equals("Midna", StringComparison.OrdinalIgnoreCase) && !name.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static long? StartTime(uint id)
    {
        using var process = OpenProcess(0x1000, false, id);
        return process.IsInvalid ? null : StartTime(process);
    }

    private static long? StartTime(Microsoft.Win32.SafeHandles.SafeProcessHandle process) =>
        GetProcessTimes(process, out long created, out _, out _, out _) ? created : null;

    public void Dispose()
    {
        Task pending;
        lock (chain) pending = work;
        pending.Wait(TimeSpan.FromSeconds(3));
        Restore();
    }

    private sealed class Journal
    {
        public int Owner { get; set; }
        public long OwnerStart { get; set; }
        public bool PowerApplied { get; set; }
        public Guid? Scheme { get; set; }
        public Guid? Overlay { get; set; }
        public List<ProcessChange> Processes { get; set; } = [];
    }

    private sealed class ProcessChange
    {
        public uint Id { get; set; }
        public long Start { get; set; }
        public uint Priority { get; set; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern uint GetPriorityClass(Microsoft.Win32.SafeHandles.SafeProcessHandle process);
    [DllImport("kernel32.dll")] private static extern bool SetPriorityClass(Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint priority);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(nint root, ref Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActualOverlayScheme(out Guid overlay);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid overlay);
}
