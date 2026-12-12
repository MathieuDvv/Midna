using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Midna;

internal sealed class AppBar : IDisposable
{
    private const uint New = 0, Remove = 1, QueryPosition = 2, SetPosition = 3;
    private static readonly uint Callback = Native.RegisterWindowMessage("Midna.AppBar.Position");
    private readonly HwndSource source;
    private readonly Action changed;
    private bool registered;
    private bool positioned;
    private Native.Rect? lastRequest;
    private Native.Rect lastResult;

    internal AppBar(Action changed)
    {
        this.changed = changed;
        source = new HwndSource(new HwndSourceParameters("Midna work-area reservation", 1, 1)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = Native.ToolWindow | Native.NoActivate
        });
        source.AddHook(Message);
    }

    internal Native.Rect Reserve(Native.Display display, int height, bool bottom)
    {
        var bounds = display.Bounds;
        var rect = bottom ? bounds with { Top = bounds.Bottom - height } : bounds with { Bottom = bounds.Top + height };
        if (!registered)
        {
            Native.Place(source.Handle, rect);
            var registration = Data(source.Handle);
            registration.Callback = Callback;
            registered = Send(New, ref registration) != 0;
            if (!registered) return rect;
        }

        if (lastRequest == rect) return lastResult;
        var position = Data(source.Handle);
        position.Edge = bottom ? 3u : 1u;
        position.Rect = bounds;
        Send(QueryPosition, ref position);
        if (bottom) position.Rect.Top = position.Rect.Bottom - height;
        else position.Rect.Bottom = position.Rect.Top + height;
        if (!positioned || lastResult != position.Rect)
        {
            Send(SetPosition, ref position);
            Native.Place(source.Handle, position.Rect);
            positioned = true;
        }
        lastRequest = rect;
        return lastResult = position.Rect;
    }

    internal void Release()
    {
        if (!registered) return;
        registered = false;
        positioned = false;
        lastRequest = null;
        var data = Data(source.Handle);
        Send(Remove, ref data);
    }

    internal void ExplorerRestarted()
    {
        registered = false;
        positioned = false;
        lastRequest = null;
    }

    private nint Message(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == Callback && wParam == 1 && registered)
        {
            // Position changes are broadcast to all AppBars; unchanged positions need no new reservation.
            lastRequest = null;
            changed();
        }
        return 0;
    }

    public void Dispose()
    {
        Release();
        source.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AppBarData
    {
        internal uint Size;
        internal nint Window;
        internal uint Callback, Edge;
        internal Native.Rect Rect;
        internal nint Param;
    }

    internal static AppBarData Data(nint window) => new() { Size = (uint)Marshal.SizeOf<AppBarData>(), Window = window };
    [DllImport("shell32.dll", EntryPoint = "SHAppBarMessage")] internal static extern nuint Send(uint message, ref AppBarData data);
}

internal sealed class TaskbarLease : IDisposable
{
    private readonly string recovery;
    private uint? original;

    internal TaskbarLease(string directory)
    {
        recovery = Path.Combine(directory, "taskbar-state");
        if (File.Exists(recovery) && uint.TryParse(File.ReadAllText(recovery), out uint previous))
        {
            original = previous;
            Restore();
        }
    }

    internal bool Hide()
    {
        var shell = Native.FindWindow("Shell_TrayWnd", null);
        if (shell == 0) return false;
        var data = AppBar.Data(shell);
        var state = (uint)AppBar.Send(4, ref data);
        if ((state & 1) != 0) return true;

        if (original is null)
        {
            File.WriteAllText(recovery, state.ToString(System.Globalization.CultureInfo.InvariantCulture));
            original = state;
        }
        data.Param = (nint)(state | 1);
        AppBar.Send(10, ref data);
        return ((uint)AppBar.Send(4, ref data) & 1) != 0;
    }

    internal void Restore()
    {
        if (original is not uint state) return;
        var shell = Native.FindWindow("Shell_TrayWnd", null);
        if (shell == 0) return;
        var data = AppBar.Data(shell);
        var current = (uint)AppBar.Send(4, ref data);
        data.Param = (nint)((current & ~1u) | (state & 1));
        if ((current & 1) != (state & 1)) AppBar.Send(10, ref data);
        if (((uint)AppBar.Send(4, ref data) & 1) != (state & 1)) return;
        File.Delete(recovery);
        original = null;
    }

