using System;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Windows.Controls;
using System.Windows.Media;

namespace Midna;

[EventSource(Name = "Midna-Responsiveness")]
internal sealed class ResponsivenessTrace : EventSource
{
    internal static readonly ResponsivenessTrace Log = new();

    [NonEvent]
    internal long Begin() => IsEnabled() ? Stopwatch.GetTimestamp() : 0;

    [NonEvent]
    internal void Mark(string surface, string stage, long start)
    {
        if (start != 0 && IsEnabled())
            Timing(surface, stage, start, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    /// <summary>Time from the process starting to a stage of Midna's own start.</summary>
    [NonEvent]
    internal void Started(string stage)
    {
        if (!IsEnabled()) return;
        using var process = Process.GetCurrentProcess();
        Timing("Startup", stage, 0, (DateTime.Now - process.StartTime).TotalMilliseconds);
    }

    [Event(1, Level = EventLevel.Informational)]
    public void Timing(string surface, string stage, long request, double milliseconds) =>
        WriteEvent(1, surface, stage, request, milliseconds);

    [NonEvent]
    internal void OnMenuRender(ContextMenu menu, string surface, long start)
    {
        if (start == 0) return;
        menu.Opened += Opened;

        void Opened(object sender, System.Windows.RoutedEventArgs args)
        {
            menu.Opened -= Opened;
            menu.Closed += Closed;
            CompositionTarget.Rendering += Render;
        }

        void Render(object? sender, EventArgs args)
        {
            Detach();
            if (menu.IsOpen) Mark(surface, "FirstRender", start);
        }

        void Closed(object sender, System.Windows.RoutedEventArgs args) => Detach();

        void Detach()
        {
            CompositionTarget.Rendering -= Render;
            menu.Closed -= Closed;
        }
    }
}
