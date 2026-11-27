using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Midna;

/// <summary>Hands rendered file content to the separately hosted WinUI window without taking Explorer focus.</summary>
internal sealed class FilePreviewConnection : IDisposable
{
    internal static FilePreviewConnection? Current { get; private set; }
    private readonly Dispatcher dispatcher;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<FilePreviewMessage> outgoing = Channel.CreateUnbounded<FilePreviewMessage>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<long, Action<bool>> widgetMaterials = [];
    private long nextMaterial;
    private int widgetOpacity = 100;
    private volatile bool connected;
    private volatile bool canLaunch;
    private (bool Search, bool Rupee)? launcherState;
    private long displayed;
    private Action? open, close;
    internal Action<FilePreviewMessage>? LauncherMessage { get; set; }
    internal bool LauncherEnabled => launcherState?.Search == true;

    internal FilePreviewConnection(Dispatcher dispatcher, string directory)
    {
        this.dispatcher = dispatcher;
        Current = this;
        var executable = Path.Combine(directory, "Settings", "Midna.Settings.exe");
        if (File.Exists(executable))
        {
            canLaunch = true;
            _ = Connect(executable, lifetime.Token);
        }
    }

    internal bool ToggleLauncher(int x, int y) =>
        launcherState?.Search == true && canLaunch && outgoing.Writer.TryWrite(new(0, "launcher", x, y,
            AnchorWindow: Native.GetForegroundWindow().ToInt64(), Width: Environment.ProcessId));

    internal void ConfigureLauncher(bool search, bool rupee)
    {
        if (launcherState == (search, rupee)) return;
        launcherState = (search, rupee);
        outgoing.Writer.TryWrite(new(0, "launcher-state", Width: search ? 1 : 0, Height: rupee ? 1 : 0));
    }

    internal void ReplyToLauncher(FilePreviewMessage message) => outgoing.Writer.TryWrite(message);

    internal bool Show(FilePreviewMessage preview, Action openFile, Action closePreview)
    {
        if (!connected) return false;
        displayed = preview.Id;
        open = openFile;
        close = closePreview;
        Send(preview);
        return true;
    }

    internal void Send(FilePreviewMessage message)
    {
        if (connected && displayed == message.Id) outgoing.Writer.TryWrite(message);
    }

    internal void Hide(long id)
    {
        Send(new(id, "hide"));
        if (displayed != id) return;
        displayed = 0;
        open = close = null;
    }

    internal WidgetMaterial? AttachWidget(nint widget, Action<bool> useMaterial)
    {
        if (!connected) return null;
        long id = --nextMaterial;
        widgetMaterials.Add(id, useMaterial);
        return new WidgetMaterial(this, id, widget);
    }

    internal void SetWidgetOpacity(int opacity)
    {
        widgetOpacity = opacity;
        if (connected && widgetMaterials.Count > 0) outgoing.Writer.TryWrite(new(0, "widget-tint", Opacity: opacity));
    }

    internal sealed class WidgetMaterial(FilePreviewConnection owner, long id, nint widget) : IDisposable
    {
        private (Native.Rect Bounds, int Radius)? last;

        internal void Move(Native.Rect bounds, int radius, bool restoreDepth = false)
        {
            if (!owner.connected || !restoreDepth && last == (bounds, radius)) return;
            last = (bounds, radius);
            owner.outgoing.Writer.TryWrite(new(id, "widget", bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                AnchorWindow: widget.ToInt64(), Radius: radius, Opacity: owner.widgetOpacity));
        }

        public void Dispose()
        {
            owner.widgetMaterials.Remove(id);
            if (owner.connected) owner.outgoing.Writer.TryWrite(new(id, "hide-widget"));
        }
    }

    private async Task Connect(string executable, CancellationToken cancellation)
    {
        string name = "Midna.FilePreview." + Guid.NewGuid().ToString("N");
        try
        {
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
            string? ready = await reader.ReadLineAsync(startup.Token).ConfigureAwait(false);
            if (ready != "ready") return;
            connected = true;
            await Task.WhenAny(Write(writer, exchange.Token), Read(reader, exchange.Token)).ConfigureAwait(false);
            exchange.Cancel();
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException) { }
        finally
        {
            canLaunch = false;
            connected = false;
            _ = dispatcher.BeginInvoke(() =>
            {
                foreach (var material in widgetMaterials.Values) material(false);
                widgetMaterials.Clear();
                close?.Invoke();
            });
        }
    }

    private async Task Write(StreamWriter writer, CancellationToken cancellation)
    {
        await foreach (var message in outgoing.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
            await writer.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), cancellation).ConfigureAwait(false);
    }

    private async Task Read(StreamReader reader, CancellationToken cancellation)
    {
        while (await reader.ReadLineAsync(cancellation).ConfigureAwait(false) is { } line)
        {
            if (JsonSerializer.Deserialize<FilePreviewMessage>(line) is not { } message) continue;
            _ = dispatcher.BeginInvoke(() =>
            {
                if (message.Command is "widget-live" or "widget-fallback")
                {
                    if (widgetMaterials.TryGetValue(message.Id, out var material)) material(message.Command == "widget-live");
                    return;
                }
                if (message.Command.StartsWith("search-", StringComparison.Ordinal))
                {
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
        displayed = 0;
        open = close = null;
        widgetMaterials.Clear();
        lifetime.Cancel();
        lifetime.Dispose();
        if (Current == this) Current = null;
    }
}
