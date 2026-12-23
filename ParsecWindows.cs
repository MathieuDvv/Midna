using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Midna;

internal sealed class ParsecWindows(Preferences preferences, Action save) : IDisposable
{
    private const int Caption = 0x00C00000;
    private const int Border = 0x00800000;
    private const int ResizeFrame = 0x00040000;
    private const int ManagedStyle = Caption | ResizeFrame;
    private const int DwmBorderColor = 34;
    private const int NoDwmBorder = unchecked((int)0xFFFFFFFE);
    private const uint KeepPositionAndSize = 0x0001 | 0x0002 | 0x0010;
    private static readonly Native.Point[] CornerDirections = [new(-1, -1), new(1, -1), new(-1, 1), new(1, 1)];
    private readonly Dictionary<nint, WindowState> states = [];
    internal bool HasFrames => states.Count > 0;
    private ParsecMoveHandle? moveHandle;
    private ParsecWindowDrag? drag;
    private bool disposed;

    private sealed class WindowState(uint process, uint thread, int originalStyle, bool topmost, int? border, bool hasRegion, bool viewer)
    {
        /// <summary>A Midna capture card viewer with a full client area and a freely resizable window.</summary>
        internal bool Viewer { get; } = viewer;
        internal uint Process { get; } = process;
        internal uint Thread { get; } = thread;
        internal int OriginalStyle { get; } = originalStyle;
        internal bool OriginalTopmost { get; } = topmost;
        internal int? OriginalBorder { get; } = border;
        internal bool OriginalRegion { get; } = hasRegion;
        internal bool SetTopmost { get; set; }
        internal BitmapSource? Preview { get; set; }
        internal Task<BitmapSource?>? Capture { get; set; }
        internal bool CaptureAttempted { get; set; }
        internal bool WasMinimized { get; set; }
        internal ParsecOutline? Outline { get; set; }
        internal ParsecResizeCorner[] Corners { get; set; } = [];
        internal (int Width, int Height, int Radius) Region { get; set; }
        /// <summary>When Midna last put the window somewhere itself; its own placement is not the user's choice.</summary>
        internal long SettledAfter { get; set; } = Environment.TickCount64 + PlacementSettle;
        internal Native.Rect Placed { get; set; }
        /// <summary>The saved bounds the window is being held to while the app finishes placing it itself.</summary>
        internal Native.Rect? Target { get; set; }
        internal long PlacedAt { get; set; }
        internal bool PlacementDirty { get; set; }
    }

    // A stream window places itself more than once while it opens: wait for that before remembering where a window is.
    private const long PlacementSettle = 4000;
    private const long PlacementQuiet = 1500;

    private bool Locked => preferences.ParsecLockedWidth is >= 320 and <= 16384 &&
        preferences.ParsecLockedHeight is >= 200 and <= 16384;

    internal void Update(IReadOnlyList<DesktopWindow> windows)
    {
        if (disposed) return;
        if (drag?.Resizing == true && states.TryGetValue(drag.Target, out var resized) && LockedFor(resized)) drag.Stop();
        foreach (nint handle in states.Keys.Where(handle => !IsSameWindow(handle, states[handle])).ToArray())
        {
            states[handle].Outline?.Close();
            foreach (var corner in states[handle].Corners) corner.Close();
            states.Remove(handle);
        }

        foreach (var window in windows.Where(window => window.AppKey is ParsecApp.Key or StreamViewer.Key))
        {
            nint handle = window.Handle;
            bool viewer = window.AppKey == StreamViewer.Key;
            if (!viewer && Native.Class(handle) != "MTY_Window") continue;
            if (Native.IsIconic(handle))
            {
                if (states.TryGetValue(handle, out var minimized)) minimized.WasMinimized = true;
                continue;
            }
            if (!states.TryGetValue(handle, out var state))
            {
                uint thread = Native.GetWindowThreadProcessId(handle, out uint process);
                if (thread == 0) continue;
                state = new(process, thread, Native.StandardWindowStyle(handle), IsTopmost(handle),
                    Color(handle, DwmBorderColor), Native.HasWindowRegion(handle), viewer);
                states.Add(handle, state);
                SetColor(handle, DwmBorderColor, NoDwmBorder);
                RestorePlacement(handle, state);
            }
            if (Native.IsZoomed(handle) || viewer && CaptureWindowControl.IsFullscreen(handle)) continue;
            ApplyFrame(handle, state);
            if (state.Capture is null && (!state.CaptureAttempted || state.WasMinimized))
            {
                state.WasMinimized = false;
                _ = Capture(handle, state);
            }
        }
    }