    public void Dispose() => Restore();
}

internal readonly record struct GlazeDisplayedWorkspace(string Name, bool Focused, bool Empty);
internal readonly record struct GlazeDesktopWindow(Guid Id, bool Displayed, bool Minimized, string? ProcessName);
internal sealed record GlazeWorkspaceLayout(Dictionary<nint, (int Left, int Top, int Right)> Edges,
    HashSet<nint> FullscreenWindows, List<(Guid Id, bool NeedsFloating, nint Handle, bool Viewer)> ParsecWindowsToFloat);

internal sealed class GlazeLayout
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(440) };
    private readonly GlazeQueries queries = new();
    private readonly string? cli;
    private readonly string? installedManager;
    private long nextProbe;
    private bool running;

    internal bool IsRunning
    {
        get
        {
            if (cli is null) return false;
            long now = Environment.TickCount64;
            if (now < nextProbe) return running;
            nextProbe = now + 2500;
            running = RunningInThisSession();
            return running;
        }
    }

    internal GlazeLayout()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "glzr.io", "GlazeWM");
        var candidate = Path.Combine(directory, "cli", "glazewm.exe");
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "GlazeWM", "version.txt")))
            installedManager = Path.Combine(directory, "glazewm.exe");
        cli = File.Exists(candidate) ? candidate : (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder.Trim('"'), "glazewm.exe")).FirstOrDefault(File.Exists);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RefreshNow();
        };
    }

    private static bool RunningInThisSession()
    {
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        bool found = false;
        foreach (var instance in Process.GetProcessesByName("glazewm"))
        {
            using (instance)
            {
                if (found) continue;
                try
                {
                    if (instance.SessionId != session) continue;
                    string? path = instance.MainModule?.FileName;
                    found = path is null || !string.Equals(
                        Path.GetFileName(Path.GetDirectoryName(path)), "cli", StringComparison.OrdinalIgnoreCase);
                }
                catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 5) { found = true; }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return found;
    }

    internal void StartBundled()
    {
        if (installedManager is null || !File.Exists(installedManager) || RunningInThisSession()) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(installedManager)
            {
                WorkingDirectory = Path.GetDirectoryName(installedManager)!,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            nextProbe = 0;
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal void RefreshSoon()
    {
        if (cli is null) return;
        timer.Stop();
        timer.Start();
    }

    internal void Stop()
    {
        timer.Stop();
        _ = queries.Stop();
    }

    internal void RefreshNow()
    {
        if (cli is null) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(cli, "command wm-redraw") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal async Task<bool> RunSearchCommand(string[] arguments)
    {
        if (!IsRunning) return false;
        try
        {
            using var result = JsonDocument.Parse(await RunCli(["command", .. arguments], CancellationToken.None) ?? "{}");
            return result.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    internal bool Reload()
    {
        if (cli is null || !IsRunning) return false;
        try
        {
            using var result = JsonDocument.Parse(RunCli(["command", "wm-reload-config"], CancellationToken.None).GetAwaiter().GetResult() ?? "{}");
            return result.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal async Task<GlazeWorkspaceLayout> ReadWorkspaceLayout(bool parsecTopmost)
    {
        var layout = new GlazeWorkspaceLayout([], [], []);
        if (!IsRunning) return layout;
        try
        {
            using var response = JsonDocument.Parse(await RunCli(["query", "monitors"], CancellationToken.None).ConfigureAwait(false) ?? "{}");
            if (!response.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("monitors", out var monitors)) return layout;
            foreach (var monitor in monitors.EnumerateArray())
            {
                if (!monitor.TryGetProperty("handle", out var handle) || !handle.TryGetInt64(out long id) ||
                    !monitor.TryGetProperty("children", out var workspaces)) continue;
                foreach (var workspace in workspaces.EnumerateArray())
                {
                    if (!workspace.TryGetProperty("isDisplayed", out var shown) || shown.ValueKind != JsonValueKind.True ||
                        !workspace.TryGetProperty("x", out var x) || !workspace.TryGetProperty("y", out var y) ||
                        !workspace.TryGetProperty("width", out var width) ||
                        !x.TryGetInt32(out int left) || !y.TryGetInt32(out int top) ||
                        !width.TryGetInt32(out int size) || size <= 0) continue;
                    layout.Edges[(nint)id] = (left, top, left + size);
                    ReadLayoutWindows(workspace, layout, parsecTopmost);
                    break;
                }
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        return layout;
    }

    private static void ReadLayoutWindows(JsonElement node, GlazeWorkspaceLayout layout, bool parsecTopmost)
    {
        if (node.TryGetProperty("type", out var type) && type.GetString() == "window" &&
            node.TryGetProperty("state", out var state) && state.TryGetProperty("type", out var stateType))
        {
            string? mode = stateType.GetString();
            if (mode == "fullscreen" && node.TryGetProperty("handle", out var handle) && handle.TryGetInt64(out long value))
                layout.FullscreenWindows.Add((nint)value);
            bool needsFloating = mode is "tiling" or "fullscreen";
            bool needsTopmost = mode == "floating" &&
                (state.TryGetProperty("shownOnTop", out var onTop) && onTop.ValueKind == JsonValueKind.True) != parsecTopmost;
            // Parsec streams and Midna's capture card viewers float above the tiled windows.
            nint window = node.TryGetProperty("handle", out var windowHandle) && windowHandle.TryGetInt64(out long windowValue) ? (nint)windowValue : 0;
            bool viewer = StreamViewer.IsViewer(window);
            bool stream = viewer || node.TryGetProperty("processName", out var process) && ParsecApp.IsExecutable(process.GetString());
            if ((needsFloating || needsTopmost) && stream &&
                node.TryGetProperty("id", out var id) && id.TryGetGuid(out var container))
                layout.ParsecWindowsToFloat.Add((container, needsFloating, window, viewer));
        }
        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray()) ReadLayoutWindows(child, layout, parsecTopmost);
    }

    /// <param name="saved">Where the user last left a window like this one, to float it there instead of centred.</param>
    internal async Task FloatParsec(List<(Guid Id, bool NeedsFloating, nint Handle, bool Viewer)> windows, bool topmost,
        Func<nint, Native.Rect?> saved)
    {
        try
        {
            string onTop = topmost ? "--shown-on-top=true" : "--shown-on-top=false";
            foreach (var (id, needsFloating, handle, viewer) in windows)
            {
                string[] options = !needsFloating ? [] :
                    saved(handle) is { } bounds ? ["--centered=false", "--x-pos", bounds.Left.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "--y-pos", bounds.Top.ToString(System.Globalization.CultureInfo.InvariantCulture), "--width", bounds.Width + "px", "--height", bounds.Height + "px"] :
                    viewer ? ["--centered=true", .. VideoSize(handle)] :
                    ["--centered=true", "--width", "70%", "--height", "70%"];
                await RunCli(["command", "--id", id.ToString(), "set-floating", onTop, ..options], CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>A 16:9 floating size for a capture card viewer: 70% of the display's height, narrower on wide screens.</summary>
    private static string[] VideoSize(nint viewer)
    {
        var work = Native.WorkArea(Native.MonitorFromWindow(viewer, 2), default);
        if (work.Width <= 0 || work.Height <= 0) return ["--width", "70%", "--height", "70%"];
        int height = work.Height * 7 / 10, width = Math.Min(work.Width * 9 / 10, height * 16 / 9);
        height = width * 9 / 16;
        return ["--width", width + "px", "--height", height + "px"];
    }

    internal async Task IgnoreOverlays(IReadOnlySet<nint> windows, CancellationToken cancellation)
    {
        if (cli is null || windows.Count == 0) return;
        try
        {
            using var response = JsonDocument.Parse(await RunCli(["query", "windows"], cancellation).ConfigureAwait(false) ?? "{}");
            if (!response.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("windows", out var list)) return;
            foreach (var window in list.EnumerateArray())
            {
                if (!window.TryGetProperty("handle", out var handle) || !handle.TryGetInt64(out long value) || !windows.Contains((nint)value)) continue;
                if (window.TryGetProperty("id", out var id) && Guid.TryParse(id.GetString(), out var container))
                    await RunCli(["command", "--id", container.ToString(), "ignore"], cancellation).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
    }

    internal async Task<IReadOnlyDictionary<nint, GlazeDesktopWindow>?> ReadDesktopWindows()
    {
        if (!IsRunning) return null;
        try
        {
            using var response = JsonDocument.Parse(await RunCli(["query", "monitors"], CancellationToken.None).ConfigureAwait(false) ?? "{}");
            if (!response.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("monitors", out var monitors)) return null;
            var windows = new Dictionary<nint, GlazeDesktopWindow>();
            foreach (var monitor in monitors.EnumerateArray())
            {
                if (!monitor.TryGetProperty("children", out var workspaces)) continue;
                foreach (var workspace in workspaces.EnumerateArray())
                {
                    bool displayed = workspace.TryGetProperty("isDisplayed", out var shown) && shown.ValueKind == JsonValueKind.True;
                    ReadWorkspaceWindows(workspace, displayed, windows);
                }
            }
            return windows;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static void ReadWorkspaceWindows(JsonElement node, bool displayed, Dictionary<nint, GlazeDesktopWindow> windows)
    {
        if (node.TryGetProperty("type", out var type) && type.GetString() == "window" &&
            node.TryGetProperty("handle", out var handle) && handle.TryGetInt64(out long value) &&
            node.TryGetProperty("id", out var id) && id.TryGetGuid(out var container) &&
            node.TryGetProperty("state", out var state) && state.TryGetProperty("type", out var stateType))
        {
            string? process = node.TryGetProperty("processName", out var name) ? name.GetString() : null;
            windows[(nint)value] = new(container, displayed, stateType.GetString() == "minimized", process);
        }
        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray()) ReadWorkspaceWindows(child, displayed, windows);
    }

    private static readonly Regex WorkspaceSection = new(@"(?ms)^workspaces:[^\r\n]*\r?\n(?<body>.*?)(?=^[^\s#]|\z)");
    private static readonly Regex WorkspaceEntry = new(@"(?m)^\s*-\s+(?=\S)");
    private static readonly Regex WorkspaceName = new(@"(?m)^\s*name:[ \t]*(?:'(?<name>[^']*)'|""(?<name>[^""]*)""|(?<name>[^\s#]+))");
    private static readonly Regex WorkspaceMonitor = new(@"(?m)^\s*bind_to_monitor:[ \t]*(?<index>\d+)");

    // Step through the workspaces that belong to the focused monitor, like switching spaces on one display.
    internal async Task FocusAdjacentWorkspace(bool next)
    {
        if (cli is null) return;
        try
        {
            using var response = JsonDocument.Parse(await RunCli(["query", "monitors"], CancellationToken.None) ?? "{}");
            if (!response.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("monitors", out var monitors)) return;
            int index = 0, focusedIndex = -1;
            string? current = null;
            foreach (var monitor in monitors.EnumerateArray())
            {
                if (monitor.TryGetProperty("hasFocus", out var focus) && focus.ValueKind == JsonValueKind.True &&
                    monitor.TryGetProperty("children", out var workspaces))
                {
                    focusedIndex = index;
                    foreach (var workspace in workspaces.EnumerateArray())
                        if (workspace.TryGetProperty("isDisplayed", out var shown) && shown.ValueKind == JsonValueKind.True &&
                            workspace.TryGetProperty("name", out var name))
                            current = name.GetString();
                }
                index++;
            }
            if (focusedIndex < 0 || current is null) return;
            var names = WorkspacesOn(focusedIndex);
            int at = names.IndexOf(current);
            string[] command;
            if (at >= 0)
            {
                int target = at + (next ? 1 : -1);
                if (target < 0 || target >= names.Count) return; // Like spaces, stop at the first and last workspace.
                command = ["command", "focus", "--workspace", names[target]];
            }
            else command = ["command", "focus", next ? "--next-active-workspace-on-monitor" : "--prev-active-workspace-on-monitor"];
            await RunCli(command, CancellationToken.None);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
    }

    private static List<string> WorkspacesOn(int monitor)
    {
        var names = new List<string>();
        var path = GlazeGaps.FindConfig();
        if (path is null) return names;
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return names; }
        var body = WorkspaceSection.Match(text).Groups["body"];
        if (!body.Success) return names;
        var starts = WorkspaceEntry.Matches(body.Value).Select(match => match.Index).Append(body.Value.Length).ToArray();
        for (int i = 0; i + 1 < starts.Length; i++)
        {
            string entry = body.Value[starts[i]..starts[i + 1]];
            // Strip the list marker so the first key reads like the others.
            entry = WorkspaceEntry.Replace(entry, "", 1);
            var name = WorkspaceName.Match(entry);
            if (!name.Success) continue;
            var bound = WorkspaceMonitor.Match(entry);
            if (bound.Success && int.Parse(bound.Groups["index"].Value) != monitor) continue;
            names.Add(name.Groups["name"].Value);
        }
        return names;
    }

    /// <summary>The workspace shown on a display (by monitor handle), whether it has focus, and whether it holds no windows.</summary>
    internal async Task<GlazeDisplayedWorkspace?> ReadDisplayedWorkspace(nint monitor)
    {
        if (!IsRunning) return null;
        try
        {
            using var response = JsonDocument.Parse(await RunCli(["query", "monitors"], CancellationToken.None).ConfigureAwait(false) ?? "{}");
            return DisplayedWorkspace(response.RootElement, monitor);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { return null; }
    }

    internal async Task<bool> FocusWorkspace(string name)
    {
        if (!IsRunning) return false;
        try { return Succeeded(await RunCli(["command", "focus", "--workspace", name], CancellationToken.None).ConfigureAwait(false)); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Moves a managed window to the workspace shown on a display and focuses it there. False when GlazeWM does not manage it.</summary>
    internal async Task<bool> MoveWindowToDisplay(nint window, nint monitor)
    {
        if (!IsRunning) return false;
        try
        {
            using var response = JsonDocument.Parse(await RunCli(["query", "monitors"], CancellationToken.None).ConfigureAwait(false) ?? "{}");
            if (DisplayedWorkspace(response.RootElement, monitor) is not { } workspace) return false;
            Guid? container = null;
            if (response.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("monitors", out var monitors))
                foreach (var item in monitors.EnumerateArray())
                    container ??= FindContainer(item, window);
            if (container is not { } id) return false;
            if (!Succeeded(await RunCli(["command", "--id", id.ToString(), "move", "--workspace", workspace.Name], CancellationToken.None).ConfigureAwait(false)))
                return false;
            await RunCli(["command", "focus", "--container-id", id.ToString()], CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static GlazeDisplayedWorkspace? DisplayedWorkspace(JsonElement root, nint monitor)
    {
        if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("monitors", out var monitors)) return null;
        foreach (var item in monitors.EnumerateArray())
        {
            if (!item.TryGetProperty("handle", out var handle) || !handle.TryGetInt64(out long value) || (nint)value != monitor ||
                !item.TryGetProperty("children", out var workspaces)) continue;
            foreach (var workspace in workspaces.EnumerateArray())
            {
                if (!workspace.TryGetProperty("isDisplayed", out var shown) || shown.ValueKind != JsonValueKind.True ||
                    !workspace.TryGetProperty("name", out var name) || name.GetString() is not { Length: > 0 } text) continue;
                bool focused = workspace.TryGetProperty("hasFocus", out var focus) && focus.ValueKind == JsonValueKind.True;
                return new(text, focused, !HasWindow(workspace));
            }
        }
        return null;
    }

    private static bool HasWindow(JsonElement node)
    {
        if (!node.TryGetProperty("children", out var children)) return false;
        foreach (var child in children.EnumerateArray())
            if (child.TryGetProperty("type", out var type) && type.GetString() == "window" || HasWindow(child)) return true;
        return false;
    }

    private static Guid? FindContainer(JsonElement node, nint window)
    {
        if (node.TryGetProperty("type", out var type) && type.GetString() == "window" &&
            node.TryGetProperty("handle", out var handle) && handle.TryGetInt64(out long value) && (nint)value == window &&
            node.TryGetProperty("id", out var id) && id.TryGetGuid(out var container))
            return container;
        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray())
                if (FindContainer(child, window) is { } found) return found;
        return null;
    }

    private static bool Succeeded(string? response)
    {
        if (response is null) return false;
        using var result = JsonDocument.Parse(response);
        return result.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
    }

    internal async Task<bool> SetDesktopMinimized(Guid windowId, bool minimize)
    {
        try
        {
            string command = minimize ? "set-minimized" : "toggle-minimized";
            using var response = JsonDocument.Parse(await RunCli(["command", "--id", windowId.ToString(), command], CancellationToken.None).ConfigureAwait(false) ?? "{}");
            return response.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { return false; }
    }

    private async Task<string?> RunCli(string[] arguments, CancellationToken cancellation)
    {
        if (arguments[0] == "query" && await queries.Read(arguments, cancellation).ConfigureAwait(false) is { } result)
            return result;
        var start = new ProcessStartInfo(cli!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        if (process is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(2200));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            return process.ExitCode == 0 ? await output.ConfigureAwait(false) : null;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw;
        }
    }
}
