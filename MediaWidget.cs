using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using Windows.Media.Control;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace Midna;

/// <summary>
/// Now-playing controls for the current Windows media session. The dock shows either a tinted card or, when compact,
/// a single album-art tile; clicking either opens a larger now-playing panel with a seekable timeline.
/// </summary>
internal sealed class MediaWidget : IDockWidget
{
    private readonly Dispatcher dispatcher;
    private readonly DispatcherTimer hideDelay;
    private readonly Func<string, (string? Name, ImageSource? Icon)> resolveApp;
    private readonly Grid root = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border card, tile;
    private readonly Border cardArt, tileArt;
    private readonly Marquee cardTitle = new(14, FontWeights.Bold) { Endless = false };
    private readonly TextBlock cardSubtitle = Theme.Label("", 11);
    private readonly Path cardPlay;
    private readonly StackPanel cardControls;
    private readonly Equalizer equalizer = new();
    private static readonly Color DefaultColor = Icons.Color(WidgetCatalog.MediaAccent);
    private readonly SolidColorBrush coverColor = new(DefaultColor);
    private readonly SolidColorBrush ink = new(Colors.White);
    private readonly SolidColorBrush timelineRail = new(Colors.White) { Opacity = .30 };
    private SessionManager? manager;
    private Session? session;
    private string title = "", artist = "", appName = "";
    private ImageSource? cover, appIcon;
    private bool playing, compact;
    private bool trackOnly;
    private TimeSpan position, duration;
    private DateTime positionStamp;
    private int generation;
    private NowPlaying? panel;
    private long panelClosedAt;

    internal MediaWidget(Dispatcher dispatcher, Func<string, (string? Name, ImageSource? Icon)> resolveApp)
    {
        this.dispatcher = dispatcher;
        this.resolveApp = resolveApp;
        hideDelay = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(1400) };
        hideDelay.Tick += (_, _) => { hideDelay.Stop(); ApplyAvailability(false); };
        cardTitle.Foreground = ink;
        WidgetChrome.BindInk(cardSubtitle, ink);
        cardSubtitle.Margin = new Thickness(0, 1, 0, 0);

