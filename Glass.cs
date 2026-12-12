using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Midna;

/// <summary>
/// The desktop wallpaper, at full size for the lock screen and as a small blurred copy that glass surfaces show through.
/// Widgets sit on the wallpaper, so a blurred crop of it reads as Acrylic with any corner radius, on the lock screen and the desktop alike.
/// </summary>
internal static class Wallpaper
{
    private static readonly Dictionary<Native.Rect, BitmapSource> Fulls = new();
    private static readonly Dictionary<(Native.Rect Bounds, int Radius), BitmapSource> Blurs = new();
    private static readonly Dictionary<string, WallpaperContrast?> ContrastImages = new(StringComparer.OrdinalIgnoreCase);
    private static Snapshot? current;
    private static bool watching, reading;
    /// <summary>Set while a game covers the desktop: stop polling the wallpaper file every few seconds.</summary>
    internal static bool Paused { get; set; }
    private static readonly string Transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "Windows", "Themes", "TranscodedWallpaper");

    private sealed record Picture(string? Path, DateTime Modified);
    private sealed record Snapshot(Picture Fallback, DateTime TranscodedStamp, uint Color, WallpaperPosition Position,
        Dictionary<Native.Rect, Picture> Displays);

    /// <summary>Raised on the UI thread after the wallpaper or the displays changed.</summary>
    internal static event Action? Changed;

    private static void Watch()
    {
        if (watching) return;
        watching = true;
        var poll = new DispatcherTimer(DispatcherPriority.Loaded) { Interval = TimeSpan.FromSeconds(3) };
        poll.Tick += (_, _) => { if (!Paused) Refresh(); };
        poll.Start();
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General)
                Application.Current?.Dispatcher.BeginInvoke(Refresh);
        };
        SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        Refresh();
    }

    private static async void Refresh()
    {
        if (reading) return;
        reading = true;
        Snapshot next;
        try { next = await Task.Run(ReadSnapshot); }
        finally { reading = false; }
        if (current is { } previous && next.Fallback == previous.Fallback && next.TranscodedStamp == previous.TranscodedStamp &&
            next.Color == previous.Color && next.Position == previous.Position && next.Displays.Count == previous.Displays.Count &&
            next.Displays.All(pair => previous.Displays.TryGetValue(pair.Key, out var picture) && picture == pair.Value)) return;
        current = next;
        Fulls.Clear();
        Blurs.Clear();
        ContrastImages.Clear();
        Changed?.Invoke();
    }

    private static Snapshot ReadSnapshot()
    {
        var displays = new Dictionary<Native.Rect, Picture>();
        string? path = Locate();
        uint color = GetSysColor(1);
        var position = WallpaperPosition.Fill;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"));
            if (type is not null && Activator.CreateInstance(type) is DesktopWallpaper wallpaper)
            {
                try
                {
                    if (wallpaper.GetBackgroundColor(out uint selected) == 0) color = selected;
                    if (wallpaper.GetPosition(out var configured) == 0) position = configured;
                    if (wallpaper.GetMonitorDevicePathCount(out uint count) == 0)
                        for (uint index = 0; index < count; index++)
                            if (wallpaper.GetMonitorDevicePathAt(index, out string? monitor) == 0 && monitor is not null &&
                                wallpaper.GetMonitorRect(monitor, out var bounds) == 0 &&
                                wallpaper.GetWallpaper(monitor, out string? file) == 0)
                                displays[bounds] = string.IsNullOrEmpty(file) ? new(null, default) : new(file, Modified(file));
                }
                finally { Marshal.ReleaseComObject(wallpaper); }
            }
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException) { }
        return new(new(path, Modified(path)), Modified(Transcoded), color, position, displays);
    }

    internal static bool PreferBlackText(Native.Rect region, Native.Rect display)
    {
        Watch();
        var snapshot = current;
        var position = snapshot?.Position ?? WallpaperPosition.Fill;
        string? path = snapshot is null ? Locate() : snapshot.Displays.GetValueOrDefault(display, snapshot.Fallback).Path;
        var canvas = display;
        if (snapshot is not null && (position is WallpaperPosition.Span or WallpaperPosition.Tile) && snapshot.Displays.Count > 0)
        {
            var monitors = snapshot.Displays.Keys;
            canvas = new Native.Rect(monitors.Min(item => item.Left), monitors.Min(item => item.Top),
                monitors.Max(item => item.Right), monitors.Max(item => item.Bottom));
        }

        WallpaperContrast? image = null;
        if (path is not null && !ContrastImages.TryGetValue(path, out image))
            ContrastImages[path] = image = WallpaperContrast.Read(path);
        uint background = snapshot?.Color ?? GetSysColor(1);
        double luminance = WallpaperContrast.Luminance((byte)background, (byte)(background >> 8), (byte)(background >> 16));
        return image is null ? WallpaperContrast.PreferBlack(luminance) : image.PreferBlack(region, canvas, position, luminance);
    }

    private static DateTime Modified(string? file)
    {
        try { return file is null ? default : File.GetLastWriteTimeUtc(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return default; }
    }

    internal static void ClearBlurCache() => Blurs.Clear();

    private static string? Locate()
    {
        var text = new StringBuilder(520);
        if (SystemParametersInfo(0x0073, (uint)text.Capacity, text, 0) && text.Length > 0 && File.Exists(text.ToString())) return text.ToString();
        return File.Exists(Transcoded) ? Transcoded : null;
    }

    /// <summary>The wallpaper decoded for a display of the given pixel size, or a solid desktop color.</summary>
    internal static BitmapSource Full(Native.Rect bounds)
    {
        Watch();
        if (Fulls.TryGetValue(bounds, out var cached)) return cached;
        string? path = current is { } snapshot
            ? snapshot.Displays.GetValueOrDefault(bounds, snapshot.Fallback).Path
            : Locate();
        BitmapSource? image = null;
        if (path is not null)
        {
            try
            {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = Math.Clamp(bounds.Width, 320, 5120);
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
            }
            catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException or ArgumentException) { }
        }
        image ??= Solid(current?.Color ?? GetSysColor(1));
        Fulls[bounds] = image;
        return image;
    }

    /// <summary>The heaviest blur, in screen pixels at the display's width, reached at full strength.</summary>
    internal static double MaxBlur(int width) => 9.0 * width / 1920;

    internal static void FillBlur(ImageBrush brush, Native.Rect area, Native.Rect display, int radius)
    {
        brush.ImageSource = Blurred(display, radius);
        brush.Viewbox = new Rect((area.Left - display.Left) / (double)display.Width, (area.Top - display.Top) / (double)display.Height,
            area.Width / (double)display.Width, area.Height / (double)display.Height);
    }

    /// <summary>
    /// The wallpaper as it fills a display of the given pixel size, blurred by about <paramref name="blur"/> screen pixels.
    /// Heavier blurs are drawn smaller (and scaled back up), so each one costs about the same.
    /// </summary>
    internal static BitmapSource Blurred(Native.Rect bounds, int blur)
    {
        if (Blurs.TryGetValue((bounds, blur), out var cached)) return cached;
        var full = Full(bounds);
        int width = bounds.Width, height = bounds.Height;
        const double Radius = 12;
        int wide = blur < 1 ? Math.Clamp(width, 320, 2560) : (int)Math.Clamp(Math.Round(width * Radius / blur), 160, 1600);
        int tall = Math.Max(1, (int)Math.Round(wide * height / (double)Math.Max(1, width)));
        double radius = blur * wide / (double)Math.Max(1, width);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            // Fill the target like Windows' "Fill" fit, so the crop lines up with the real wallpaper.
            var exact = Fill(full, new Rect(0, 0, wide, tall));
            // Underneath, the same picture stretched past the edges so the blur doesn't fade to black there.
            if (radius > 0) context.DrawImage(full, Fill(full, new Rect(-radius * 2, -radius * 2, wide + radius * 4, tall + radius * 4)));
            context.DrawImage(full, exact);
        }
        if (radius > .5) visual.Effect = new BlurEffect { Radius = radius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
        var blurred = new RenderTargetBitmap(wide, tall, 96, 96, PixelFormats.Pbgra32);
        blurred.Render(visual);
        blurred.Freeze();
        Blurs[(bounds, blur)] = blurred;
        return blurred;

        static Rect Fill(BitmapSource image, Rect target)
        {
            double scale = Math.Max(target.Width / image.PixelWidth, target.Height / image.PixelHeight);
            double w = image.PixelWidth * scale, h = image.PixelHeight * scale;
            return new Rect(target.X + (target.Width - w) / 2, target.Y + (target.Height - h) / 2, w, h);
        }
    }

    private static BitmapSource Solid(uint color)
    {
        var pixels = new byte[] { (byte)(color >> 16), (byte)(color >> 8), (byte)color, 255 };
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 4);
        bitmap.Freeze();
        return bitmap;
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface DesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string? file);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string? monitor);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRect([MarshalAs(UnmanagedType.LPWStr)] string monitor, out Native.Rect bounds);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(WallpaperPosition position);
        [PreserveSig] int GetPosition(out WallpaperPosition position);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SystemParametersInfo(uint action, uint size, StringBuilder value, uint flags);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
}