    internal void FollowFrames(Native.Point? pointer)
    {
        nint target = 0, targetAnchor = 0;
        Native.Rect targetBounds = default;
        foreach (var (handle, state) in states)
        {
            if (IsDragging(handle)) continue; // The drag owns the frame until the pointer is released.
            bool fullscreen = state.Viewer && CaptureWindowControl.IsFullscreen(handle);
            if (!IsSameWindow(handle, state) || !Native.IsWindowVisible(handle) || Native.IsIconic(handle) ||
                Native.IsCloaked(handle) || !fullscreen && Native.IsZoomed(handle) || !Native.GetWindowRect(handle, out var area) ||
                area.Width < 40 || area.Height < 40)
            {
                if (state.Outline is { IsVisible: true } outline) outline.Hide();
                HideCorners(state);
                continue;
            }
            if (fullscreen) HideCorners(state);
            else TrackPlacement(handle, state, area);
            double scale = Math.Max(1, Native.GetDpiForWindow(handle)) / 96.0;
            nint anchor = fullscreen ? handle : FollowChrome(handle, state, area, scale);
            if (pointer is { } cursor && ParsecMoveHandle.CanReveal(handle, area, cursor, scale, moveHandle))
            {
                target = handle;
                targetAnchor = anchor;
                targetBounds = area;
            }
        }
        if (drag?.Active == true) return;
        if (target != 0)
            (moveHandle ??= new ParsecMoveHandle(BeginDrag, ToggleAlwaysOnTop, Minimize, CloseWindow, ToggleFullscreen))
                .Follow(target, targetAnchor, targetBounds, preferences.ParsecAlwaysOnTop, states[target].Viewer);
        else moveHandle?.Dismiss();
    }