        // Card: art, scrolling title, source and transport controls on a tint taken from the artwork.
        cardArt = Art(42, 8);
        var controls = cardControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, -4, -2) };
        controls.Children.Add(Control(Glyphs.Previous, 11, 26, "Previous track", item => item.TrySkipPreviousAsync()));
        var play = Control(Glyphs.Play, 12, 26, "Play or pause", item => item.TryTogglePlayPauseAsync());
        cardPlay = (Path)play.Content;
        controls.Children.Add(play);
        controls.Children.Add(Control(Glyphs.Next, 11, 26, "Next track", item => item.TrySkipNextAsync()));
        var lower = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(controls, System.Windows.Controls.Dock.Right);
        lower.Children.Add(controls);
        lower.Children.Add(cardSubtitle);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 2, 0) };
        text.Children.Add(cardTitle);
        text.Children.Add(lower);
        var layout = new DockPanel { LastChildFill = true };
        layout.Children.Add(ArtShadow(cardArt));
        layout.Children.Add(text);
        card = new Border
        {
            Width = 256, Height = 54, CornerRadius = new CornerRadius(15), Background = coverColor, Child = layout,
            Padding = new Thickness(6, 6, 10, 6), Cursor = Cursors.Hand
        };
        WidgetChrome.BindLayer(card, Border.BackgroundProperty, coverColor);
        WidgetChrome.BindCorners(card, 15);
        card.MouseLeftButtonUp += (_, args) => { if (!args.Handled) TogglePanel(); };

        // Compact: the artwork as an app-sized tile, with a small equalizer while playing.
        tileArt = Art(Icons.DockIconSize, 9);
        var tileGrid = new Grid();
        tileGrid.Children.Add(ArtShadow(tileArt));
        equalizer.HorizontalAlignment = HorizontalAlignment.Right;
        equalizer.VerticalAlignment = VerticalAlignment.Bottom;
        equalizer.Margin = new Thickness(0, 0, -3, -3);
        tileGrid.Children.Add(equalizer);
        tile = new Border { Child = tileGrid, Margin = new Thickness(5, 0, 5, 1), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        tile.MouseLeftButtonUp += (_, args) => { if (!args.Handled) TogglePanel(); };

        root.Children.Add(WidgetChrome.Shadowed(card, coverColor,
            new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = .28 }, card: true));
        root.Children.Add(tile);
        root.Margin = new Thickness(4, 0, 4, 0);
        View = root;
        ApplyMode();
        ShowCover(null);
        _ = Connect();
    }

    public FrameworkElement View { get; }

    /// <summary>True while a media session with a title is available.</summary>
    internal bool Active { get; private set; }

    public bool Compact
    {
        get => compact;
        set { if (compact != value) { compact = value; ApplyMode(); } }
    }

    public WidgetKind Kind => WidgetCatalog.Media;
    public bool Available => Active;
    public bool Placed { get; set; }
    public event Action? AvailabilityChanged;
    public event Action<bool>? PopupChanged;

    private TimeSpan Position => playing ? position + (DateTime.Now - positionStamp) : position;

    public void Update(DateTime now) => panel?.Refresh();

    public void Configure(WidgetOptions options)
    {
        if (trackOnly == options.Alternate) return;
        trackOnly = options.Alternate;
        cardControls.Visibility = trackOnly ? Visibility.Collapsed : Visibility.Visible;
        card.Width = trackOnly ? 179 : 256;
    }

    private void ApplyMode()
    {
        card.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        tile.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Theme.Tip(tile, string.IsNullOrEmpty(artist) ? title : $"{title} — {artist}", PlacementMode.Top, 8);
    }

    #region Session

    private async Task Connect()
    {
        try
        {
            // Connecting loads and calls into a Windows service, which takes long enough to hold up the whole dock.
            manager = await Task.Run(async () => await SessionManager.RequestAsync());
            manager.CurrentSessionChanged += (_, _) => dispatcher.BeginInvoke(() => Attach(manager.GetCurrentSession()));
            Attach(manager.GetCurrentSession());
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    private void Attach(Session? next)
    {
        if (session == next) return;
        generation++;
        if (session is { } old)
        {
            old.MediaPropertiesChanged -= PropertiesChanged;
            old.PlaybackInfoChanged -= PlaybackChanged;
            old.TimelinePropertiesChanged -= TimelineChanged;
        }
        session = next;
        SetActive(false);
        if (next is null) return;
        next.MediaPropertiesChanged += PropertiesChanged;
        next.PlaybackInfoChanged += PlaybackChanged;
        next.TimelinePropertiesChanged += TimelineChanged;
        try { (appName, appIcon) = resolveApp(next.SourceAppUserModelId) is var (name, icon) ? (name ?? "", icon) : ("", null); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException) { (appName, appIcon) = ("", null); }
        _ = ReadProperties(next);
        ReadPlayback(next);
        ReadTimeline(next);
    }

    private void PropertiesChanged(Session sender, MediaPropertiesChangedEventArgs args) => dispatcher.BeginInvoke(() => { if (sender == session) _ = ReadProperties(sender); });
    private void PlaybackChanged(Session sender, PlaybackInfoChangedEventArgs args) => dispatcher.BeginInvoke(() => { if (sender == session) ReadPlayback(sender); });
    private void TimelineChanged(Session sender, TimelinePropertiesChangedEventArgs args) => dispatcher.BeginInvoke(() => { if (sender == session) ReadTimeline(sender); });

    private async Task ReadProperties(Session source)
    {
        int request = ++generation;
        try
        {
            var properties = await source.TryGetMediaPropertiesAsync();
            if (request != generation || source != session) return;
            if (properties is null || string.IsNullOrWhiteSpace(properties.Title)) { SetActive(false); return; }
            title = properties.Title.Trim();
            artist = (string.IsNullOrWhiteSpace(properties.Artist) ? properties.AlbumTitle : properties.Artist)?.Trim() ?? "";
            cardTitle.Text = title;
            try { (appName, appIcon) = resolveApp(source.SourceAppUserModelId) is var (name, icon) ? (name ?? "", icon) : ("", null); }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException) { }
            cardSubtitle.Text = artist.Length > 0 ? artist : appName;
            ApplyMode();
            SetActive(true);
            ImageSource? image = null;
            if (properties.Thumbnail is { } thumbnail) image = await Task.Run(() => LoadThumbnail(thumbnail));
            if (request != generation || source != session) return;
            ShowCover(image);
            panel?.Refresh(full: true);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            if (request == generation && source == session) SetActive(false);
        }
    }

    private static async Task<ImageSource?> LoadThumbnail(Windows.Storage.Streams.IRandomAccessStreamReference thumbnail)
    {
        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            using var input = stream.AsStream();
            var memory = new MemoryStream();
            await input.CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 256;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or FileFormatException) { return null; }
    }

    private void ReadPlayback(Session source)
    {
        try
        {
            var info = source.GetPlaybackInfo();
            bool now = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (now != playing) { position = Position; positionStamp = DateTime.Now; }
            playing = now;
            cardPlay.Data = playing ? Glyphs.Pause : Glyphs.Play;
            equalizer.Playing = cardTitle.Endless = playing;
            panel?.Refresh();
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }

    private void ReadTimeline(Session source)
    {
        try
        {
            var timeline = source.GetTimelineProperties();
            duration = timeline.EndTime - timeline.StartTime;
            position = timeline.Position - timeline.StartTime;
            // Windows reports when the position was sampled; extrapolate from that moment.
            var sampled = timeline.LastUpdatedTime.LocalDateTime;
            positionStamp = sampled.Year > 2000 && sampled <= DateTime.Now ? sampled : DateTime.Now;
            panel?.Refresh();
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }

    private void SetActive(bool active)
    {
        if (active)
        {
            hideDelay.Stop();
            ApplyAvailability(true);
        }
        else if (Active && !hideDelay.IsEnabled) hideDelay.Start();
    }

    private void ApplyAvailability(bool active)
    {
        if (Active == active) return;
        Active = active;
        if (!active && panel is not null) panel.Close();
        if (active && Motion.Enabled)
            root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        AvailabilityChanged?.Invoke();
    }

    private void Run(Func<Session, Windows.Foundation.IAsyncOperation<bool>> action)
    {
        if (session is not { } current) return;
        _ = Task.Run(async () =>
        {
            try { await action(current); }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        });
    }

    private void Seek(double fraction)
    {
        if (duration.TotalSeconds < 1) return;
        var target = TimeSpan.FromTicks((long)(duration.Ticks * Math.Clamp(fraction, 0, 1)));
        position = target;
        positionStamp = DateTime.Now;
        long ticks = target.Ticks;
        Run(item => item.TryChangePlaybackPositionAsync(ticks + item.GetTimelineProperties().StartTime.Ticks));
        panel?.Refresh();
    }

    #endregion

    #region Artwork and tint

    private void ShowCover(ImageSource? image)
    {
        cover = image;
        coverColor.Color = image is BitmapSource bitmap ? CoverAccent(bitmap) : DefaultColor;
        ink.Color = timelineRail.Color = ContrastInk(coverColor.Color);
        foreach (var art in new[] { cardArt, tileArt })
        {
            if (image is not null)
            {
                art.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                art.Child = null;
            }
            else
            {
                art.Background = coverColor;
                art.Child = new Path { Data = Glyphs.Note, Fill = ink, Stretch = Stretch.Uniform, Width = art.Width * .42, Height = art.Width * .42 };
            }
        }
        panel?.Refresh(full: true);
    }

    /// <summary>Use the cover's dominant neutral or a recurring accent hue for the flat player.</summary>
    internal static Color CoverAccent(BitmapSource source)
    {
        try
        {
            var small = new TransformedBitmap(source, new ScaleTransform(32.0 / source.PixelWidth, 32.0 / source.PixelHeight));
            var pixels = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int stride = pixels.PixelWidth * 4;
            var data = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(data, stride, 0);
            const int Hues = 24;
            var buckets = new (int Red, int Green, int Blue, int Count)[Hues];
            int white = 0, visible = 0, neutral = 0, neutralLightness = 0;
            for (int index = 0; index < data.Length; index += 4)
            {
                if (data[index + 3] < 128) continue;
                byte b = data[index], g = data[index + 1], r = data[index + 2];
                int maxChannel = Math.Max(r, Math.Max(g, b)), minChannel = Math.Min(r, Math.Min(g, b));
                int chroma = maxChannel - minChannel;
                visible++;
                if (minChannel >= 218 && chroma <= 27) white++;
                if (chroma < 28)
                {
                    neutral++;
                    neutralLightness += (r + g + b) / 3;
                    continue;
                }
                double hue = maxChannel == r ? (g - b) / (double)chroma :
                    maxChannel == g ? 2 + (b - r) / (double)chroma : 4 + (r - g) / (double)chroma;
                int bin = ((int)Math.Round(hue * Hues / 6) + Hues) % Hues;
                ref var bucket = ref buckets[bin];
                bucket.Red += r;
                bucket.Green += g;
                bucket.Blue += b;
                bucket.Count++;
            }
            if (visible == 0) return DefaultColor;
            if (white * 2 > visible) return Colors.White;
            Color selected = DefaultColor;
            double best = 0;
            foreach (var bucket in buckets)
            {
                if (bucket.Count < Math.Max(3, visible / 100)) continue;
                var color = Color.FromRgb((byte)(bucket.Red / bucket.Count), (byte)(bucket.Green / bucket.Count), (byte)(bucket.Blue / bucket.Count));
                int max = Math.Max(color.R, Math.Max(color.G, color.B)), min = Math.Min(color.R, Math.Min(color.G, color.B));
                double chroma = (max - min) / 255.0;
                double score = Math.Sqrt(bucket.Count) * chroma * (.45 + max / 255.0);
                if (score <= best) continue;
                selected = color;
                best = score;
            }
            if (best == 0)
            {
                if (neutral == 0) return DefaultColor;
                byte gray = (byte)(neutralLightness / neutral);
                return Color.FromRgb(gray, gray, gray);
            }
            int peak = Math.Max(selected.R, Math.Max(selected.G, selected.B));
            int floor = Math.Min(selected.R, Math.Min(selected.G, selected.B));
            double value = Math.Clamp(peak, 184, 248);
            double saturation = Math.Max(.64, (peak - floor) / (double)peak);
            byte Channel(byte component) => (byte)Math.Round(value * (1 - saturation * (peak - component) / (peak - floor)));
            return Color.FromRgb(Channel(selected.R), Channel(selected.G), Channel(selected.B));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or InvalidOperationException) { return DefaultColor; }
    }

    internal static Color ContrastInk(Color background)
    {
        double luminance = .2126 * background.ScR + .7152 * background.ScG + .0722 * background.ScB;
        return (luminance + .05) / .05 >= 1.05 / (luminance + .05) ? Colors.Black : Colors.White;
    }

    private static Border Art(double size, double radius) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(radius), ClipToBounds = true
    };

    private Grid ArtShadow(Border art) => WidgetChrome.Shadowed(art, coverColor,
        new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = .35 });

    #endregion

    #region Expanded panel

    private void TogglePanel()
    {
        if (panel is not null) { panel.Close(); return; }
        // A press on the widget dismisses the panel as an outside click; its release must not reopen it.
        if (!Active || Environment.TickCount64 - panelClosedAt < 400) return;
        panel = new NowPlaying(this, compact ? tile : card);
        panel.Closing += () => panelClosedAt = Environment.TickCount64;
        panel.Closed += () => { panel = null; panelClosedAt = Environment.TickCount64; PopupChanged?.Invoke(false); };
        PopupChanged?.Invoke(true);
        panel.Open();
    }

    private sealed class NowPlaying
    {
        private readonly MediaWidget owner;
        private readonly WidgetPanel panel;
        private readonly Border art;
        private readonly Marquee title = new(16, FontWeights.Bold);
        private readonly TextBlock artist = Theme.Label("", 13);
        private readonly Image source = new() { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 2, 0, 0) };
        private readonly TextBlock elapsed = Theme.Label("", 11.5, true), remaining = Theme.Label("", 11.5, true);
        private readonly Grid track = new() { Height = 16, Margin = new Thickness(10, 0, 10, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        private readonly Border fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(3), Height = 5 };
        private readonly Border rail = new() { CornerRadius = new CornerRadius(3), Height = 5 };
        private readonly Path play;
        private bool dragging;

        internal event Action? Closed { add => panel.Closed += value; remove => panel.Closed -= value; }
        internal event Action? Closing { add => panel.Closing += value; remove => panel.Closing -= value; }

        internal NowPlaying(MediaWidget owner, FrameworkElement anchor)
        {
            this.owner = owner;
            title.Foreground = artist.Foreground = owner.ink;
            artist.Margin = new Thickness(0, 3, 0, 0);
            elapsed.Foreground = remaining.Foreground = fill.Background = owner.ink;
            rail.Background = owner.timelineRail;
            elapsed.FontFamily = remaining.FontFamily = Theme.UiFont;
            elapsed.MinWidth = remaining.MinWidth = 34;
            remaining.TextAlignment = TextAlignment.Right;

            art = Art(76, 12);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
            words.Children.Add(title);
            words.Children.Add(artist);
            var header = new DockPanel { LastChildFill = true };
            header.Children.Add(art);
            DockPanel.SetDock(source, System.Windows.Controls.Dock.Right);
            header.Children.Add(source);
            header.Children.Add(words);

            track.Children.Add(rail);
            track.Children.Add(fill);
            track.MouseEnter += (_, _) => Thicken(7);
            track.MouseLeave += (_, _) => { if (!dragging) Thicken(5); };
            track.MouseLeftButtonDown += (_, args) => { dragging = true; track.CaptureMouse(); Scrub(args); args.Handled = true; };
            track.MouseMove += (_, args) => { if (dragging) Scrub(args); };
            track.MouseLeftButtonUp += (_, args) =>
            {
                if (!dragging) return;
                dragging = false;
                track.ReleaseMouseCapture();
                owner.Seek(args.GetPosition(track).X / Math.Max(1, track.ActualWidth));
                Thicken(track.IsMouseOver ? 7 : 5);
                args.Handled = true;
            };
            var timeline = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 16, 0, 0) };
            DockPanel.SetDock(elapsed, System.Windows.Controls.Dock.Left);
            DockPanel.SetDock(remaining, System.Windows.Controls.Dock.Right);
            timeline.Children.Add(elapsed);
            timeline.Children.Add(remaining);
            timeline.Children.Add(track);

            var transport = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            transport.Children.Add(owner.Control(Glyphs.Previous, 22, 52, "Previous track", item => item.TrySkipPreviousAsync()));
            var toggle = owner.Control(Glyphs.Play, 24, 60, "Play or pause", item => item.TryTogglePlayPauseAsync());
            play = (Path)toggle.Content;
            transport.Children.Add(toggle);
            transport.Children.Add(owner.Control(Glyphs.Next, 22, 52, "Next track", item => item.TrySkipNextAsync()));
            foreach (Button button in transport.Children) { button.Height = 46; button.Margin = new Thickness(6, 0, 6, 0); }

            var content = new StackPanel { Margin = new Thickness(18, 18, 18, 12) };
            content.Children.Add(header);
            content.Children.Add(timeline);
            content.Children.Add(transport);

            panel = new WidgetPanel(anchor, content, 360, owner.coverColor);
            Refresh(full: true);
        }

        internal void Open() => panel.Open();
        internal void Close() => panel.Close();

        internal void Refresh(bool full = false)
        {
            if (full)
            {
                title.Text = owner.title;
                artist.Text = owner.artist.Length > 0 ? owner.artist : owner.appName;
                source.Source = owner.appIcon;
                source.Visibility = owner.appIcon is null ? Visibility.Collapsed : Visibility.Visible;
                if (owner.cover is { } image) { art.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill }; art.Child = null; }
                else
                {
                    art.Background = owner.coverColor;
                    art.Child = new Path { Data = Glyphs.Note, Fill = owner.ink, Stretch = Stretch.Uniform, Width = 30, Height = 30 };
                }
            }
            play.Data = owner.playing ? Glyphs.Pause : Glyphs.Play;
            bool timed = owner.duration.TotalSeconds >= 1;
            elapsed.Visibility = remaining.Visibility = track.Visibility = timed ? Visibility.Visible : Visibility.Hidden;
            if (!timed || dragging) return;
            var now = TimeSpan.FromTicks(Math.Clamp(owner.Position.Ticks, 0, owner.duration.Ticks));
            Show(now);
        }

        private void Show(TimeSpan now)
        {
            elapsed.Text = Format(now);
            remaining.Text = "-" + Format(owner.duration - now);
            fill.Width = Math.Max(fill.Height, track.ActualWidth * now.Ticks / Math.Max(1, owner.duration.Ticks));
        }

        private void Scrub(MouseEventArgs args)
        {
            double fraction = Math.Clamp(args.GetPosition(track).X / Math.Max(1, track.ActualWidth), 0, 1);
            Show(TimeSpan.FromTicks((long)(owner.duration.Ticks * fraction)));
        }

        private void Thicken(double height)
        {
            var length = TimeSpan.FromMilliseconds(Motion.Enabled ? 140 : 0);
            rail.BeginAnimation(FrameworkElement.HeightProperty, new DoubleAnimation(height, length));
            fill.BeginAnimation(FrameworkElement.HeightProperty, new DoubleAnimation(height, length));
        }

        private static string Format(TimeSpan time) => time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }

    #endregion

    private Button Control(Geometry glyph, double size, double width, string name, Func<Session, Windows.Foundation.IAsyncOperation<bool>> action)
    {
        var icon = new Path
        {
            Data = glyph, Fill = ink, Stroke = ink, StrokeThickness = size / 9, StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform, Height = size, Width = size * 1.35
        };
        var button = Theme.Button(icon, name, ButtonLook.Pill);
        button.Width = width;
        button.Height = size + 10;
        button.Margin = new Thickness(0);
        button.Padding = new Thickness(0);
        button.Click += (_, _) => Run(action);
        return button;
    }

    internal static class Glyphs
    {
        internal static readonly Geometry Play = Freeze("M0,0 L0,16 L13,8 Z");
        internal static readonly Geometry Pause = Freeze("M0,0 H4.5 V16 H0 Z M8.5,0 H13 V16 H8.5 Z");
        internal static readonly Geometry Previous = Freeze("M11,0 L11,14 L4,7 Z M18,0 L18,14 L11,7 Z");
        internal static readonly Geometry Next = Freeze("M0,0 L0,14 L7,7 Z M7,0 L7,14 L14,7 Z");
        internal static readonly Geometry Note = Freeze("M6,2 L16,0 L16,11.5 A2.6,2.2 0 1 1 14,9.4 L14,3.4 L8,4.6 L8,13.5 A2.6,2.2 0 1 1 6,11.4 Z");

        private static Geometry Freeze(string data)
        {
            var geometry = Geometry.Parse(data);
            geometry.Freeze();
            return geometry;
        }
    }


}
