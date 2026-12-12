using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Midna.Settings;

internal static class LauncherProviders
{
    private static readonly Regex ScriptHeader = new(@"^\s*#\s*(title|icon|arguments)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
    private static readonly Regex PackageId = new(@"^[A-Za-z0-9][A-Za-z0-9._+-]{1,127}$");
    private static readonly Regex PowerId = new(@"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}", RegexOptions.IgnoreCase);
    private static readonly Regex PackageColumns = new(@"\s{2,}");
    private static readonly ConcurrentDictionary<string, (long ExpiresAt, PackageMatch[] Results)> PackageCache =
        new(StringComparer.OrdinalIgnoreCase);
    private sealed record PackageMatch(string Name, string Id, string Version)
    {
        internal LauncherResult Result() => new(Name, Id + "  ·  " + Version, Id, LauncherKind.Package);
    }

    internal static LauncherResult[] Scripts()
    {
        var results = new List<LauncherResult>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(SearchConfiguration.ScriptPath).Take(100))
            {
                string extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension is not (".ps1" or ".py")) continue;
                try
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length > 1_000_000) continue;
                    using var reader = new StreamReader(stream);
                    var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var buffer = new char[4096];
                    foreach (string line in new string(buffer, 0, reader.ReadBlock(buffer)).Split('\n').Take(20))
                    {
                        if (line.Length > 250 || !line.TrimStart().StartsWith('#')) break;
                        var match = ScriptHeader.Match(line);
                        if (match.Success) header.TryAdd(match.Groups[1].Value, match.Groups[2].Value.Trim());
                    }
                    if (!header.TryGetValue("title", out var title)) continue;
                    string arguments = header.GetValueOrDefault("arguments", "");
                    string icon = header.GetValueOrDefault("icon", "");
                    results.Add(new(title, arguments.Length > 0 ? $"{arguments} · Ctrl+K to enter arguments" : "Script command",
                        path, LauncherKind.Script) { CustomGlyph = icon.Length is > 0 and <= 8 ? icon : null, Argument = arguments });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return [.. results];
    }

    internal static async Task<LauncherResult[]> Processes(string query, CancellationToken token)
    {
        var candidates = new List<(Process Process, string Name, int Id, DateTime Start, TimeSpan Cpu)>();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                if (process.Id <= 4 || process.Id == Environment.ProcessId) continue;
                try
                {
                    string name = process.ProcessName;
                    if (name is "Midna" || LauncherSearch.Fuzzy(name, query) == 0) continue;
                    candidates.Add((process, name, process.Id, process.StartTime, process.TotalProcessorTime));
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
            long start = Stopwatch.GetTimestamp();
            await Task.Delay(330, token);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds * Environment.ProcessorCount;
            var result = new List<(LauncherResult Entry, double Cpu, long Memory)>();
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    candidate.Process.Refresh();
                    double cpu = Math.Clamp((candidate.Process.TotalProcessorTime - candidate.Cpu).TotalMilliseconds / elapsed * 100, 0, 100);
                    long memory = candidate.Process.WorkingSet64;
                    result.Add((new(candidate.Name, $"PID {candidate.Id}  ·  CPU {cpu:0.#}%  ·  {memory / 1048576.0:0.#} MB",
                        candidate.Id.ToString(CultureInfo.InvariantCulture), LauncherKind.Process)
                        { Number = candidate.Id, Argument = candidate.Start.Ticks.ToString(CultureInfo.InvariantCulture) }, cpu, memory));
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
            return [.. result.OrderByDescending(item => LauncherSearch.Fuzzy(item.Entry.Name, query)).ThenByDescending(item => item.Cpu)
                .ThenByDescending(item => item.Memory).Take(35).Select(item => item.Entry)];
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static void Kill(LauncherResult result)
    {
        using var process = Process.GetProcessById(result.Number);
        if (process.StartTime.Ticks.ToString(CultureInfo.InvariantCulture) != result.Argument)
            throw new InvalidOperationException("This process is no longer running.");
        process.Kill();
    }

    internal static async Task<LauncherResult[]> Packages(string query, CancellationToken token)
    {
        if (query.Length < 2 || query.StartsWith('-')) return [];
        token.ThrowIfCancellationRequested();
        if (PackageCache.TryGetValue(query, out var cached) && Environment.TickCount64 < cached.ExpiresAt)
            return cached.Results.Select(match => match.Result()).ToArray();
        string? output = await Output("winget.exe", ["search", "--query", query, "--source", "winget", "--disable-interactivity"], token);
        if (output is null) return [];
        var matches = new List<PackageMatch>();
        foreach (string line in output.Split('\n').SkipWhile(line => !line.Trim().StartsWith("-----")).Skip(1))
        {
            string[] columns = PackageColumns.Split(line.Trim());
            if (columns.Length < 3 || !PackageId.IsMatch(columns[1]) || columns[1].Contains('…')) continue;
            matches.Add(new(columns[0], columns[1], columns[2]));
            if (matches.Count == 20) break;
        }
        var result = matches.ToArray();
        if (result.Length > 0)
        {
            if (PackageCache.Count >= 32) PackageCache.Clear();
            PackageCache[query] = (Environment.TickCount64 + 60_000, result);
        }
        return result.Select(match => match.Result()).ToArray();
    }

    internal static async Task<LauncherResult[]> PowerPlans(CancellationToken token)
    {
        string? output = await Output(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), ["/list"], token);
        if (output is null) return [];
        return [.. output.Split('\n').Select(line => (Line: line, Id: PowerId.Match(line)))
            .Where(item => item.Id.Success && item.Line.IndexOf('(') >= 0 && item.Line.LastIndexOf(')') > item.Line.IndexOf('('))
            .Select(item => new LauncherResult(item.Line[(item.Line.IndexOf('(') + 1)..item.Line.LastIndexOf(')')],
                item.Line.TrimEnd().EndsWith('*') ? "Active power plan" : "Switch power plan", "power-plan", LauncherKind.System)
            { Argument = item.Id.Value })];
    }

    internal static ProcessStartInfo StartInfo(string program, IEnumerable<string> arguments, bool background = false)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = background };
        foreach (string value in arguments) info.ArgumentList.Add(value);
        return info;
    }

    private static async Task<string?> Output(string program, string[] arguments, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(9));
        token.ThrowIfCancellationRequested();
        var info = StartInfo(program, arguments, background: true);
        info.RedirectStandardOutput = true;
        info.StandardOutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            using var process = Process.Start(info);
            if (process is null) return null;
            try
            {
                var output = await process.StandardOutput.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return process.ExitCode == 0 ? output : null;
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
                token.ThrowIfCancellationRequested();
                return null;
            }
        }
        catch (Win32Exception) { return null; }
    }

    [DllImport("powrprof.dll")] internal static extern uint PowerSetActiveScheme(nint root, ref Guid scheme);
}