    /// <summary>
    /// The saved bounds for a stream window, so it opens there instead of in the middle of the screen.
    /// Only bounds that are still on a connected display are offered.
    /// </summary>
    internal Native.Rect? SavedBounds(nint handle)
    {
        bool viewer = states.TryGetValue(handle, out var state) ? state.Viewer : StreamViewer.IsViewer(handle);
        string title = Native.Title(handle).Trim();
        var saved = preferences.StreamPlacements.GetValueOrDefault(PlacementKey(viewer, title)) ??
            preferences.StreamPlacements.GetValueOrDefault(PlacementKey(viewer, ""));
        if (saved is null) return null;
        var bounds = new Native.Rect(saved.Left, saved.Top, saved.Left + saved.Width, saved.Top + saved.Height);
        return Native.MonitorFromPoint(new Native.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2), 0) == 0 ? null : bounds;
    }

    internal bool IsDragging(nint handle) => handle != 0 && drag?.Target == handle;

    private void RestorePlacement(nint handle, WindowState state)
    {
        state.SettledAfter = Environment.TickCount64 + PlacementSettle;
        state.PlacementDirty = false;
        state.Target = SavedBounds(handle);
        if (state.Target is not { } bounds || state.Viewer && CaptureWindowControl.IsFullscreen(handle)) return;
        Native.SetWindowPos(handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, KeepSize(state) | 0x0004 | 0x0010 | 0x0200);
    }

    // A Parsec window locked to its stream resolution keeps that size; only its position is restored.
    private uint KeepSize(WindowState state) => LockedFor(state) ? 0x0001u : 0;

    /// <summary>Saves where the user leaves a stream window once it has stayed put, so it reopens there after a restart.</summary>
    private void TrackPlacement(nint handle, WindowState state, Native.Rect area)
    {
        long now = Environment.TickCount64;
        if (state.Target is { } target)
        {
            // The app may still be placing its new window: keep it on the saved bounds.
            if (now >= state.SettledAfter) state.Target = null;
            else if (LockedFor(state) ? area.Left != target.Left || area.Top != target.Top : area != target)
            {
                Native.SetWindowPos(handle, 0, target.Left, target.Top, target.Width, target.Height, KeepSize(state) | 0x0004 | 0x0010 | 0x0200);
                return;
            }
        }
        if (area != state.Placed)
        {
            state.Placed = area;
            state.PlacedAt = now;
            state.PlacementDirty = true;
            return;
        }
        if (!state.PlacementDirty || now < state.SettledAfter || now - state.PlacedAt < PlacementQuiet) return;
        state.PlacementDirty = false;
        var placement = new StreamPlacement(area.Left, area.Top, area.Width, area.Height);
        string title = Native.Title(handle).Trim();
        bool changed = false;
        foreach (string key in new[] { PlacementKey(state.Viewer, title), PlacementKey(state.Viewer, "") }.Distinct())
        {
            if (preferences.StreamPlacements.GetValueOrDefault(key) == placement) continue;
            preferences.StreamPlacements[key] = placement;
            changed = true;
        }
        if (preferences.StreamPlacements.Count > 64)
            foreach (string key in preferences.StreamPlacements.Keys.Where(key => !key.EndsWith(':')).Take(16).ToArray())
                preferences.StreamPlacements.Remove(key);
        if (changed) save();
    }

    // "parsec:" alone is the last place any Parsec stream was left, used for computers without a saved place yet.
    private static string PlacementKey(bool viewer, string title) => (viewer ? "capture:" : "parsec:") + title;

    internal void HideControls()
    {
        drag?.Stop();
        moveHandle?.Dismiss();
        foreach (var state in states.Values) HideCorners(state);
    }

    private bool LockedFor(WindowState state) => !state.Viewer && Locked;

    private bool BeginDrag(nint target, Native.Point pointer, Native.Point? direction)
    {
        if (!states.TryGetValue(target, out var state) || (direction is not null && LockedFor(state)) ||
            !IsSameWindow(target, state) || state.Viewer && CaptureWindowControl.IsFullscreen(target) ||
            !(drag ??= new ParsecWindowDrag(FollowDraggedWindow)).Begin(target, pointer, direction))
            return false;
        state.Target = null;
        if (direction is null) HideCorners(state);
        return true;
    }

    private bool ToggleFullscreen(nint handle)
    {
        uint message = CaptureWindowControl.ToggleFullscreenMessage;
        if (message == 0 || !states.TryGetValue(handle, out var state) || !state.Viewer || !IsSameWindow(handle, state))
            return false;
        if (IsDragging(handle)) drag?.Stop();
        Native.Activate(handle);
        if (!Native.PostMessage(handle, (int)message, 0, 0)) return false;
        state.Target = null;
        return true;
    }

    private void FollowDraggedWindow(nint target, Native.Rect area)
    {
        if (!states.TryGetValue(target, out var state)) return;
        double scale = Math.Max(1, Native.GetDpiForWindow(target)) / 96.0;
        nint anchor = FollowChrome(target, state, area, scale, showCorners: drag?.Resizing == true);
        if (moveHandle?.IsFor(target) == true)
            moveHandle.Follow(target, anchor, area, preferences.ParsecAlwaysOnTop, state.Viewer);
    }

    private nint FollowChrome(nint target, WindowState state, Native.Rect area, double scale, bool showCorners = true)
    {
        bool topmost = IsTopmost(target);
        if (!state.Viewer)
        {
            int radius = Math.Max(2, (int)Math.Round(10 * scale));
            var region = (area.Width, area.Height, radius);
            if (!state.OriginalRegion && state.Region != region && Native.SetRoundedRegion(target, area.Width, area.Height, radius))
                state.Region = region;
            if (state.Region != default)
                (state.Outline ??= new ParsecOutline()).Follow(target, area, Math.Max(1, (int)Math.Round(scale)), topmost);
        }
        if (!showCorners) return target;
        if (LockedFor(state))
        {
            HideCorners(state);
            return target;
        }
        if (state.Corners.Length == 0)
            state.Corners = CornerDirections.Select(direction => new ParsecResizeCorner(target, direction, BeginDrag)).ToArray();
        nint anchor = target;
        foreach (var corner in state.Corners) anchor = corner.Follow(anchor, area, scale, topmost);
        return anchor;
    }

    private static void HideCorners(WindowState state)
    {
        foreach (var corner in state.Corners)
            if (corner.IsVisible) corner.Hide();
    }

    private void ToggleAlwaysOnTop()
    {
        preferences.ParsecAlwaysOnTop = !preferences.ParsecAlwaysOnTop;
        save();
    }

    private void CloseWindow(nint target)
    {
        if (states.TryGetValue(target, out var state) && IsSameWindow(target, state))
            Native.PostMessage(target, Native.WmClose, 0, 0);
    }

    private sealed class ParsecOutline : Overlay
    {
        private Native.Rect previous;

        internal ParsecOutline() : base("Midna Parsec border", true)
        {
            Topmost = false;
            IsHitTestVisible = false;
            Content = new Border
            {
                BorderBrush = Theme.Brush("#484848"), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(11)
            };
            SourceInitialized += (_, _) => Native.IgnoreMouse(Native.Handle(this));
        }

        internal void Follow(nint target, Native.Rect bounds, int edge, bool topmost)
        {
            var area = new Native.Rect(bounds.Left - edge, bounds.Top - edge, bounds.Right + edge, bounds.Bottom + edge);
            bool pinChanged = Topmost != topmost;
            if (pinChanged) Topmost = topmost;
            nint handle = new WindowInteropHelper(this).EnsureHandle();
            if (IsVisible && !pinChanged && area == previous && Native.GetWindow(target, 2) == handle) return;
            previous = area;
            PlaceBehind();
            if (!IsVisible)
            {
                Show();
                PlaceBehind();
            }

            void PlaceBehind() => Native.SetWindowPos(handle, target, area.Left, area.Top, area.Width, area.Height, 0x0010);
        }
    }

    internal BitmapSource? Preview(nint handle) => states.GetValueOrDefault(handle)?.Preview;

    internal async void Minimize(nint handle)
    {
        uint thread = Native.GetWindowThreadProcessId(handle, out uint process);
        if (disposed || thread == 0 || Native.IsIconic(handle)) return;
        if (states.TryGetValue(handle, out var state) && IsSameWindow(handle, state)) await Capture(handle, state);
        if (!disposed && Native.GetWindowThreadProcessId(handle, out uint current) == thread &&
            current == process && !Native.IsIconic(handle))
            Native.ShowWindowAsync(handle, 6);
    }

    internal IReadOnlyList<MenuEntry> Menu(DesktopWindow? window)
    {
        var commands = new List<MenuEntry>
        {
            new("Stream settings", window is null ? null : () => OpenStreamSettings(window.Handle),
                Enabled: window is not null, Glyph: "\uE713", Shortcut: "Ctrl+Shift+M")
        };
        if (ConfigFile() is { } config)
            commands.Add(new("Advanced configuration…", () => DesktopApps.Launch(config), Glyph: "\uE8A5"));
        commands.Add(MenuEntry.Separator);
        commands.Add(new("Always on top", ToggleAlwaysOnTop,
            Glyph: preferences.ParsecAlwaysOnTop ? "\uE73E" : null));
        if (Locked)
            commands.Add(new($"Unlock window size ({preferences.ParsecLockedWidth} × {preferences.ParsecLockedHeight})", () =>
            {
                preferences.ParsecLockedWidth = preferences.ParsecLockedHeight = 0;
                save();
            }, Glyph: "\uE73E"));
        commands.Add(new(Locked ? "Change locked resolution…" : "Lock to stream resolution…",
            window is null ? null : () => SetResolution(window.Handle), Enabled: window is not null, Glyph: "\uE7F4"));
        if (window is not null)
        {
            commands.Add(MenuEntry.Separator);
            commands.Add(new("Move window", () => Move(window.Handle), Glyph: "\uE7C2"));
            if (!Locked) commands.Add(new("Resize window…", () => SetResolution(window.Handle, lockSize: false), Glyph: "\uE740"));
            commands.Add(new("Minimize", () => Minimize(window.Handle), Glyph: "\uE921"));
            commands.Add(new("Close window", () => Native.PostMessage(window.Handle, Native.WmClose, 0, 0), Glyph: "\uE711"));
        }
        commands.Add(new("Quit Parsec", async () =>
        {
            if (!await Tray.QuitParsec() && !disposed)
                MessageBox.Show("Midna could not run Parsec’s Quit command.", "Quit Parsec", MessageBoxButton.OK, MessageBoxImage.Information);
        }, Glyph: "\uE7E8"));
        return commands;
    }

    /// <summary>The menu bar app menu for a capture card viewer.</summary>
    internal IReadOnlyList<MenuEntry> ViewerMenu(DesktopWindow window, Action? rename)
    {
        var features = CaptureWindowControl.Graphics(window.Handle);
        var graphics = new List<string>();
        if (features.HasFlag(CaptureRenderFeatures.Fsr)) graphics.Add("FSR 1");
        if (features.HasFlag(CaptureRenderFeatures.FrameGeneration)) graphics.Add("Frame generation");
        if (features.HasFlag(CaptureRenderFeatures.Reflex)) graphics.Add("Reflex");
        return
        [
            .. (graphics.Count > 0 ? new[] { new MenuEntry(string.Join(" · ", graphics), Enabled: false, Glyph: "\uE7F4"), MenuEntry.Separator } : []),
            new("Rename source…", rename, Enabled: rename is not null, Glyph: ""),
            new(CaptureWindowControl.IsFullscreen(window.Handle) ? "Exit fullscreen" : "Enter fullscreen",
                () => ToggleFullscreen(window.Handle), Glyph: "\uE740"),
            new("Always on top", ToggleAlwaysOnTop, Glyph: preferences.ParsecAlwaysOnTop ? "" : null),
            MenuEntry.Separator,
            new("Move window", () => Move(window.Handle), Glyph: ""),
            new("Resize window…", () => SetResolution(window.Handle, lockSize: false), Glyph: ""),
            new("Minimize", () => Minimize(window.Handle), Glyph: ""),
            new("Close window", () => Native.PostMessage(window.Handle, Native.WmClose, 0, 0), Glyph: "")
        ];
    }

    private static async void OpenStreamSettings(nint handle)
    {
        Native.Activate(handle);
        for (int attempt = 0; attempt < 8 && Native.IsWindow(handle); attempt++)
        {
            await Task.Delay(45);
            if (Native.GetForegroundWindow() != handle || Native.IsIconic(handle)) continue;
            Native.Shortcut(0x11, 0x10, 0x4D);
            return;
        }
    }

    private void SetResolution(nint handle, bool lockSize = true)
    {
        if (!Native.GetClientRect(handle, out var client)) return;
        string initial = Locked ? $"{preferences.ParsecLockedWidth} × {preferences.ParsecLockedHeight}" :
            lockSize ? "" : $"{client.Width} × {client.Height}";
        string? value = lockSize
            ? TextPrompt.Ask("Lock to stream resolution", "Enter the width × height shown in Parsec’s stream overlay.", initial)
            : TextPrompt.Ask("Resize window", "Enter the window width × height in pixels.", initial);
        if (value is null) return;
        string[] dimensions = value.Split(['x', 'X', '×'], StringSplitOptions.TrimEntries);
        if (dimensions.Length != 2 || !int.TryParse(dimensions[0], out int width) || !int.TryParse(dimensions[1], out int height) ||
            width is < 320 or > 16384 || height is < 200 or > 16384)
        {
            MessageBox.Show("Enter a width and height in pixels, for example 1920 × 1080.", "Parsec resolution", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!lockSize)
        {
            ResizeClient(handle, width, height);
            return;
        }
        preferences.ParsecLockedWidth = width;
        preferences.ParsecLockedHeight = height;
        save();
    }

    private static async void Move(nint handle)
    {
        Native.Activate(handle);
        await Task.Delay(80);
        if (Native.GetForegroundWindow() == handle)
            Native.PostMessage(handle, Native.WmSysCommand, 0xF010, 0);
    }

    private async Task Capture(nint handle, WindowState state)
    {
        state.CaptureAttempted = true;
        var operation = state.Capture ??= Task.Run(() => ParsecCapture.Preview(handle));
        var result = await operation;
        if (state.Capture != operation) return;
        state.Capture = null;
        if (result is not null && !disposed && IsSameWindow(handle, state)) state.Preview = result;
    }

    private void ApplyFrame(nint handle, WindowState state)
    {
        int style = Native.StandardWindowStyle(handle);
        int requested = (style & ~ManagedStyle) | Border;
        if (!state.Viewer && requested != style)
        {
            SetStyle(handle, requested);
            return; // Windows recomputes client bounds after changing the non-client area.
        }
        if (IsTopmost(handle) != preferences.ParsecAlwaysOnTop)
        {
            SetTopmost(handle, preferences.ParsecAlwaysOnTop);
            state.SetTopmost = true;
        }
        if (LockedFor(state)) ResizeClient(handle, preferences.ParsecLockedWidth, preferences.ParsecLockedHeight);
    }

    private static void ResizeClient(nint handle, int width, int height)
    {
        if (!Native.GetWindowRect(handle, out var outer) || !Native.GetClientRect(handle, out var client) ||
            client.Width == width && client.Height == height) return;
        Native.SetWindowPos(handle, 0, 0, 0, width + outer.Width - client.Width, height + outer.Height - client.Height,
            0x0002 | 0x0004 | 0x0010 | 0x0200 | 0x4000);
    }

    private static bool IsSameWindow(nint handle, WindowState state) =>
        Native.GetWindowThreadProcessId(handle, out uint process) == state.Thread && process == state.Process;

    private static bool IsTopmost(nint handle) => (Native.WindowStyle(handle) & Native.TopmostStyle) != 0;

    private static void SetTopmost(nint handle, bool enabled) =>
        Native.SetWindowPos(handle, enabled ? Native.Topmost : Native.NotTopmost, 0, 0, 0, 0, KeepPositionAndSize | 0x0200 | 0x4000);

    private static void SetStyle(nint handle, int style)
    {
        Native.SetWindowLong(handle, -16, style);
        Native.SetWindowPos(handle, 0, 0, 0, 0, 0, KeepPositionAndSize | 0x0004 | 0x0020 | 0x0200 | 0x4000);
    }

    private static int? Color(nint handle, int attribute) =>
        Native.DwmGetWindowAttribute(handle, attribute, out int color, sizeof(int)) == 0 ? color : null;

    private static void SetColor(nint handle, int attribute, int color) =>
        Native.DwmSetWindowAttribute(handle, attribute, ref color, sizeof(int));

    private static string? ConfigFile() => new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.CommonApplicationData }
        .Select(folder => Path.Combine(Environment.GetFolderPath(folder), "Parsec", "config.json")).FirstOrDefault(File.Exists);

    public void Dispose()
    {
        disposed = true;
        HideControls();
        moveHandle?.Close();
        foreach (var (handle, state) in states)
        {
            state.Outline?.Close();
            foreach (var corner in state.Corners) corner.Close();
            if (!IsSameWindow(handle, state)) continue;
            int style = Native.StandardWindowStyle(handle);
            if (!state.Viewer) SetStyle(handle, (style & ~ManagedStyle) | (state.OriginalStyle & ManagedStyle));
            if (state.OriginalBorder is int border) SetColor(handle, DwmBorderColor, border);
            if (state.Region != default) Native.ClearWindowRegion(handle);
            if (state.SetTopmost) SetTopmost(handle, state.OriginalTopmost);
        }
        states.Clear();
    }
}
