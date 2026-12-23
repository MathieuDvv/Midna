using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Midna;

/// <summary>Turns a heart on the left side of the CHERRY keyboard once nobody has typed for a while.</summary>
internal sealed class KeyboardHeart : IDisposable
{
    private const int IdleDelay = 10_000, FrameInterval = 80, TurnTime = 3200;
    // In key widths from the left edge and rows from the number row. The 4 key falls in the notch between the two lobes.
    private const double CenterX = 4.5, CenterY = 1.55, HalfWidth = 2.45, HalfHeight = 1.95;
    private static readonly byte[] Front = [255, 0, 40], Back = [150, 0, 70];
    // Each row's first key center, then its USB usages. Positions are physical, so they fit every layout.
    // The bottom row is left out because the space bar would light as one wide block.
    private static readonly (double Left, int[] Usages)[] Rows =
    [
        (1.5, [0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24]),
        (2.0, [0x14, 0x1A, 0x08, 0x15, 0x17, 0x1C]),
        (2.25, [0x04, 0x16, 0x07, 0x09, 0x0A, 0x0B]),
        (1.75, [0x64, 0x1D, 0x1B, 0x06, 0x19, 0x05])
    ];

    private readonly KeyboardLights lights;
    private readonly Timer timer;
    private readonly object gate = new();
    private long lastKey = Environment.TickCount64;
    private bool shown, paused, disposed;

    internal KeyboardHeart(KeyboardLights lights)
    {
        this.lights = lights;
        timer = new Timer(_ => Turn(), null, IdleDelay, FrameInterval);
    }

    internal bool Paused
    {
        set
        {
            lock (gate)
            {
                if (paused == value) return;
                paused = value;
                Restart();
            }
        }
    }

    /// <summary>Called by the keyboard hook for every key.</summary>
    internal void HandleKey()
    {
        lock (gate) Restart();
    }

    private void Restart()
    {
        if (disposed) return;
        lastKey = Environment.TickCount64;
        timer.Change(paused ? Timeout.Infinite : IdleDelay, FrameInterval);
        if (!shown) return;
        shown = false;
        lights.ShowHeart(null);
    }

    private void Turn()
    {
        lock (gate)
        {
            // A tick can already be waiting here when a key is pressed. Timers may also fire a few milliseconds early.
            long idle = Environment.TickCount64 - lastKey;
            if (disposed || paused || idle < IdleDelay - 50) return;
            shown = true;
            lights.ShowHeart(Colors((idle - IdleDelay) / (double)TurnTime));
        }
    }

    /// <summary>The heart after this many turns, seen from the front: it narrows to an edge, then shows its darker back.</summary>
    internal static Dictionary<int, byte[]> Colors(double turns)
    {
        double facing = Math.Cos(turns * 2 * Math.PI), width = HalfWidth * Math.Max(Math.Abs(facing), 0.2);
        var color = facing >= 0 ? Front : Back;
        var colors = new Dictionary<int, byte[]>();
        for (int row = 0; row < Rows.Length; row++)
            for (int key = 0; key < Rows[row].Usages.Length; key++)
            {
                double covered = Covered(Rows[row].Left + key, row, width);
                if (covered == 0) continue;
                colors[Rows[row].Usages[key]] = [.. color.Select((value, channel) =>
                    (byte)Math.Round(KeyboardLights.Background[channel] + (value - KeyboardLights.Background[channel]) * covered))];
            }
        return colors;
    }

    // How much of a key the heart covers, from 0 to 1, which keeps the turn smooth on so few keys.
    private static double Covered(double centerX, double centerY, double width)
    {
        const int Samples = 6;
        int inside = 0;
        for (int row = 0; row < Samples; row++)
            for (int column = 0; column < Samples; column++)
            {
                double x = (centerX + (column + 0.5) / Samples - 0.5 - CenterX) / width * 1.15;
                double y = (CenterY - (centerY + (row + 0.5) / Samples - 0.5)) / HalfHeight * 1.12 + 0.1;
                double ring = x * x + y * y - 1;
                // The notch is cut deeper than in a real heart, or it would vanish between two keys.
                bool notch = y > 0.5 && Math.Abs(x) < (y - 0.5) * 0.9;
                if (!notch && ring * ring * ring - x * x * y * y * y <= 0) inside++;
            }
        // Barely covered keys stay white and mostly covered ones turn fully red, for a crisper outline.
        return Math.Clamp((inside / (double)(Samples * Samples) - 0.25) / 0.55, 0, 1);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        timer.Dispose();
        lights.ShowHeart(null);
    }
}
