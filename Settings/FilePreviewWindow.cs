using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Midna.Settings;

/// <summary>A WinUI preview window hosted independently of the shell's WPF input and file selection logic.</summary>
internal sealed class FilePreviewWindow : Window
{
    private LauncherWindow? launcher;
    private bool searchEnabled, rupeeEnabled;
    private readonly nint hwnd;
    private readonly TextBlock title = new() { FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel tabs = new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private readonly ToggleButton previewTab = new() { Content = "Preview" };
    private readonly ToggleButton sourceTab = new() { Content = "Source" };
    private readonly ContentPresenter content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Dictionary<long, WidgetAcrylicWindow> widgetBackdrops = [];
    private readonly SemaphoreSlim replyLock = new(1, 1);
    private FilePreviewMessage? current;
    private StreamWriter? replies;
    private MediaPlayer? player;
    private WindowThumbnail? thumbnail;
    private const long ThumbnailId = long.MinValue;
    private readonly Button open;
    private bool source, closed;
    private (int Left, int Top, int Width, int Height)? placed;

    internal FilePreviewWindow(string pipeName)
    {
        Title = "Midna file preview";
        SystemBackdrop = new MicaBackdrop();
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = Microsoft.UI.Windowing.OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        SetWindowLong(hwnd, -20, (GetWindowLong(hwnd, -20) | 0x08000000 | 0x80) & ~0x40000);
        WindowFrame.Remove(hwnd);
        WindowFrame.SetAttribute(hwnd, 33, 2);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FilePreviewMessage.HeaderHeight) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Grid { ColumnSpacing = 9, Margin = new Thickness(9, 0, 11, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        open = new Button { Content = "Open file", FontSize = 13, Padding = new Thickness(10, 2, 10, 2), Height = 29,
            VerticalAlignment = VerticalAlignment.Center };
        open.Click += async (_, _) =>
        {
            if (current?.Id == ThumbnailId) launcher?.ActivatePreviewResult();
            else await Reply("open");
        };
        Grid.SetColumn(open, 2);
        header.Children.Add(open);
        var close = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 11 }, Width = 28, Height = 28,
            Padding = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close preview");
        close.Click += async (_, _) =>
        {
            if (current?.Id == ThumbnailId) launcher?.CloseSearchPreview();
            else await Reply("close");
        };
        header.Children.Add(close);
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        var headerRule = (Border)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" BorderThickness="0,0,0,1"
                    BorderBrush="{ThemeResource DividerStrokeColorDefaultBrush}" />
            """);
        headerRule.Child = header;
        root.Children.Add(headerRule);

        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        previewTab.Click += (_, _) => ShowText(false);
        sourceTab.Click += (_, _) => ShowText(true);
        tabs.Children.Add(previewTab);
        tabs.Children.Add(sourceTab);
        tabs.Margin = new Thickness(12, 7, 12, 4);
        page.Children.Add(tabs);
        Grid.SetRow(content, 1);
        page.Children.Add(content);
        Grid.SetRow(page, 1);
        root.Children.Add(page);
        Content = root;
        Closed += (_, _) =>
        {
            closed = true;
            launcher?.Close();
            StopVideo();
            thumbnail?.Dispose();
            foreach (var backdrop in widgetBackdrops.Values) backdrop.Close();
            widgetBackdrops.Clear();
            Application.Current.Exit();
        };
        _ = Listen(pipeName);
    }

    private async Task Listen(string name)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            replies = writer;
            await writer.WriteLineAsync("ready").ConfigureAwait(false);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (JsonSerializer.Deserialize<FilePreviewMessage>(line) is { } message)
                {
                    var priority = message.Command is "launcher" or "launcher-state" ? Microsoft.UI.Dispatching.DispatcherQueuePriority.High :
                        Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal;
                    DispatcherQueue.TryEnqueue(priority, () => Receive(message));
                }
            }
        }
        catch (Exception error) when (error is IOException or TimeoutException or JsonException) { }
        finally { DispatcherQueue.TryEnqueue(() => { if (!closed) Close(); }); }
    }

    private async Task Reply(string command)
    {
        if (current is { } request) await Reply(request.Id, command);
    }

    private Task Reply(long id, string command) => Reply(new FilePreviewMessage(id, command));

    private async Task Reply(FilePreviewMessage message)
    {
        if (replies is not { } writer) return;
        await replyLock.WaitAsync();
        try { await writer.WriteLineAsync(JsonSerializer.Serialize(message)); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        finally { replyLock.Release(); }
    }

    private LauncherWindow GetLauncher()
    {
        if (launcher is not null) return launcher;
        launcher = new LauncherWindow { SendToShell = message => _ = Reply(message), ShowWindowPreview = ShowThumbnail };
        launcher.SetRupeeEnabled(rupeeEnabled);
        launcher.Closed += (_, _) => launcher = null;
        return launcher;
    }

    private void ShowThumbnail(nint source, string name, DesktopAlignment.Rect area)
    {
        if (source == 0)
        {
            Receive(new(ThumbnailId, "hide"));
            return;
        }
        thumbnail?.Dispose();
        thumbnail = new();
        bool attached = thumbnail.Attach(hwnd, source);
        int width = Math.Min(area.Width, 570), height = Math.Min(area.Height, 340);
        Receive(new(ThumbnailId, "show", area.CenterX - width / 2, area.CenterY - height / 2, width, height,
            name, Hint: "Enter switches window  ·  Release to close", Kind: "window",
            Text: attached ? "" : "Live preview unavailable"));
        if (attached)
        {
            int header = (int)Math.Round(FilePreviewMessage.HeaderHeight * GetDpiForWindow(hwnd) / 96.0);
            thumbnail.Fit(0, header, width, height - header);
        }
    }

    private void Receive(FilePreviewMessage message)
    {
        if (closed) return;
        if (message.Command == "launcher-state")
        {
            searchEnabled = message.Width != 0;
            rupeeEnabled = (message.Height & 1) != 0;
            if (!searchEnabled)
            {
                launcher?.Close();
                Receive(new(ThumbnailId, "hide"));
            }
            else if ((message.Height & 2) == 0 || launcher is not null)
            {
                GetLauncher().SetRupeeEnabled(rupeeEnabled);
                GetLauncher().WarmUp();
            }
            return;
        }
        if (message.Command == "launcher-warm")
        {
            if (searchEnabled) GetLauncher().WarmUp();
            return;
        }
        if (message.Command == "launcher")
        {
            if (searchEnabled) GetLauncher().Toggle(new(message.Left, message.Top), (nint)message.AnchorWindow, message.Width);
            return;
        }
        if (message.Command.StartsWith("search-", StringComparison.Ordinal))
        {
            launcher?.ReceiveShell(message);
            return;
        }
        if (message.Command == "widget")
        {
            MoveWidget(message);
            return;
        }
        if (message.Command == "hide-widget")
        {
            if (widgetBackdrops.Remove(message.Id, out var layer)) layer.Close();
            return;
        }
        if (message.Command == "widget-tint")
        {
            foreach (var layer in widgetBackdrops.Values) layer.SetOpacity(message.Opacity);
            return;
        }
        if (message.Command != "show")
        {
            if (message.Id != current?.Id) return;
            if (message.Command == "toggle") ShowText(!source);
            else if (message.Command == "hide")
            {
                thumbnail?.Dispose();
                thumbnail = null;
                ShowWindow(hwnd, 0);
                current = null;
                placed = null;
                StopVideo();
                content.Content = null;
            }
            return;
        }

        if (current?.Id != message.Id)
        {
            source = false;
            if (message.Id != ThumbnailId) { thumbnail?.Dispose(); thumbnail = null; }
        }
        current = message;
        open.Content = message.Id == ThumbnailId ? "Switch window" : "Open file";
        title.Text = message.Title;
        ToolTipService.SetToolTip(title, string.Join("\n", new[] { message.Title, message.Details, message.Hint }.Where(value => value.Length > 0)));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(title, message.Hint);
        tabs.Visibility = message.Kind == "markdown" ? Visibility.Visible : Visibility.Collapsed;
        StopVideo();
        switch (message.Kind)
        {
            case "image" when message.Image is { } bytes:
                var bitmap = new BitmapImage();
                content.Content = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                _ = LoadImage(bitmap, bytes);
                break;
            case "video" when message.Video is { } path:
                var video = new MediaPlayerElement { AutoPlay = true, AreTransportControlsEnabled = true, Stretch = Stretch.Uniform };
                var media = new MediaPlayer { IsMuted = true, AutoPlay = true };
                player = media;
                media.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (player != media) return;
                    StopVideo();
                    content.Content = new TextBlock
                    {
                        Text = "Windows could not play this video.", HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
                    };
                });
                video.SetMediaPlayer(media);
                content.Content = video;
                media.Source = MediaSource.CreateFromUri(new Uri(path));
                break;
            case "markdown":
            case "text":
                ShowText(source);
                break;
            default:
                content.Content = new TextBlock
                {
                    Text = message.Text ?? "", HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16)
                };
                break;
        }

        var bounds = (message.Left, message.Top, message.Width, message.Height);
        if (placed == bounds) return;
        placed = bounds;
        SetWindowPos(hwnd, -1, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010 | 0x0040 | 0x0200);
    }

    private void MoveWidget(FilePreviewMessage message)
    {
        nint anchor = (nint)message.AnchorWindow;
        if (!IsWindow(anchor) || message.Width <= 0 || message.Height <= 0) return;
        if (!widgetBackdrops.TryGetValue(message.Id, out var layer))
        {
            if (!Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported()) return;
            try { layer = new WidgetAcrylicWindow(anchor, message.Opacity, active => _ = Reply(message.Id, active ? "widget-live" : "widget-fallback")); }
            catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException) { return; }
            widgetBackdrops.Add(message.Id, layer);
        }
        layer.Place(message);
    }

    private void ShowText(bool raw)
    {
        if (current is not { Kind: "text" or "markdown", Text: { } value } request) return;
        source = raw;
        previewTab.IsChecked = !raw;
        sourceTab.IsChecked = raw;
        UIElement text = request.Kind == "markdown" && !raw ? FormatMarkdown(value) :
            new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontFamily = App.UiFont, FontSize = 13 };
        content.Content = new ScrollViewer { Content = text, Padding = new Thickness(20, 13, 20, 18),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static RichTextBlock FormatMarkdown(string text)
    {
        var result = new RichTextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = App.UiFont, FontSize = 15 };
        bool code = false;
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string value = line.Trim();
            if (value.StartsWith("```", StringComparison.Ordinal)) { code = !code; continue; }
            int level = code ? 0 : value.TakeWhile(character => character == '#').Count();
            bool heading = level is >= 1 and <= 6 && value.Length > level && value[level] == ' ';
            var paragraph = new Paragraph { Margin = new Thickness(0, heading ? 8 : 0, 0, heading ? 6 : 0) };
            if (heading)
            {
                paragraph.FontSize = level == 1 ? 29 : level == 2 ? 23 : 18;
                paragraph.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                value = value[(level + 1)..];
            }
            else if (code) { value = line; paragraph.FontFamily = App.UiFont; }
            else if (value.StartsWith("- ", StringComparison.Ordinal) || value.StartsWith("* ", StringComparison.Ordinal))
                value = "  •  " + value[2..];
            else if (value.StartsWith("> ", StringComparison.Ordinal))
            {
                paragraph.Margin = new Thickness(14, 3, 0, 3);
                paragraph.FontStyle = Windows.UI.Text.FontStyle.Italic;
                value = value[2..];
            }

            foreach (var piece in InlineText.Split(value))
            {
                if (piece.Length == 0) continue;
                var run = new Run { Text = piece };
                if (!code && piece.StartsWith("**", StringComparison.Ordinal) && piece.Length > 4)
                {
                    run.Text = piece[2..^2];
                    run.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                }
                else if (!code && piece.StartsWith('*') && piece.Length > 2)
                {
                    run.Text = piece[1..^1];
                    run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                }
                paragraph.Inlines.Add(run);
            }
            result.Blocks.Add(paragraph);
        }
        return result;
    }

    private static readonly Regex InlineText = new(@"(\*\*[^*]+\*\*|\*[^*]+\*)", RegexOptions.CultureInvariant);

    private static async Task LoadImage(BitmapImage bitmap, byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var random = stream.AsRandomAccessStream();
            await bitmap.SetSourceAsync(random);
        }
        catch (COMException) { }
    }

    private void StopVideo()
    {
        if (content.Content is MediaPlayerElement video) video.SetMediaPlayer(null);
        player?.Dispose();
        player = null;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
