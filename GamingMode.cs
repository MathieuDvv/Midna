using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Midna;

internal sealed class GamingMode : IDisposable
{
    private static readonly HashSet<string> ProtectedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Midna", "Midna.Settings", "WinOS", "glazewm", "explorer", "steam", "steamwebhelper", "SteamService",
        "EpicGamesLauncher", "EpicWebHelper", "EADesktop", "EALauncher", "EABackgroundService", "UbisoftConnect",
        "upc", "GalaxyClient", "GalaxyClientService", "Battle.net", "Agent", "XboxPcApp",
        "GamingServices", "GamingServicesNet", "RiotClientServices", "RiotClientUx", "vgc", "vgtray"
    };
    private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private const string FortniteExecutable = "FortniteClient-Win64-Shipping";
    private static readonly int CurrentSession = ReadSession();

    private (string Games, string CloseApps, bool WindowEvents)? options;
    private CancellationTokenSource? cancellation;
    private Task worker = Task.CompletedTask;
    private GameScan? scan;

    internal IReadOnlyList<(nint Handle, uint Process)> GameWindows =>
        scan is { } current ? Volatile.Read(ref current.Windows) : [];

    /// <summary>True once the first scan after enabling finished, so callers can tell "no game" from "not looked yet".</summary>
    internal bool Scanned => scan is { } current && Volatile.Read(ref current.Scanned);

    internal void WindowChanged()
    {
        if (scan is { Changed.CurrentCount: 0 } current) current.Changed.Release();
    }

    internal void Configure(bool enabled, string? games, string? closeApps, bool windowEvents)
    {
        var next = enabled ? (games ?? "", GamingModeOptions.WithoutDiscord(closeApps ?? GamingModeOptions.DefaultCloseApps), windowEvents)
            : ((string, string, bool)?)null;
        if (next == options) return;
        options = next;
        Dispose();
        if (next is not { } settings) return;

        var previous = worker;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        scan = new GameScan();
        var current = scan;
        worker = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            try { await Watch(ParseNames(settings.Item1), ParseNames(settings.Item2), current, settings.Item3, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        });
    }

    private static HashSet<string> ParseNames(string value) => value
        .Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name)
        .Where(name => name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static async Task Watch(HashSet<string> customGames, HashSet<string> closeApps, GameScan scan, bool windowEvents, CancellationToken token)
    {
        var games = new Dictionary<uint, string>();
        string[] epicFolders = [];
        long refreshFoldersAt = 0;
        while (!token.IsCancellationRequested)
        {
            long now = Environment.TickCount64;
            if (now >= refreshFoldersAt)
            {
                epicFolders = EpicFolders();
                refreshFoldersAt = now + 60_000;
            }

            var processes = Snapshot();
            if (processes.Count != 0)
            {
                foreach (uint id in games.Keys.ToArray())
                    if (!processes.TryGetValue(id, out var item) || item.Name != games[id]) games.Remove(id);

                bool newGame = false;
                var windows = new List<(nint, uint)>();
                var inspected = new HashSet<uint>();
                Native.EnumWindows((window, _) =>
                {
                    if (token.IsCancellationRequested) return false;
                    if (!Native.IsWindowVisible(window) || Native.GetWindow(window, 4) != 0) return true;
                    Native.GetWindowThreadProcessId(window, out uint id);
                    if (Native.Title(window).Length == 0) return true;
                    if (games.ContainsKey(id)) windows.Add((window, id));
                    else if (inspected.Add(id) && processes.TryGetValue(id, out var item) && !ProtectedApps.Contains(item.Name) &&
                        IsInSession(id) && (IsNamedGame(item.Name, customGames) || IsGame(item.Name, ImagePath(id), customGames, epicFolders)))
                    {
                        games.Add(id, item.Name);
                        windows.Add((window, id));
                        newGame = true;
                    }
                    return true;
                }, 0);
                Volatile.Write(ref scan.Windows, windows.ToArray());
                Volatile.Write(ref scan.Scanned, true);

                if (newGame && closeApps.Count != 0 && !token.IsCancellationRequested)
                    await CloseBackgroundApps(processes, games, customGames, closeApps, epicFolders, token).ConfigureAwait(false);
            }

            if (windowEvents)
            {
                await Task.Delay(750, token).ConfigureAwait(false);
                await scan.Changed.WaitAsync(4250, token).ConfigureAwait(false);
            }
            else await Task.Delay(1500, token).ConfigureAwait(false);
        }
    }

    private static async Task CloseBackgroundApps(Dictionary<uint, ProcessEntry> processes, Dictionary<uint, string> games,
        HashSet<string> customGames, HashSet<string> closeApps, string[] epicFolders, CancellationToken token)
    {
        var candidates = new List<Process>();
        try
        {
            var protectedGames = GameRoots(processes, games, customGames);
            foreach (var (id, item) in processes)
            {
                token.ThrowIfCancellationRequested();
                if (!closeApps.Contains(item.Name) || ProtectedApps.Contains(item.Name) || !IsInSession(id) ||
                    RelatedToGame(id, processes, protectedGames)) continue;
                var process = OpenApp(id, item.Name, customGames, epicFolders);
                if (process is null) continue;
                candidates.Add(process);
                try { process.CloseMainWindow(); }
                catch (Exception error) when (ProcessUnavailable(error)) { }
            }

            if (candidates.Count == 0) return;
            await Task.Delay(1800, token).ConfigureAwait(false);
            var current = Snapshot();
            if (!games.Any(game => current.TryGetValue(game.Key, out var item) && item.Name == game.Value)) return;
            protectedGames = GameRoots(current, games, customGames);
            foreach (var process in candidates)
            {
                token.ThrowIfCancellationRequested();
                uint id = (uint)process.Id;
                if (!current.ContainsKey(id) || RelatedToGame(id, current, protectedGames)) continue;
                try
                {
                    if (!process.HasExited) process.Kill();
                }
                catch (Exception error) when (ProcessUnavailable(error)) { }
            }
        }
        finally
        {
            foreach (var process in candidates) process.Dispose();
        }
    }

    private static Process? OpenApp(uint id, string name, HashSet<string> customGames, string[] epicFolders)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById((int)id);
            // Hold the original process handle across the graceful-close timeout.
            _ = process.SafeHandle;
            if (string.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase) &&
                process.MainModule?.FileName is { } path && !path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase) &&
                !IsGame(name, path, customGames, epicFolders)) return process;
        }
        catch (Exception error) when (ProcessUnavailable(error)) { }
        process?.Dispose();
        return null;
    }

    private static HashSet<uint> GameRoots(Dictionary<uint, ProcessEntry> processes, Dictionary<uint, string> games, HashSet<string> customGames) =>
        processes.Where(pair => (games.TryGetValue(pair.Key, out string? name) && name == pair.Value.Name ||
            IsNamedGame(pair.Value.Name, customGames)) && IsInSession(pair.Key)).Select(pair => pair.Key).ToHashSet();

    private static bool RelatedToGame(uint id, Dictionary<uint, ProcessEntry> processes, HashSet<uint> games) =>
        games.Any(game => IsAncestor(id, game, processes) || IsAncestor(game, id, processes));

    private static bool IsAncestor(uint ancestor, uint id, Dictionary<uint, ProcessEntry> processes)
    {
        // A parent PID can be reused. Bound the walk even if the snapshot contains such a cycle.
        for (int steps = 0; id != 0 && steps < processes.Count; steps++)
        {
            if (id == ancestor) return true;
            if (!processes.TryGetValue(id, out var item) || item.Parent == id) break;
            id = item.Parent;
        }
        return false;
    }

    private static bool IsGame(string name, string? path, HashSet<string> customGames, string[] epicFolders)
    {
        // Fortnite's protected game process can deny access to its executable path.
        if (IsNamedGame(name, customGames)) return true;
        if (path is null) return false;
        const string steamLibrary = "\\steamapps\\common\\";
        int steam = path.IndexOf(steamLibrary, StringComparison.OrdinalIgnoreCase);
        if (steam >= 0 && !path[(steam + steamLibrary.Length)..].StartsWith("Steamworks Shared\\", StringComparison.OrdinalIgnoreCase))
            return true;
        return epicFolders.Any(folder => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsNamedGame(string name, HashSet<string> customGames) =>
        customGames.Contains(name) || name.Equals(FortniteExecutable, StringComparison.OrdinalIgnoreCase);

    private static string[] EpicFolders()
    {
        var folders = new List<string> { Path.Combine(ProgramFiles, "Epic Games", "Fortnite") + Path.DirectorySeparatorChar };
        string manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        try
        {
            foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
            {
                try
                {
                    using var manifest = JsonDocument.Parse(File.ReadAllText(file));
                    var root = manifest.RootElement;
                    if (root.ValueKind == JsonValueKind.Object &&
                        root.TryGetProperty("InstallLocation", out var location) && location.ValueKind == JsonValueKind.String &&
                        root.TryGetProperty("LaunchExecutable", out var launch) && launch.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(launch.GetString()) && location.GetString() is { } folder && Path.IsPathFullyQualified(folder))
                        folders.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar);
                }
                catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return folders.ToArray();
    }

    private static string? ImagePath(uint id)
    {
        try
        {
            using var process = Process.GetProcessById((int)id);
            return process.MainModule?.FileName;
        }
        catch (Exception error) when (ProcessUnavailable(error)) { return null; }
    }

    private static bool ProcessUnavailable(Exception error) =>
        error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException;

    private static int ReadSession()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    private static bool IsInSession(uint id) => ProcessIdToSessionId(id, out uint session) && session == CurrentSession;

    private static Dictionary<uint, ProcessEntry> Snapshot()
    {
        using var handle = CreateToolhelp32Snapshot(2, 0);
        var processes = new Dictionary<uint, ProcessEntry>();
        if (handle.IsInvalid) return processes;
        var entry = new NativeProcessEntry { Size = (uint)Marshal.SizeOf<NativeProcessEntry>() };
        if (!Process32First(handle, ref entry)) return processes;
        do { processes[entry.Id] = new(entry.Parent, Path.GetFileNameWithoutExtension(entry.Image)); }
        while (Process32Next(handle, ref entry));
        return processes;
    }

    public void Dispose()
    {
        var current = scan;
        scan = null;
        if (cancellation is not { } stop) return;
        cancellation = null;
        stop.Cancel();
        _ = worker.ContinueWith(_ =>
        {
            current?.Changed.Dispose();
            stop.Dispose();
        }, TaskScheduler.Default);
    }

    private sealed record ProcessEntry(uint Parent, string Name);

    private sealed class GameScan
    {
        internal (nint Handle, uint Process)[] Windows = [];
        internal bool Scanned;
        internal readonly SemaphoreSlim Changed = new(0, 1);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeProcessEntry
    {
        internal uint Size, Usage, Id;
        internal nuint DefaultHeap;
        internal uint Module, Threads, Parent;
        internal int BasePriority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Image;
    }

    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW")] private static extern bool Process32First(SafeFileHandle snapshot, ref NativeProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW")] private static extern bool Process32Next(SafeFileHandle snapshot, ref NativeProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint id, out uint session);
}
