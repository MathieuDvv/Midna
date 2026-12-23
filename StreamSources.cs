using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Devices.Enumeration;

namespace Midna;

/// <summary>The floating window Midna Settings opens to show a capture card, framed like a Parsec stream.</summary>
internal static class StreamViewer
{
    internal const string Key = "midna-stream";
    /// <summary>Window property the viewer sets on itself, so the shell can tell it from Midna's other WinUI windows.</summary>
    internal const string Property = "Midna.StreamViewer";

    internal static bool IsViewer(nint window) => window != 0 && GetProp(window, Property) != 0;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
}

internal sealed record CaptureSource(string Id, string Device, string Name);
internal sealed record ParsecHost(string PeerId, string Name, string Owner);

/// <summary>
/// Things Midna Search can open as if they were apps: video capture cards (a console on the other side of an HDMI
/// capture dongle) and computers reachable through Parsec.
/// </summary>
internal sealed class StreamSources : IDisposable
{
    internal const string CapturePrefix = "capture:";
    internal const string ParsecPrefix = "parsec:";

    // Capture cards describe themselves in many ways; webcams rarely use any of these words.
    private static readonly Regex CaptureName = new(
        @"captur|acquisi|hdmi|ugreen|cam ?link|elgato|avermedia|live gamer|game ?capture|usb ?3(\.0)? ?video|^usb video$|video ?grabber|magewell|ripsaw|ezcap|genki|ms21\d\d",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex VirtualCamera = new(@"\bobs\b|broadcast|virtual|droidcam|iriun|snap camera|xsplit",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Preferences preferences;
    private readonly Action save;
    private readonly Dispatcher dispatcher;
    private readonly string settingsFile;
    private readonly DeviceWatcher? watcher;
    private readonly CaptureSignalMonitor signals;
    private readonly Dictionary<string, Process> viewers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ParsecHosts parsec = new();
    private CaptureSource[] captures = [];
    private int refreshVersion;
    private bool disposed;
    private bool watchSignals;

    /// <summary>Raised on the UI thread when a capture card is plugged in or removed, or Parsec computers are read.</summary>
    internal event Action? Changed;
    internal event Action? SignalsChanged;

    internal StreamSources(Preferences preferences, Action save, Dispatcher dispatcher, string settingsFile)
    {
        this.preferences = preferences;
        this.save = save;
        this.dispatcher = dispatcher;
        this.settingsFile = settingsFile;
        signals = new CaptureSignalMonitor(dispatcher);
        signals.Changed += () => SignalsChanged?.Invoke();
        try
        {
            watcher = DeviceInformation.CreateWatcher(DeviceClass.VideoCapture);
            watcher.Added += (_, _) => QueueRefresh();
            watcher.Removed += (_, _) => QueueRefresh();
            watcher.Updated += (_, _) => QueueRefresh();
            watcher.EnumerationCompleted += (_, _) => QueueRefresh();
            watcher.Start();
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            watcher = null;
            QueueRefresh();
        }
        if (preferences.SearchEnabled) _ = parsec.RefreshIfStale(() => Post(() => Changed?.Invoke()));
    }

    internal CaptureSource[] LiveCaptures() => captures.Where(source => signals.IsLive(source.Id)).ToArray();

    internal void WatchSignals(bool watch)
    {
        if (watchSignals == watch) return;
        watchSignals = watch;
        UpdateSignalDevices();
    }

    private void UpdateSignalDevices() =>
        signals.Configure(watchSignals ? captures.Select(source => source.Id) : []);

    internal LauncherEntry[] Entries()
    {
        _ = parsec.RefreshIfStale(() => Post(() => Changed?.Invoke()));
        return
        [
            .. captures.Select(source => new LauncherEntry(source.Name, "Capture card  ·  " + source.Device, CapturePrefix + source.Id, "Stream")),
            .. parsec.Hosts.Select(host => new LauncherEntry(host.Name,
                "Parsec" + (host.Owner.Length > 0 ? "  ·  " + host.Owner : ""), ParsecPrefix + host.PeerId, "Stream"))
        ];
    }

    internal async Task<bool> Open(string target, IReadOnlyList<DesktopWindow> windows)
    {
        if (target.StartsWith(ParsecPrefix, StringComparison.Ordinal))
        {
            string peer = target[ParsecPrefix.Length..];
            if (peer.Length is 0 or > 128 || !peer.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                return false;
            // Parsec opens the stream window for this computer directly, without its main window. The link goes straight
            // to parsecd, as its URL handler does: through the shell, Windows can append a "/" that Parsec reads as part of the id.
            string link = "parsec://peer_id=" + peer;
            if (ParsecApp.InstalledExecutable() is not { } parsecd) return DesktopApps.Launch(link);
            try
            {
                var connect = new ProcessStartInfo(parsecd) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(parsecd)! };
                connect.ArgumentList.Add(link);
                using var parsecProcess = Process.Start(connect);
                return parsecProcess is not null;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
        if (!target.StartsWith(CapturePrefix, StringComparison.Ordinal)) return false;
        string id = target[CapturePrefix.Length..];
        if (!viewers.TryGetValue(id, out var existing) || HasExited(existing))
            await signals.ReleaseForViewer(id);
        if (disposed) return false;
        if (captures.FirstOrDefault(source => source.Id == id) is not { } capture) return false;
        if (viewers.TryGetValue(id, out var running))
        {
            if (!HasExited(running) && windows.FirstOrDefault(window => window.AppKey == StreamViewer.Key &&
                window.OwnerProcess == running.Id) is { } open)
            {
                Native.Activate(open.Handle);
                return true;
            }
            if (!HasExited(running)) return true; // Still starting.
            running.Dispose();
            viewers.Remove(id);
        }
        var executable = Path.Combine(AppContext.BaseDirectory, "Settings", "Midna.Settings.exe");
        if (!File.Exists(executable)) return false;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        start.ArgumentList.Add("--capture");
        start.ArgumentList.Add(capture.Id);
        start.ArgumentList.Add(capture.Name);
        start.ArgumentList.Add("--file");
        start.ArgumentList.Add(settingsFile);
        try
        {
            if (Process.Start(start) is not { } process) return false;
            viewers[id] = process;
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>The capture card shown by a viewer window, from the process Midna started for it.</summary>
    internal CaptureSource? SourceFor(DesktopWindow window) =>
        viewers.FirstOrDefault(pair => !HasExited(pair.Value) && pair.Value.Id == window.OwnerProcess).Key is { } id
            ? captures.FirstOrDefault(source => source.Id == id) : null;

    internal void Rename(DesktopWindow window)
    {
        if (SourceFor(window) is { } source) Rename(source);
    }

    internal void Rename(string target)
    {
        if (target.StartsWith(CapturePrefix, StringComparison.Ordinal) &&
            captures.FirstOrDefault(source => source.Id == target[CapturePrefix.Length..]) is { } capture)
            Rename(capture);
    }

    private void Rename(CaptureSource source)
    {
        string? name = TextPrompt.Ask("Rename capture card", "Name shown in Midna Search, for example Switch 2.", source.Name, maxLength: 80);
        if (name is null || name == source.Name) return;
        preferences.CaptureNames[source.Id] = name;
        if (preferences.StreamPlacements.TryGetValue(CapturePrefix + source.Name, out var placement))
            preferences.StreamPlacements.TryAdd(CapturePrefix + name, placement);
        save();
        if (viewers.TryGetValue(source.Id, out var viewer) && !HasExited(viewer))
        {
            viewer.Refresh();
            nint handle = viewer.MainWindowHandle;
            if (StreamViewer.IsViewer(handle))
                SendWindowText(handle, 0x000C, 0, name, 0x0002, 100, out _); // WM_SETTEXT
        }
        captures = captures.Select(capture => capture.Id == source.Id ? capture with { Name = name } : capture).ToArray();
        Changed?.Invoke();
    }

    private void QueueRefresh()
    {
        if (disposed) return;
        int version = Interlocked.Increment(ref refreshVersion);
        _ = Task.Run(async () =>
        {
            await Task.Delay(250).ConfigureAwait(false); // Devices arrive as several notifications.
            if (version != Volatile.Read(ref refreshVersion) || disposed) return;
            CaptureSource[] found;
            try
            {
                var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask().ConfigureAwait(false);
                found = devices.Where(device => device.IsEnabled && IsCaptureCard(device.Name))
                    .Select(device => new CaptureSource(device.Id, device.Name, device.Name)).ToArray();
            }
            catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException) { return; }
            Post(() =>
            {
                var named = found.Select(source => source with
                {
                    Name = preferences.CaptureNames.TryGetValue(source.Id, out var custom) && !string.IsNullOrWhiteSpace(custom) ? custom : source.Name
                }).ToArray();
                if (named.SequenceEqual(captures)) return;
                captures = named;
                UpdateSignalDevices();
                Changed?.Invoke();
            });
        });
    }

    internal static bool IsCaptureCard(string name) => CaptureName.IsMatch(name) && !VirtualCamera.IsMatch(name);

    private void Post(Action action)
    {
        if (!disposed) dispatcher.BeginInvoke(() => { if (!disposed) action(); });
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    public void Dispose()
    {
        disposed = true;
        signals.Dispose();
        try { if (watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop(); }
        catch (Exception error) when (error is COMException or InvalidOperationException) { }
        foreach (var process in viewers.Values) process.Dispose();
        viewers.Clear();
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint SendWindowText(nint window, uint message, nint wParam, string text, uint flags, uint timeout, out nint result);
}

/// <summary>Computers the signed-in Parsec account can connect to, read from Parsec's web API.</summary>
internal sealed class ParsecHosts
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "parsec-hosts.log");
    private Task? reading;
    private long? readAt;

    internal ParsecHost[] Hosts { get; private set; } = [];

    internal Task RefreshIfStale(Action changed)
    {
        if (reading is { IsCompleted: false } || readAt is { } last && Environment.TickCount64 - last < 60_000) return Task.CompletedTask;
        readAt = Environment.TickCount64;
        return reading = Refresh(changed);
    }

    private async Task Refresh(Action changed)
    {
        if (ParsecApp.InstalledExecutable() is null) { Log("Parsec is not installed"); return; }
        var hosts = await Task.Run(() =>
        {
            if (Session() is { } session) return Read(session);
            Log("no Parsec session (signed out, or user.bin unreadable)");
            return Task.FromResult<ParsecHost[]?>(null);
        }).ConfigureAwait(true);
        if (hosts is null || hosts.SequenceEqual(Hosts)) return;
        Hosts = hosts;
        changed();
    }

    /// <summary>Records how the last lookups went, without the session or host details, to diagnose an empty list.</summary>
    private static void Log(string message)
    {
        try
        {
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 32 * 1024) File.Delete(LogPath);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The session Parsec saved when the user signed in: user.bin is JSON with a session_id, encrypted for this
    /// Windows user. It is read on demand and never stored or logged by Midna.
    /// </summary>
    private static string? Session()
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Parsec", "user.bin");
            if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024) return null;
            byte[] data = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(path), null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            // Parsec writes the JSON as a C string: drop its terminating NUL before parsing.
            int length = data.Length;
            while (length > 0 && data[length - 1] is 0 or (byte)' ' or (byte)'\r' or (byte)'\n') length--;
            using var document = JsonDocument.Parse(data.AsMemory(0, length));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("session_id", out var session) &&
                session.GetString() is { Length: > 0 and <= 256 } value ? value : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            System.Security.Cryptography.CryptographicException)
        {
            Log("Parsec session unreadable: " + error.GetType().Name);
            return null;
        }
    }

    private static async Task<ParsecHost[]?> Read(string session)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://kessel-api.parsec.app/v2/hosts?mode=desktop&public=false");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Log($"host list request failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                return null;
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                Log("unexpected reply, top-level fields: " + (document.RootElement.ValueKind == JsonValueKind.Object
                    ? string.Join(", ", document.RootElement.EnumerateObject().Select(property => property.Name)) : document.RootElement.ValueKind.ToString()));
                return [];
            }
            var hosts = new List<ParsecHost>();
            foreach (var host in data.EnumerateArray())
            {
                if (!host.TryGetProperty("peer_id", out var peer) || peer.GetString() is not { Length: > 0 } id) continue;
                // This PC is listed as a host too, and offline computers can't be streamed.
                if (host.TryGetProperty("self", out var self) && self.ValueKind == JsonValueKind.True ||
                    host.TryGetProperty("online", out var online) && online.ValueKind == JsonValueKind.False) continue;
                string name = host.TryGetProperty("name", out var value) ? value.GetString() ?? "" : "";
                string owner = host.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object &&
                    user.TryGetProperty("name", out var ownerName) ? ownerName.GetString() ?? "" : "";
                hosts.Add(new(id, name.Length > 0 ? name : "Parsec computer", owner));
            }
            Log($"Parsec returned {data.GetArrayLength()} computer(s), {hosts.Count} to show");
            return [.. hosts.OrderBy(host => host.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            Log("host list request failed: " + error.GetType().Name + ": " + error.Message);
            return null;
        }
    }
}
