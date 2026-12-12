using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Midna;

/// <summary>Positions the WinUI backdrop independently of the layered, hit-testable dock.</summary>
internal sealed class DockMaterial(Window dock, FrameworkElement plate, string settingsFile, Action repaint, bool enabled) : IDisposable
{
    private const int PlaceMessage = 0x8000 + 41;
    private const int TintMessage = 0x8000 + 42;
    private readonly CancellationTokenSource lifetime = new();
    private Process? process;
    private nint window;
    private Native.Rect? last;
    private bool attempted, disposed;
    private int opacity = 100;
    private long retryPlacement;

    internal bool Active => last.HasValue;

    internal void SetOpacity(int value)
    {
        opacity = value;
        if (window != 0) Native.PostMessage(window, TintMessage, value, 0);
    }

    internal void Sync()
    {
        if (!enabled || disposed) return;
        if (!dock.IsVisible || SystemParameters.HighContrast || PopupDismissal.ElementBounds(plate) is not { Width: > 0, Height: > 0 } bounds)
        {
            Hide();
            return;
        }
        if (!attempted) Start();
        if (window == 0 || last == bounds || Environment.TickCount64 < retryPlacement) return;
        if (bounds.Left is < short.MinValue or > short.MaxValue || bounds.Top is < short.MinValue or > short.MaxValue ||
            bounds.Width > ushort.MaxValue || bounds.Height > ushort.MaxValue) { Hide(); return; }
        bool newSurface = last is null;
        // Geometry must reach the Acrylic window before this dock layout can be rendered.
        const uint abortIfHung = 2;
        if (Native.SendMessageTimeout(window, PlaceMessage, Pair(bounds.Left, bounds.Top), Pair(bounds.Width, bounds.Height),
                abortIfHung, 12, out nint placed) != 0 && placed != 0)
        {
            last = bounds;
            if (newSurface) repaint();
            return;
        }
        retryPlacement = Environment.TickCount64 + 125;
        Native.PostMessage(window, PlaceMessage, 0, 0);
        last = null;
        if (!newSurface) repaint();
    }

    private void Start()
    {
        attempted = true;
        var executable = Path.Combine(Path.GetDirectoryName(settingsFile)!, "Settings", "Midna.Settings.exe");
        if (!File.Exists(executable)) return;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--dock-material");
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(Native.Handle(dock).ToInt64().ToString(CultureInfo.InvariantCulture));
        try { process = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception) { return; }
        if (process is null) return;
        int processId = process.Id;
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => dock.Dispatcher.BeginInvoke(() =>
        {
            window = 0;
            Hide();
        });
        _ = FindBackdrop(processId, lifetime.Token);
    }

    private async Task FindBackdrop(int processId, CancellationToken cancellation)
    {
        try
        {
            for (int attempt = 0; attempt < 45; attempt++)
            {
                await Task.Delay(125, cancellation).ConfigureAwait(false);
                nint found = 0;
                Native.EnumWindows((candidate, _) =>
                {
                    Native.GetWindowThreadProcessId(candidate, out uint owner);
                    if (owner != processId || Native.Title(candidate) != "Midna dock Acrylic") return true;
                    found = candidate;
                    return false;
                }, 0);
                if (found == 0) continue;
                _ = dock.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (disposed || !Native.IsWindow(found)) return;
                    window = found;
                    Native.PostMessage(window, TintMessage, opacity, 0);
                    Sync();
                }));
                return;
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Hide()
    {
        if (last is null) return;
        if (window != 0) Native.PostMessage(window, PlaceMessage, 0, 0);
        last = null;
        repaint();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        if (window != 0)
        {
            Native.PostMessage(window, Native.WmClose, 0, 0);
        }
        process?.Dispose();
    }

    private static nint Pair(int low, int high) => (nint)((uint)(ushort)low | ((uint)(ushort)high << 16));
}
