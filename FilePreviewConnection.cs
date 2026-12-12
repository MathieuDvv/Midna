using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Midna;

/// <summary>Shares a WinUI host between file previews, Search and desktop widget backdrops.</summary>
internal sealed class FilePreviewConnection : IDisposable
{
    internal static FilePreviewConnection? Current { get; private set; }
    private readonly Dispatcher dispatcher;
    private readonly string executable;
    private readonly DispatcherTimer? idle;
    private readonly Dictionary<long, Action<bool>> widgetMaterials = [];
    private Host? host;
    private long nextMaterial, retryAt, displayed, launcherSession;
    private int widgetOpacity = 100;
    private bool disposed;
    private (bool Search, bool Rupee)? launcherState;
    private Action? open, close;
    internal Action<FilePreviewMessage>? LauncherMessage { get; set; }
    internal bool LauncherEnabled => launcherState?.Search == true;
    private bool Connected => host?.Connected == true;

    private sealed class Host
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Channel<FilePreviewMessage> Outgoing = Channel.CreateUnbounded<FilePreviewMessage>(
            new UnboundedChannelOptions { SingleReader = true });
        internal volatile bool Connected, Finished;
    }

    internal FilePreviewConnection(Dispatcher dispatcher, string directory, bool onDemand)
    {
        this.dispatcher = dispatcher;
        Current = this;
        executable = Path.Combine(directory, "Settings", "Midna.Settings.exe");
        if (onDemand)
        {
            idle = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMinutes(1) };
            idle.Tick += (_, _) =>
            {
                if (HostIdle) StopHost();
                else idle.Stop();
            };
        }
        else EnsureHost();
    }

    internal bool ToggleLauncher(int x, int y)
    {
        if (!LauncherEnabled || !EnsureHost()) return false;
        TouchHost();
        return Post(new(0, "launcher", x, y,
            AnchorWindow: Native.GetForegroundWindow().ToInt64(), Width: Environment.ProcessId));
    }

    private bool EnsureHost()
    {
        if (disposed) return false;
        if (host is { } existing) return !existing.Finished;
        if (Environment.TickCount64 < retryAt || !File.Exists(executable)) return false;
        var current = new Host();
        host = current;
        PublishLauncherState();
        TouchHost();
        _ = Task.Run(() => Connect(current));
        return true;
    }

    internal void ConfigureLauncher(bool search, bool rupee)
    {
        if (launcherState == (search, rupee)) return;
        launcherState = (search, rupee);
        if (!search)
        {
            launcherSession = 0;
            TouchHost();
        }
        PublishLauncherState();
    }

    private void PublishLauncherState()
    {
        // Height: bit 0 turns Rupee on, bit 1 asks the host to hold Search's warm-up until "launcher-warm".
        if (launcherState is { } state)
            Post(new(0, "launcher-state", Width: state.Search ? 1 : 0, Height: (state.Rupee ? 1 : 0) | (holdWarmUp ? 2 : 0)));
    }

    private bool holdWarmUp;

    /// <summary>Holds Search's warm-up, such as while a game was running when Midna started. Search still opens on demand.</summary>
    internal void HoldWarmUp() => holdWarmUp = true;

    internal void ReleaseWarmUp()
    {
        if (!holdWarmUp) return;
        holdWarmUp = false;
        Post(new(0, "launcher-warm"));
    }

    private bool Post(FilePreviewMessage message) => host?.Outgoing.Writer.TryWrite(message) == true;
    private bool HostIdle => displayed == 0 && launcherSession == 0 && widgetMaterials.Count == 0;

    private void TouchHost()
    {
        idle?.Stop();
        if (host is not null && HostIdle) idle?.Start();
    }

    private void StopHost()
    {
        idle?.Stop();
        if (host is not { } current) return;
        host = null;
        current.Stop.Cancel();
    }

    internal void ReplyToLauncher(FilePreviewMessage message) => Post(message);

    internal bool Show(FilePreviewMessage preview, Action openFile, Action closePreview)
    {
        if (!Connected) return false;
        displayed = preview.Id;
        open = openFile;
        close = closePreview;
        TouchHost();
        Send(preview);
        return true;
    }

    internal void Send(FilePreviewMessage message)
    {
        if (Connected && displayed == message.Id) Post(message);
    }

    internal void Hide(long id)
    {
        Send(new(id, "hide"));
        if (displayed != id) return;
        displayed = 0;
        open = close = null;
        TouchHost();
    }

    internal WidgetMaterial? AttachWidget(nint widget, Action<bool> useMaterial)
    {
        if (!EnsureHost() || !Connected) return null;
        long id = --nextMaterial;
        widgetMaterials.Add(id, useMaterial);
        TouchHost();
        return new WidgetMaterial(this, id, widget);
    }

    internal void SetWidgetOpacity(int opacity)
    {
        widgetOpacity = opacity;
        if (Connected && widgetMaterials.Count > 0) Post(new(0, "widget-tint", Opacity: opacity));
    }

    internal sealed class WidgetMaterial(FilePreviewConnection owner, long id, nint widget) : IDisposable
    {
        private (Native.Rect Bounds, int Radius)? last;
        internal bool IsAttached => owner.widgetMaterials.ContainsKey(id);

        internal void Move(Native.Rect bounds, int radius, bool restoreDepth = false)
        {
            if (!IsAttached || !owner.Connected || !restoreDepth && last == (bounds, radius)) return;
            last = (bounds, radius);
            owner.Post(new(id, "widget", bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                AnchorWindow: widget.ToInt64(), Radius: radius, Opacity: owner.widgetOpacity));
        }

        public void Dispose()
        {
            if (!owner.widgetMaterials.Remove(id)) return;
            if (owner.Connected) owner.Post(new(id, "hide-widget"));
            owner.TouchHost();
        }
    }

    private async Task Connect(Host current)
    {
        var cancellation = current.Stop.Token;
        string name = "Midna.FilePreview." + Guid.NewGuid().ToString("N");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--file-preview-host");
            start.ArgumentList.Add(name);
            using var worker = Process.Start(start);
            if (worker is null) return;
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            startup.CancelAfter(TimeSpan.FromSeconds(8));
            await pipe.WaitForConnectionAsync(startup.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            if (await reader.ReadLineAsync(startup.Token).ConfigureAwait(false) != "ready") return;
            current.Connected = true;
            var write = Write(current.Outgoing.Reader, writer, exchange.Token);
            var read = Read(current, reader, exchange.Token);
            await Task.WhenAny(write, read).ConfigureAwait(false);
            exchange.Cancel();
            await Task.WhenAll(write, read).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException or JsonException) { }
        finally
        {
            current.Connected = false;
            current.Finished = true;
            current.Outgoing.Writer.TryComplete();
            _ = dispatcher.BeginInvoke(() =>
            {
                current.Stop.Dispose();
                if (host != current) return;
                host = null;
                retryAt = Environment.TickCount64 + 5000;
                launcherSession = 0;
                foreach (var material in widgetMaterials.Values) material(false);
                widgetMaterials.Clear();
                close?.Invoke();
                displayed = 0;
                open = close = null;
                TouchHost();
            });
        }
    }

    private static async Task Write(ChannelReader<FilePreviewMessage> outgoing, StreamWriter writer, CancellationToken cancellation)
    {
        await foreach (var message in outgoing.ReadAllAsync(cancellation).ConfigureAwait(false))
            await writer.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), cancellation).ConfigureAwait(false);
    }

    private async Task Read(Host current, StreamReader reader, CancellationToken cancellation)
    {
        while (await reader.ReadLineAsync(cancellation).ConfigureAwait(false) is { } line)
        {
            if (JsonSerializer.Deserialize<FilePreviewMessage>(line) is not { } message) continue;
            _ = dispatcher.BeginInvoke(() =>
            {
                if (host != current) return;
                if (message.Command is "widget-live" or "widget-fallback")
                {
                    if (widgetMaterials.TryGetValue(message.Id, out var material)) material(message.Command == "widget-live");
                    return;
                }
                if (message.Command.StartsWith("search-", StringComparison.Ordinal))
                {
                    if (message.Command == "search-begin") launcherSession = message.Id;
                    if (message.Command == "search-end" && launcherSession == message.Id) launcherSession = 0;
                    TouchHost();
                    LauncherMessage?.Invoke(message);
                    return;
                }
                if (displayed != message.Id) return;
                if (message.Command == "open") open?.Invoke();
                else if (message.Command == "close") close?.Invoke();
            });
        }
    }

    public void Dispose()
    {
        disposed = true;
        displayed = 0;
        open = close = null;
        widgetMaterials.Clear();
        StopHost();
        if (Current == this) Current = null;
    }
}
