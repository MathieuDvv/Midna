using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;

namespace Midna;

internal sealed class FilePreview : Overlay
{
    private const int FileLimit = 32 * 1024 * 1024;
    private const double WidthDip = 760;
    private const double HeightDip = 580;
    private const uint PlaceholderFlags = 0x1000 | 0x40000 | 0x400000;
    private readonly Border toolbar;
    private readonly TextBlock title = Theme.Label("", 15, true);
    private readonly TextBlock details = Theme.Label("", 12);
    private readonly TextBlock hint = Theme.Label("", 12);
    private readonly Image fileIcon = new() { Width = 24, Height = 24, Margin = new Thickness(2, 0, 9, 0) };
    private readonly StackPanel tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 7, 0, 5) };
    private readonly Button previewTab, sourceTab, openButton;
    private Action? openFile, closePreview;
    private string? markdown;
    private bool showingSource;
    private readonly ContentControl body = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private CancellationTokenSource? pending;
    private FilePreviewConnection? connection;
    private Native.Display? previewDisplay;
    private static long nextRequest;
    private long request;

    internal bool IsShowing => IsVisible || connection is not null;

    internal FilePreview() : base("Midna file preview", false)
    {
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        details.TextTrimming = TextTrimming.CharacterEllipsis;
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        var header = new DockPanel { Margin = new Thickness(9, 0, 11, 0) };
        var closeButton = Theme.Button(Theme.Symbol("\uE711", 13, Theme.Muted), "Close preview");
        closeButton.Width = closeButton.Height = 31;
        closeButton.Focusable = false;
        closeButton.Click += (_, _) => closePreview?.Invoke();
        openButton = Theme.Button(Theme.Label("Open file", 13, true), "Open file");
        openButton.Padding = new Thickness(11, 4, 11, 4);
        openButton.Margin = new Thickness(10, 0, 4, 0);
        openButton.Focusable = false;
        openButton.Click += (_, _) => openFile?.Invoke();
        DockPanel.SetDock(closeButton, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(openButton, System.Windows.Controls.Dock.Right);
        header.Children.Add(closeButton);
        header.Children.Add(openButton);
        header.Children.Add(fileIcon);
        header.Children.Add(title);
        toolbar = new Border { Height = FilePreviewMessage.HeaderHeight, BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        var layout = new DockPanel();
        DockPanel.SetDock(toolbar, System.Windows.Controls.Dock.Top);
        layout.Children.Add(toolbar);
        previewTab = MakeTab("Preview", false);
        sourceTab = MakeTab("Source", true);
        tabs.Children.Add(previewTab);
        tabs.Children.Add(sourceTab);
        var content = new DockPanel();
        DockPanel.SetDock(tabs, System.Windows.Controls.Dock.Top);
        content.Children.Add(tabs);
        content.Children.Add(body);
        layout.Children.Add(content);
        Content = layout;
        Closed += (_, _) => CancelContent();
    }

    internal void Present(string path, nint origin, int index, int count, Action open, Action close)
    {
        Dismiss();
        var load = new CancellationTokenSource();
        pending = load;
        openFile = open;
        closePreview = close;
        markdown = null;
        showingSource = false;
        tabs.Visibility = Visibility.Collapsed;
        fileIcon.Source = null;
        title.Text = Path.GetFileName(path);
        title.Foreground = Theme.Text;
        details.Text = TypeLabel(path);
        details.Foreground = hint.Foreground = Theme.Muted;
        hint.Text = (count > 1 ? $"{index + 1} of {count}  ·  ← / → Browse  ·  " : "") +
            "Enter Open  ·  Release to close";
        title.ToolTip = title.Text + "\n" + details.Text + "\n" + hint.Text;
        body.Content = Card("Loading preview…", null);
        var monitor = Native.MonitorFromWindow(origin, 2);
        var display = Native.Displays().FirstOrDefault(item => item.Handle == monitor);
        if (display is null) { Dismiss(); return; }
        previewDisplay = display;
        request = Interlocked.Increment(ref nextRequest);
        var area = PreviewArea(display, 0, 0, false);
        if (FilePreviewConnection.Current is { } native && native.Show(Packet(area, "status", "Loading preview…"), open, close))
        {
            connection = native;
            _ = Populate(path, load.Token);
            return;
        }
        toolbar.BorderBrush = Theme.Line;
        openButton.Background = Theme.PopupItem;
        Place(area);
        if (!IsVisible)
        {
            Background = Theme.Surface;
            Show();
            if (PresentationSource.FromVisual(this) is HwndSource source && Native.ApplySystemBackdrop(source, 2))
                Background = Brushes.Transparent;
        }
        Place(area);
        _ = Populate(path, load.Token);
    }

    private async Task Populate(string path, CancellationToken cancellation)
    {
        Metadata metadata;
        try { metadata = await Task.Run(() => ReadMetadata(path), cancellation); }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is COMException or ArgumentException or InvalidOperationException)
        {
            metadata = new(TypeLabel(path), null, null, null, "File details are unavailable");
        }
        if (cancellation.IsCancellationRequested) return;
        fileIcon.Source = metadata.Icon;
        details.Text = string.Join("  ·  ", new[] { metadata.Type, metadata.Size, metadata.Modified }.Where(value => value is not null));
        title.ToolTip = title.Text + "\n" + details.Text + "\n" + hint.Text;
        body.Content = Card(metadata.Status ?? "Loading preview…", metadata.Icon);
        if (connection is { } native && previewDisplay is { } display)
            native.Send(Packet(PreviewArea(display, 0, 0, false), "status", metadata.Status ?? "Loading preview…"));
        if (metadata.Status is not null) return;
        PreviewContent result;
        try { result = await Task.Run(() => LoadContent(path, cancellation), cancellation); }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or
            ArgumentException or InvalidOperationException or NotSupportedException or FormatException)
        {
            result = new(null, null, "This file could not be previewed");
        }
        if (cancellation.IsCancellationRequested) return;
        if (previewDisplay is not { } target) return;
        bool isMarkdown = result.Text is not null && Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase);
        if (isMarkdown) hint.Text += "  ·  Tab switches view";
        if (result.Duration is { } duration && duration > TimeSpan.Zero)
            details.Text += $"  ·  {duration:hh\\:mm\\:ss}";
        title.ToolTip = title.Text + "\n" + details.Text + "\n" + hint.Text;
        var area = PreviewArea(target, result.Width, result.Height, result.Text is not null);
        if (connection is { } connected)
        {
            byte[]? pixels = result.Image is { } bitmap ? await Task.Run(() => Encode(bitmap)) : null;
            if (cancellation.IsCancellationRequested) return;
            var kind = pixels is not null ? "image" : result.Video is not null ? "video" :
                isMarkdown ? "markdown" : result.Text is not null ? "text" : "status";
            connected.Send(Packet(area, kind, result.Text ?? result.Status) with { Image = pixels, Video = result.Video });
            return;
        }
        Place(area);
        if (result.Image is { } image)
            body.Content = new Image { Source = image, Stretch = Stretch.Uniform };
        else if (result.Video is { } video)
            body.Content = new MediaElement { Source = new Uri(video), IsMuted = true, Stretch = Stretch.Uniform,
                LoadedBehavior = MediaState.Play, UnloadedBehavior = MediaState.Close };
        else if (result.Text is { } text)
        {
            if (isMarkdown)
            {
                markdown = text;
                tabs.Visibility = Visibility.Visible;
                ShowMarkdown(false);
            }
            else body.Content = TextContent(text);
        }
        else body.Content = Card(result.Status ?? "Preview unavailable", metadata.Icon);
    }

    internal void ToggleSource()
    {
        if (connection is { } native) native.Send(new(request, "toggle"));
        else ShowMarkdown(!showingSource);
    }

    private FilePreviewMessage Packet(Native.Rect area, string kind, string? content) =>
        new(request, "show", area.Left, area.Top, area.Width, area.Height, title.Text, details.Text, hint.Text, kind, content);

    internal static Native.Rect PreviewArea(Native.Display display, double mediaWidth, double mediaHeight, bool text)
    {
        var work = Native.WorkArea(display);
        int wide = Math.Max(1, work.Width - display.Pixels(38)), tall = Math.Max(1, work.Height - display.Pixels(38));
        int width = display.Pixels(text ? WidthDip : 430), height = display.Pixels(text ? HeightDip : 260);
        if (double.IsFinite(mediaWidth) && double.IsFinite(mediaHeight) && mediaWidth > 0 && mediaHeight > 0)
        {
            int chrome = display.Pixels(FilePreviewMessage.HeaderHeight);
            double ratio = Math.Min(1, Math.Min(wide / mediaWidth, Math.Max(1, tall - chrome) / mediaHeight));
            width = Math.Max(display.Pixels(330), (int)Math.Round(mediaWidth * ratio));
            height = Math.Max(display.Pixels(180), (int)Math.Round(mediaHeight * ratio) + chrome);
        }
        width = Math.Min(width, wide);
        height = Math.Min(height, tall);
        int left = work.Left + (work.Width - width) / 2;
        int top = work.Top + (work.Height - height) / 2;
        return new(left, top, left + width, top + height);
    }

    private static byte[] Encode(BitmapSource image)
    {
        using var output = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(output);
        return output.ToArray();
    }

    private Button MakeTab(string label, bool source)
    {
        var tab = Theme.Button(Theme.Label(label, 13, true), label);
        tab.Padding = new Thickness(14, 5, 14, 5);
        tab.Margin = new Thickness(0, 0, 3, 0);
        tab.Focusable = false;
        tab.Click += (_, _) => ShowMarkdown(source);
        return tab;
    }

    private void ShowMarkdown(bool source)
    {
        if (markdown is not { } text) return;
        showingSource = source;
        var highlight = AccentHighlight();
        previewTab.Background = source ? Brushes.Transparent : highlight;
        sourceTab.Background = source ? highlight : Brushes.Transparent;
        body.Content = source ? TextContent(text) : MarkdownPreview.Render(text);
    }

    private static Brush AccentHighlight()
    {
        if (SystemParameters.HighContrast) return SystemColors.ControlBrush;
        Color accent = Theme.SystemAccent;
        accent.A = 46;
        return new SolidColorBrush(accent);
    }

    private static ScrollViewer TextContent(string text) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Content = new TextBlock
        {
            Text = text, Foreground = Theme.Text, FontFamily = Theme.UiFont,
            FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 16, 20, 20)
        }
    };

    private static StackPanel Card(string status, ImageSource? icon)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(icon is null
            ? Theme.Symbol("\uE8A5", 37, Theme.Muted)
            : new Image { Source = icon, Width = 44, Height = 44 });
        var kind = status.EndsWith('…') ? StatusKind.Loading
            : status.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ? StatusKind.Unavailable : StatusKind.Info;
        var line = Theme.StatusLine(kind, status, 13);
        line.Margin = new Thickness(8, 10, 8, 0);
        panel.Children.Add(line);
        return panel;
    }

    private static Metadata ReadMetadata(string path)
    {
        var iconInfo = new ShellFileInfo();
        ImageSource? icon = null;
        // Use file-type attributes so the Shell never opens the file to look for custom artwork.
        if (SHGetFileInfo(path, 0x80, ref iconInfo, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100 | 0x400 | 0x10) != 0 && iconInfo.Icon != 0)
        {
            try
            {
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(iconInfo.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                icon = bitmap;
            }
            finally { DestroyIcon(iconInfo.Icon); }
        }
        string type = string.IsNullOrWhiteSpace(iconInfo.Type) ? TypeLabel(path) : iconInfo.Type;
        try
        {
            var info = new FileInfo(path);
            var attributes = info.Attributes;
            string? status = ((uint)attributes & PlaceholderFlags) != 0 ? "This file is online-only" : null;
            return new(type, FormatSize(info.Length), info.LastWriteTime.ToString("g", CultureInfo.CurrentCulture), icon, status);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(type, null, null, icon, "This file is unavailable");
        }
    }

    private static string FormatSize(long length) => length switch
    {
        >= 1024 * 1024 => $"{length / (1024d * 1024):0.#} MB",
        >= 1024 => $"{length / 1024d:0.#} KB",
        _ => $"{length:N0} B"
    };

    private static string TypeLabel(string path) => Path.GetExtension(path).TrimStart('.').ToUpperInvariant() is { Length: > 0 } extension
        ? $"{extension} file" : "File";

    private static async Task<PreviewContent> LoadContent(string path, CancellationToken cancellation)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        bool image = extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".ico" or ".webp";
        bool text = extension is ".txt" or ".md" or ".csv" or ".tsv" or ".log" or ".json" or ".xml" or ".ini" or ".yaml" or ".yml" or ".cs" or ".js" or ".py";
        bool video = extension is ".mp4" or ".m4v" or ".mov" or ".webm" or ".mkv" or ".wmv" or ".avi";
        if (!image && !text && !video && extension != ".pdf") return new(null, null, "Preview unavailable for this file type");
        cancellation.ThrowIfCancellationRequested();
        if (((uint)File.GetAttributes(path) & PlaceholderFlags) != 0) return new(null, null, "This file is online-only");
        if (video)
        {
            var media = await StorageFile.GetFileFromPathAsync(path).AsTask(cancellation);
            var properties = await media.Properties.GetVideoPropertiesAsync().AsTask(cancellation);
            return properties.Width > 0 && properties.Height > 0
                ? new(null, null, null, properties.Width, properties.Height, path, properties.Duration)
                : new(null, null, "Windows could not read the video's dimensions");
        }
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (text)
        {
            using var reader = new StreamReader(file, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[12000];
            int read = await reader.ReadBlockAsync(buffer.AsMemory(), cancellation);
            return new(null, new string(buffer, 0, read) + (read == buffer.Length ? "\n…" : ""), null);
        }
        if (file.Length > FileLimit) return new(null, null, "This file is too large to preview");
        using var content = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int bytes;
        while ((bytes = await file.ReadAsync(chunk.AsMemory(), cancellation)) > 0)
        {
            if (content.Length + bytes > FileLimit) return new(null, null, "This file is too large to preview");
            content.Write(chunk, 0, bytes);
        }
        content.Position = 0;
        cancellation.ThrowIfCancellationRequested();
        if (image)
        {
            var bitmap = Decode(content);
            return new(bitmap, null, null, bitmap.PixelWidth, bitmap.PixelHeight);
        }
        using var pdfStream = content.AsRandomAccessStream();
        var document = await PdfDocument.LoadFromStreamAsync(pdfStream).AsTask(cancellation);
        if (document.PageCount == 0) return new(null, null, "This PDF has no pages");
        using var page = document.GetPage(0);
        using var output = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var scale = Math.Min(960 / page.Size.Width, 960 / page.Size.Height);
        await page.RenderToStreamAsync(output, new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
            DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale)
        }).AsTask(cancellation);
        output.Seek(0);
        using var rendered = output.AsStreamForRead();
        return new(Decode(rendered), null, null, page.Size.Width, page.Size.Height);
    }

    private static BitmapSource Decode(Stream stream)
    {
        var probe = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int width = probe.PixelWidth, height = probe.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 80_000_000)
            throw new FormatException("Image dimensions exceed the preview limit.");
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width >= height) image.DecodePixelWidth = Math.Min(width, 1000);
        else image.DecodePixelHeight = Math.Min(height, 1000);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void CancelContent()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
    }

    internal void Dismiss()
    {
        CancelContent();
        connection?.Hide(request);
        connection = null;
        if (IsVisible) Hide();
        body.Content = null;
        openFile = closePreview = null;
        markdown = null;
    }

    private sealed record Metadata(string Type, string? Size, string? Modified, ImageSource? Icon, string? Status);
    private sealed record PreviewContent(BitmapSource? Image, string? Text, string? Status, double Width = 0,
        double Height = 0, string? Video = null, TimeSpan? Duration = null);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        internal nint Icon;
        internal int IconIndex;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string Type;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(string path, uint attributes, ref ShellFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
