using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Midna;

internal sealed class WidgetImageView : Grid
{
    private readonly WidgetKind kind;
    private readonly Border picture = new();
    private readonly TextBlock placeholder;
    private readonly ToolTip tip;
    private readonly bool slideshow;
    private string? path;
    private int interval = 15;
    private int generation;
    private bool reading, active;
    private long next;
    private ImageFile? current;

    private sealed record ImageFile(string Path, long Length, DateTime Modified);
    private sealed record Reading(ImageFile File, BitmapSource? Bitmap);

    internal WidgetImageView(WidgetKind kind)
    {
        this.kind = kind;
        slideshow = kind == WidgetCatalog.Slideshow;
        var surface = new Border { Background = Theme.Brush(kind.Shade) };
        WidgetChrome.BindLayer(surface, Border.BackgroundProperty, surface.Background);
        Children.Add(surface);
        Children.Add(picture);
        placeholder = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 22,
            Text = kind.Glyph, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        WidgetChrome.BindInk(placeholder, Brushes.White);
        Children.Add(placeholder);
        tip = Theme.Tip(this, kind.Name);
        ShowStatus();
    }

    internal bool Active
    {
        get => active;
        set
        {
            if (active == value) return;
            active = value;
            generation++;
            next = 0;
            if (!active) Clear();
        }
    }

    internal void Configure(WidgetOptions options)
    {
        if (path != options.ImagePath)
        {
            path = options.ImagePath;
            generation++;
            next = 0;
            Clear();
        }
        int seconds = Math.Clamp(options.SlideSeconds ?? 15, 3, 600);
        if (interval != seconds) { interval = seconds; next = 0; }
        Fit = options.ImageFit == "fit" ? Stretch.Uniform : Stretch.UniformToFill;
        if (picture.Background is ImageBrush brush) brush.Stretch = Fit;
    }

    private Stretch Fit { get; set; } = Stretch.UniformToFill;

    internal async void Update()
    {
        if (!active || reading || string.IsNullOrWhiteSpace(path) || Environment.TickCount64 < next) return;
        string selected = path;
        var previous = current;
        int version = generation;
        reading = true;
        Reading? result;
        try { result = await Task.Run(() => Read(selected, previous)); }
        finally { reading = false; }
        if (version != generation) return;
        next = Environment.TickCount64 + (slideshow ? interval : 5) * 1000;
        if (result is null) Clear();
        else if (result.Bitmap is { } image)
        {
            current = result.File;
            picture.Background = new ImageBrush(image) { Stretch = Fit };
            placeholder.Visibility = Visibility.Collapsed;
            ShowStatus();
        }
    }

    private Reading? Read(string selected, ImageFile? previous)
    {
        try
        {
            if (!Path.IsPathFullyQualified(selected)) return null;
            if (!slideshow) return Decode(selected, previous);
            var files = Directory.EnumerateFiles(selected).Where(file => WidgetCatalog.ImageExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ThenBy(file => file, StringComparer.Ordinal).ToArray();
            int start = previous is null ? -1 : Array.IndexOf(files, previous.Path);
            for (int offset = 1; offset <= files.Length; offset++)
                if (Decode(files[(start + offset) % files.Length], previous) is { } result) return result;
        }
        catch (Exception error) when (FileError(error)) { }
        return null;
    }

    private static Reading? Decode(string path, ImageFile? previous)
    {
        try
        {
            var file = new FileInfo(path);
            var entry = new ImageFile(path, file.Length, file.LastWriteTimeUtc);
            if (entry == previous) return new(entry, null);
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            bool portrait = frame.PixelHeight > frame.PixelWidth;
            int decodeSize = Math.Min(1024, Math.Max(frame.PixelHeight, frame.PixelWidth));
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (portrait) image.DecodePixelHeight = decodeSize;
            else image.DecodePixelWidth = decodeSize;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return new(entry, image);
        }
        catch (Exception error) when (FileError(error)) { return null; }
    }

    private static bool FileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException
            or InvalidOperationException or System.Runtime.InteropServices.COMException;

    private void Clear()
    {
        current = null;
        picture.Background = null;
        placeholder.Visibility = Visibility.Visible;
        ShowStatus();
    }

    private void ShowStatus()
    {
        string status = current is { } file ? Path.GetFileName(file.Path)
            : string.IsNullOrWhiteSpace(path) ? (slideshow ? "Choose a folder in Widget Settings" : "Choose an image in Widget Settings")
            : "Image unavailable";
        if (Equals(tip.Content, status)) return;
        tip.Content = status;
        AutomationProperties.SetName(this, kind.Name + " · " + status);
    }
}

internal sealed class DockImageWidget : IDockWidget
{
    internal const double FullWidth = 108, FullHeight = 54;
    private readonly WidgetImageView image;

    internal DockImageWidget(WidgetKind kind)
    {
        Kind = kind;
        image = new WidgetImageView(kind) { Margin = new Thickness(4, 0, 4, 0) };
        image.SizeChanged += (_, _) => UpdateClip();
    }

    public WidgetKind Kind { get; }
    public FrameworkElement View => image;
    public bool Available => true;
    public bool Placed { get => image.Active; set => image.Active = value; }
    public bool Compact { get; set; }
    public event Action? AvailabilityChanged { add { } remove { } }
    public event Action<bool>? PopupChanged { add { } remove { } }
    public void Configure(WidgetOptions options)
    {
        image.Configure(options);
        var radius = options.Appearance?.FrameArt is not null ? 0 : options.Appearance?.Corners(12) ?? 12;
        if (radius == cornerRadius) return;
        cornerRadius = radius;
        UpdateClip();
    }
    public void Update(DateTime now) => image.Update();

    private double cornerRadius = 12;
    private void UpdateClip() => image.Clip = new RectangleGeometry(new Rect(image.RenderSize), cornerRadius, cornerRadius);
}

internal sealed class DesktopImageWidget : GlassWidget
{
    private readonly WidgetImageView image;

    internal DesktopImageWidget(WidgetKind kind, bool acrylic, WidgetOptions options) : base(kind, solid: !acrylic)
    {
        View.Content = image = new WidgetImageView(kind) { Active = true };
        image.Configure(options);
        image.Update();
    }

    internal override void Update(DateTime now) => image.Update();
    internal override void Stop() => image.Active = false;
}
