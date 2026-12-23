using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Midna;

/// <summary>Shared motion timing for Midna-owned surfaces. Every helper honors the Windows animation setting.</summary>
internal static class Motion
{
    /// <summary>Hover and press easing, within the 70–100 ms range.</summary>
    internal const int HoverMilliseconds = 90;
    /// <summary>Menus, tooltips, and small panels, within the 100–140 ms range.</summary>
    internal const int SurfaceMilliseconds = 120;
    /// <summary>Distance a surface travels from its anchor while it appears, within 4–6 DIP.</summary>
    internal const double EntranceOffset = 5;

    internal static bool Enabled => SystemParameters.ClientAreaAnimation && !Quiet;

    /// <summary>Set while a game runs, so Midna's surfaces skip their animations.</summary>
    internal static bool Quiet
    {
        get => quiet;
        set
        {
            if (quiet == value) return;
            quiet = value;
            QuietChanged?.Invoke();
        }
    }
    private static bool quiet;

    internal static event Action? QuietChanged;

    internal static Duration Length(int milliseconds) => TimeSpan.FromMilliseconds(Enabled ? milliseconds : 0);

    internal static readonly IEasingFunction EaseOut = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });

    private static IEasingFunction Frozen(CubicEase ease) { ease.Freeze(); return ease; }

    /// <summary>
    /// Fades an already placed and sized surface in, travelling a few DIP from its anchor.
    /// The surface accepts input from the first frame; only its visuals move.
    /// </summary>
    /// <param name="fromAbove">True when the anchor sits above the surface, so the surface drops down into place.</param>
    internal static void Enter(UIElement surface, bool fromAbove)
    {
        surface.BeginAnimation(UIElement.OpacityProperty, null);
        if (!Enabled) return;
        var duration = TimeSpan.FromMilliseconds(SurfaceMilliseconds);
        surface.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop });
        var shift = surface.RenderTransform as TranslateTransform;
        if (shift is null || shift.IsFrozen)
        {
            if (surface.RenderTransform is not null && surface.RenderTransform != Transform.Identity) return;
            surface.RenderTransform = shift = new TranslateTransform();
        }
        shift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(fromAbove ? -EntranceOffset : EntranceOffset, 0, duration) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>Gives a popup the shared entrance each time it opens.</summary>
    internal static void EnterOnOpen(Popup popup, UIElement surface, Func<bool> fromAbove) =>
        popup.Opened += (_, _) => Enter(surface, fromAbove());


    /// <summary>
    /// The rate for motion that repeats for as long as it is on screen. It divides the display's refresh evenly, so slow
    /// loops stay regular without redrawing their window on every refresh of a fast display.
    /// </summary>
    internal static int LoopFrameRate => EvenRate(50);

    /// <summary>The same for level bars a few pixels tall. They run for as long as music plays, and each frame redraws the whole dock.</summary>
    internal static int LevelFrameRate => EvenRate(24);

    private static int EvenRate(double wanted)
    {
        nint screen = GetDC(0);
        int refresh = screen == 0 ? 60 : GetDeviceCaps(screen, 116); // VREFRESH
        if (screen != 0) _ = ReleaseDC(0, screen);
        if (refresh < 24) refresh = 60; // 0 and 1 stand for the display's default rate.
        return Math.Max(1, refresh / Math.Max(1, (int)Math.Round(refresh / wanted)));
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint context);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint context, int index);
}

/// <summary>
/// Drives motion WPF cannot animate itself, such as window positions and DWM thumbnails, once per displayed frame.
/// A slow frame delays the motion instead of making it skip ahead.
/// </summary>
internal sealed class FrameMotion
{
    private const double LongestStep = 1000 / 30.0;
    private readonly DispatcherTimer overdue = new(DispatcherPriority.Normal);
    private Action<double>? step;
    private Action? finished;
    private TimeSpan? last;
    private double elapsed, length;

    internal FrameMotion() => overdue.Tick += (_, _) => Finish();

    internal bool Running => step is not null;

