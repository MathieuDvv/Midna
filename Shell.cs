using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

internal readonly record struct GlazeDesktopWindow(Guid Id, bool Displayed, bool Minimized, string? ProcessName);
internal sealed record GlazeWorkspaceLayout(Dictionary<nint, (int Left, int Top, int Right)> Edges, HashSet<nint> FullscreenWindows);

internal sealed class GlazeLayout
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(440) };
    private readonly string? cli;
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
            var instances = Process.GetProcessesByName("glazewm");
            running = instances.Length > 0;
            foreach (var instance in instances) instance.Dispose();
            return running;
        }
    }

    internal GlazeLayout()
    {
        var candidate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "glzr.io", "GlazeWM", "cli", "glazewm.exe");
        cli = File.Exists(candidate) ? candidate : (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder.Trim('"'), "glazewm.exe")).FirstOrDefault(File.Exists);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RefreshNow();
        };
    }

    internal void RefreshSoon()
    {
        if (cli is null) return;
        timer.Stop();
        timer.Start();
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

    internal async Task<GlazeWorkspaceLayout> ReadWorkspaceLayout()
    {
        var layout = new GlazeWorkspaceLayout([], []);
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
                    ReadFullscreenWindows(workspace, layout.FullscreenWindows);
                    break;
                }
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        return layout;
    }

    private static void ReadFullscreenWindows(JsonElement node, HashSet<nint> windows)
    {
        if (node.TryGetProperty("type", out var type) && type.GetString() == "window" &&
            node.TryGetProperty("state", out var state) && state.TryGetProperty("type", out var stateType) &&
            stateType.GetString() == "fullscreen" && node.TryGetProperty("handle", out var handle) &&
            handle.TryGetInt64(out long value))
            windows.Add((nint)value);
        if (node.TryGetProperty("children", out var children))
            foreach (var child in children.EnumerateArray()) ReadFullscreenWindows(child, windows);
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