/// <summary>
/// Frosted glass in the style of macOS widgets: the blurred wallpaper behind the surface, a light tint, a top sheen and a hairline rim.
/// The tint follows the Acrylic transparency setting.
/// </summary>
internal sealed class GlassSurface : Border
{
    private static double strength = 1;
    private static event Action? StrengthChanged;
    private readonly ImageBrush backdrop = new() { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.RelativeToBoundingBox };
    private readonly Border tint = new();
    private readonly Border sheen = new()
    {
        IsHitTestVisible = false,
        Background = new LinearGradientBrush(Color.FromArgb(12, 220, 228, 245), Color.FromArgb(10, 4, 10, 19), 90)
    };
    private readonly Grid layers = new();
    private readonly Border? wallpaperLayer;
    private readonly Border? rim;
    private WidgetChrome? framedContent;
    private double radius;
    private readonly bool dark;
    private readonly bool solid;
    private bool liveBackdrop;
    private (Native.Rect Area, nint Monitor) placed;

    /// <summary>0 is the most transparent glass, 1 the default.</summary>
    internal static double Strength
    {
        get => strength;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(strength - value) < .001) return;
            strength = value;
            Wallpaper.ClearBlurCache();
            StrengthChanged?.Invoke();
        }
    }

    internal GlassSurface(double radius, bool dark = true, bool solid = false)
    {
        this.radius = radius;
        this.dark = dark;
        this.solid = solid;
        CornerRadius = new CornerRadius(radius);
        if (solid)
        {
            Child = layers;
            SizeChanged += (_, _) => ClipToRadius();
            return;
        }
        RenderOptions.SetBitmapScalingMode(backdrop, BitmapScalingMode.Linear);
        wallpaperLayer = new Border { Background = backdrop };
        rim = new Border
        {
            CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1), IsHitTestVisible = false,
            BorderBrush = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : null
        };
        layers.Children.Add(wallpaperLayer);
        layers.Children.Add(tint);
        layers.Children.Add(sheen);
        layers.Children.Add(rim);
        Child = layers;
        ApplyTint();
        SizeChanged += (_, _) => ClipToRadius();
        LayoutUpdated += (_, _) => Follow();
        Loaded += (_, _) => { StrengthChanged += Restyle; Wallpaper.Changed += Repaint; Follow(); };
        Unloaded += (_, _) => { StrengthChanged -= Restyle; Wallpaper.Changed -= Repaint; };
    }

    /// <summary>The surface's content, drawn above the glass.</summary>
    internal UIElement? Content
    {
        set
        {
            int index = solid ? 0 : 3;
            while (layers.Children.Count > (solid ? 0 : 4)) layers.Children.RemoveAt(index);
            if (value is not null) layers.Children.Insert(index, value);
        }
    }

    internal void ApplyWidgetAppearance(WidgetAppearance appearance)
    {
        if (appearance == WidgetAppearance.Default) return;
        int index = solid ? 0 : 3;
        if (layers.Children.Count <= (solid ? 0 : 4)) return;
        radius = appearance.Corners(radius);
        CornerRadius = new CornerRadius(radius);
        if (rim is not null)
        {
            rim.CornerRadius = CornerRadius;
            if (appearance.ReplacesOutline) rim.BorderThickness = new Thickness(0);
        }
        bool hasFrameArt = appearance.FrameArt is not null;
        var nativeFill = hasFrameArt && !appearance.ReplacesSurface ? Background : null;
        if (appearance.ReplacesSurface || hasFrameArt) Background = Brushes.Transparent;
        var content = layers.Children[index];
        layers.Children.RemoveAt(index);
        var chrome = new WidgetChrome(radius) { DefaultBackground = nativeFill, ReflowContent = true };
        chrome.SetContent(content);
        chrome.Apply(appearance);
        if (hasFrameArt) framedContent = chrome;
        ClipToRadius();
        Content = chrome;
    }

    private void ClipToRadius()
    {
        if (framedContent is null)
        {
            Clip = new RectangleGeometry(new Rect(RenderSize), radius, radius);
            return;
        }
        Clip = null;
        if (wallpaperLayer is null) return;
        var opening = framedContent.Opening(RenderSize);
        var shape = new RectangleGeometry(opening);
        shape.Freeze();
        wallpaperLayer.Clip = tint.Clip = sheen.Clip = shape;
        if (rim is not null) rim.Clip = shape;
    }

    internal double Radius => framedContent is null ? radius : 0;

    internal Native.Rect BackdropBounds(Native.Rect bounds)
    {
        if (framedContent is null || ActualWidth <= 0 || ActualHeight <= 0) return bounds;
        var opening = framedContent.Opening(RenderSize);
        double scaleX = bounds.Width / ActualWidth, scaleY = bounds.Height / ActualHeight;
        return new(bounds.Left + (int)Math.Floor(opening.Left * scaleX), bounds.Top + (int)Math.Floor(opening.Top * scaleY),
            bounds.Left + (int)Math.Ceiling(opening.Right * scaleX), bounds.Top + (int)Math.Ceiling(opening.Bottom * scaleY));
    }

    internal void UseLiveBackdrop(bool enabled)
    {
        if (liveBackdrop == enabled) return;
        liveBackdrop = enabled;
        sheen.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (enabled) backdrop.ImageSource = null;
        else Repaint();
        ApplyTint();
    }

    private void ApplyTint()
    {
        if (SystemParameters.HighContrast)
        {
            tint.Background = dark ? Brushes.Black : Brushes.White;
            return;
        }
        if (liveBackdrop)
        {
            tint.Background = Theme.ShellAcrylicOverlay;
            return;
        }
        byte alpha = (byte)Math.Round((dark ? 46 : 12) + strength * (dark ? 45 : 35));
        tint.Background = new SolidColorBrush(dark ? Color.FromArgb(alpha, 24, 26, 32) : Color.FromArgb(alpha, 245, 247, 250));
    }

    private void Repaint() { placed = default; Follow(); }

    private void Restyle() { ApplyTint(); Repaint(); }

    /// <summary>
    /// The blur in screen pixels: none at 0, the full frost at 1. It grows with the square of the strength so the clear end
    /// changes gently, in 5% steps so each level is drawn once.
    /// </summary>
    internal static int Blur(int displayWidth)
    {
        double step = Math.Round(strength * 20) / 20;
        return (int)Math.Round(Wallpaper.MaxBlur(displayWidth) * step * step);
    }

    /// <summary>Moves the wallpaper crop under the surface; call after moving its window.</summary>
    internal void Follow()
    {
        if (solid || liveBackdrop || PresentationSource.FromVisual(this) is null || ActualWidth <= 0) return;
        Point first, last;
        try { first = PointToScreen(new Point(0, 0)); last = PointToScreen(new Point(ActualWidth, ActualHeight)); }
        catch (InvalidOperationException) { return; }
        var area = new Native.Rect((int)first.X, (int)first.Y, (int)last.X, (int)last.Y);
        var monitor = Native.MonitorFromPoint(new Native.Point(area.Left + area.Width / 2, area.Top + area.Height / 2), 2);
        if (placed == (area, monitor) && backdrop.ImageSource is not null) return;
        placed = (area, monitor);
        var display = Native.Displays().FirstOrDefault(item => item.Handle == monitor);
        if (display is null) return;
        var bounds = display.Bounds;
        Wallpaper.FillBlur(backdrop, area, bounds, Blur(bounds.Width));
    }
}