    /// <summary>Calls <paramref name="step"/> with the elapsed milliseconds until <paramref name="milliseconds"/> have passed.</summary>
    internal void Start(double milliseconds, Action<double> step, Action? finished = null)
    {
        Stop();
        this.step = step;
        this.finished = finished;
        length = milliseconds;
        elapsed = 0;
        last = null;
        FrameClock.Tick += Render;
        // Frames stop while the display is off or the session is disconnected; the motion still has to end.
        overdue.Interval = TimeSpan.FromMilliseconds(milliseconds * 2 + 250);
        overdue.Start();
    }

    internal void Stop()
    {
        if (step is null) return;
        FrameClock.Tick -= Render;
        overdue.Stop();
        step = null;
        finished = null;
    }

    private void Render(TimeSpan now)
    {
        if (last is { } previous) elapsed += Math.Clamp((now - previous).TotalMilliseconds, 0, LongestStep);
        last = now;
        if (elapsed >= length) Finish();
        else step?.Invoke(elapsed);
    }

    private void Finish()
    {
        var (final, complete) = (step, finished);
        double end = length;
        Stop();
        final?.Invoke(end);
        complete?.Invoke();
    }
}

/// <summary>
/// Ticks on the UI thread once for each frame the desktop shows. WPF's own Rendering event drops to about 60 a second
/// while nothing inside a window changes, which is exactly the case when only the window itself moves.
/// </summary>
internal static class FrameClock
{
    private static readonly object Gate = new();
    private static Action<TimeSpan>? tick;
    private static bool running;
    private static int queued;

    /// <summary>Subscribe and unsubscribe on the UI thread. The clock runs only while someone listens.</summary>
    internal static event Action<TimeSpan> Tick
    {
        add
        {
            lock (Gate)
            {
                tick += value;
                if (running) return;
                running = true;
            }
            var dispatcher = Dispatcher.CurrentDispatcher;
            new Thread(() => Run(dispatcher)) { IsBackground = true, Name = "Midna frames", Priority = ThreadPriority.AboveNormal }.Start();
        }
        remove { lock (Gate) tick -= value; }
    }

    private static void Run(Dispatcher dispatcher)
    {
        int idle = 0;
        while (!dispatcher.HasShutdownStarted)
        {
            long before = Stopwatch.GetTimestamp();
            // Without a compositor frame to wait for (display off, session switching) this returns at once.
            if (DwmFlush() != 0 || Stopwatch.GetElapsedTime(before).TotalMilliseconds < .5) Thread.Sleep(5);
            lock (Gate)
            {
                // Outlast short breaks, so motions that follow each other share one thread.
                idle = tick is null ? idle + 1 : 0;
                if (idle > 30) { running = false; return; }
            }
            if (idle > 0 || Interlocked.Exchange(ref queued, 1) == 1) continue;
            var now = TimeSpan.FromSeconds(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
            dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                Volatile.Write(ref queued, 0);
                tick?.Invoke(now);
            });
        }
        lock (Gate) running = false;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}

/// <summary>Runs repeating motion only while its element can be seen and Midna's animations are on.</summary>
internal sealed class MotionLoop
{
    private readonly FrameworkElement owner;
    private readonly Action start, stop;
    private bool wanted, running;

    internal MotionLoop(FrameworkElement owner, Action start, Action stop)
    {
        this.owner = owner;
        this.start = start;
        this.stop = stop;
        owner.IsVisibleChanged += (_, _) =>
        {
            // Listening only while visible lets short-lived panels be collected.
            Motion.QuietChanged -= Update;
            if (owner.IsVisible) Motion.QuietChanged += Update;
            Update();
        };
    }

    internal bool Wanted
    {
        set { wanted = value; Update(); }
    }

    /// <summary>Starts over, for when the motion's distance or colors changed.</summary>
    internal void Restart()
    {
        if (running) { running = false; stop(); }
        Update();
    }

    private void Update()
    {
        bool run = wanted && owner.IsVisible && Motion.Enabled;
        if (run == running) return;
        running = run;
        if (run) start();
        else stop();
    }
}
