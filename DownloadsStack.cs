using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Midna;

internal sealed class DownloadsStack : Overlay
{
    private readonly Preferences preferences;
    private readonly FilePreview preview = new();
    private readonly DispatcherTimer hold = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly ListBox files = new() { Template = Theme.PopupList, BorderThickness = new Thickness(0) };
    private readonly TextBlock status = Theme.Label("", 12);
    private readonly TextBlock hint = Theme.Label("", 11);
    private readonly TextBlock title = Theme.Label("Downloads", 17, true);
    private readonly TextBlock folderGlyph = Theme.Symbol("\uE838", 15, Theme.Text);
    private readonly Border frame;
    private readonly Button openFolder;
    private CancellationTokenSource? pending;
    private string[] paths = [];
    private string? folder;
    private Key heldKey;
    private bool closing;

    internal DownloadsStack(Preferences preferences) : base("Downloads stack", true)
    {
        this.preferences = preferences;
        files.Padding = new Thickness(0);
        files.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        files.Resources["MidnaPopupScrollBar"] = Theme.PopupScrollBar;
        var header = new DockPanel { Margin = new Thickness(3, 0, 0, 11), Height = 32 };
        openFolder = Theme.Button(folderGlyph, "Open Downloads folder", ButtonLook.Rounded);
        openFolder.Width = 34;
        openFolder.Click += (_, _) => { if (folder is { } path) Open(path); };
        DockPanel.SetDock(openFolder, System.Windows.Controls.Dock.Right);
        header.Children.Add(openFolder);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        files.MouseDoubleClick += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(files, source) is ListBoxItem item)
                Open((string)item.Tag);
        };
        files.SelectionChanged += (_, _) => { if (heldKey != Key.None && !preview.IsShowing) hold.Stop(); };
        var list = new Grid();
        list.Children.Add(files);
        status.HorizontalAlignment = HorizontalAlignment.Center;
        status.VerticalAlignment = VerticalAlignment.Center;
        list.Children.Add(status);
        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(list, 1);
        Grid.SetRow(hint, 2);
        panel.Children.Add(header);
        panel.Children.Add(list);
        hint.Margin = new Thickness(7, 10, 5, 2);
        panel.Children.Add(hint);
        frame = new Border { Padding = new Thickness(12), Child = panel, CornerRadius = new CornerRadius(20) };
        Content = frame;
        hold.Tick += (_, _) =>
        {
            hold.Stop();
            if (files.IsKeyboardFocusWithin && Keyboard.IsKeyDown(heldKey)) ShowSelected();
        };
        PreviewKeyDown += HandleKeyDown;
        PreviewKeyUp += (_, args) =>
        {
            if (args.Key != heldKey) return;
            heldKey = Key.None;
            hold.Stop();
            DismissPreview();
            args.Handled = true;
        };
        Deactivated += (_, _) => ClosePanel();
        Closing += (_, args) =>
        {
            if (!IsVisible) return;
            args.Cancel = true;
            Dispatcher.BeginInvoke(Dismiss);
        };
        Closed += (_, _) => preview.Close();
    }

    internal void Toggle(FrameworkElement anchor)
    {
        if (IsVisible) { ClosePanel(); return; }
        if (PopupDismissal.ElementBounds(anchor) is not { } bounds) return;
        var monitor = Native.MonitorFromPoint(new Native.Point(bounds.Left, bounds.Top), 2);
        var display = Native.Displays().FirstOrDefault(item => item.Handle == monitor);
        if (display is null) return;
        int width = Math.Min(display.Pixels(382), display.Bounds.Width);
        int height = Math.Min(display.Pixels(354), Math.Max(display.Pixels(120), bounds.Top - display.Bounds.Top - display.Pixels(7)));
        int left = Math.Clamp((bounds.Left + bounds.Right - width) / 2, display.Bounds.Left, display.Bounds.Right - width);
        int top = Math.Max(display.Bounds.Top, bounds.Top - height - display.Pixels(7));
        var rect = new Native.Rect(left, top, left + width, top + height);
        folder = null;
        paths = [];
        files.Items.Clear();
        openFolder.IsEnabled = false;
        files.Visibility = Visibility.Hidden;
        status.Visibility = Visibility.Visible;
        status.Foreground = hint.Foreground = Theme.Muted;
        title.Foreground = folderGlyph.Foreground = Theme.Text;
        openFolder.Template = Theme.ButtonTemplate(ButtonLook.Rounded);
        status.Text = "Loading Downloads…";
        hint.Text = preferences.HoldFilePreview
            ? $"Enter to open  ·  Hold {KeyInterop.KeyFromVirtualKey(preferences.FilePreviewKey)} to preview"
            : "Enter to open";
        frame.Background = Theme.PopupSurface;
        files.Background = Brushes.Transparent;
        files.Resources["MidnaListHover"] = Theme.PopupItem;
        files.Resources["MidnaListSelection"] = Theme.PopupSelection;
        files.Resources["MidnaListScrollThumb"] = Theme.Muted;
        files.Resources["MidnaListFocus"] = Theme.PopupFocus;
        files.Resources["MidnaListSelectedText"] = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : Theme.Text;
        files.Resources["MidnaListText"] = Theme.Text;
        Place(rect);
        Native.AllowActivation(Native.Handle(this), true);
        Show();
        Place(rect);
        Activate();
        WidgetPanel.AnimateOpening(frame);
        pending = new CancellationTokenSource();
        _ = Load(pending.Token);
    }

    private async Task Load(CancellationToken token)
    {
        string? directory = null;
        string[] entries;
        try
        {
            (directory, entries) = await Task.Run(() =>
            {
                var path = KnownFolder();
                if (path is null) return (null, Array.Empty<string>());
                var recent = new DirectoryInfo(path).EnumerateFiles()
                    .Select(file => { token.ThrowIfCancellationRequested(); return file; })
                    .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Take(24).Select(file => file.FullName).ToArray();
                return ((string?)path, recent);
            }, token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { entries = []; }
        if (token.IsCancellationRequested) return;
        folder = directory;
        paths = entries;
        openFolder.IsEnabled = folder is not null;
        foreach (string path in entries)
        {
            var label = Theme.Label(Path.GetFileName(path), 13);
            label.ClearValue(TextBlock.ForegroundProperty);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.VerticalAlignment = VerticalAlignment.Center;
            var row = new DockPanel { MinHeight = 23 };
            var icon = Theme.Symbol(FileGlyph(path), 14, Theme.Muted);
            icon.ClearValue(TextBlock.ForegroundProperty);
            icon.Margin = new Thickness(0, 0, 11, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
            row.Children.Add(label);
            files.Items.Add(new ListBoxItem
            {
                Content = row, Tag = path, Padding = new Thickness(8, 4, 8, 4),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Template = Theme.PopupListItem, FocusVisualStyle = null,
                ToolTip = label.Text
            });
        }
        if (files.Items.Count == 0)
        {
            status.Text = folder is null ? "Downloads is unavailable" : "No files in Downloads";
            return;
        }
        status.Visibility = Visibility.Collapsed;
        files.Visibility = Visibility.Visible;
        files.SelectedIndex = 0;
        if (IsActive) ((ListBoxItem)files.Items[0]).Focus();
    }

    private static string FileGlyph(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".heic" or ".svg" => "\uEB9F",
        ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" => "\uE714",
        ".zip" or ".rar" or ".7z" => "\uF012",
        ".pdf" => "\uEA90",
        ".exe" or ".msi" or ".msix" or ".appx" => "\uE74C",
        _ => "\uE8A5"
    };

    private void HandleKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            if (heldKey != Key.None || preview.IsShowing) { hold.Stop(); heldKey = Key.None; DismissPreview(); }
            else ClosePanel();
            args.Handled = true;
            return;
        }
        if (files.SelectedIndex < 0 || !files.IsKeyboardFocusWithin) return;
        if (preferences.HoldFilePreview && args.Key == KeyInterop.KeyFromVirtualKey(preferences.FilePreviewKey) && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (heldKey == Key.None && !args.IsRepeat)
            {
                heldKey = args.Key;
                hold.Start();
            }
            args.Handled = true;
        }
        else if (args.Key == Key.Enter)
        {
            Open(paths[files.SelectedIndex]);
            args.Handled = true;
        }
        else if (preview.IsShowing && args.Key == Key.Tab &&
            Path.GetExtension(paths[files.SelectedIndex]).Equals(".md", StringComparison.OrdinalIgnoreCase))
        {
            if (!args.IsRepeat) preview.ToggleSource();
            args.Handled = true;
        }
        else if (preview.IsShowing && args.Key is Key.Left or Key.Right)
        {
            int index = Math.Clamp(files.SelectedIndex + (args.Key == Key.Left ? -1 : 1), 0, paths.Length - 1);
            if (index != files.SelectedIndex)
            {
                files.SelectedIndex = index;
                files.ScrollIntoView(files.SelectedItem);
                ((ListBoxItem)files.SelectedItem).Focus();
                ShowSelected();
            }
            args.Handled = true;
        }
        else if (heldKey != Key.None)
        {
            hold.Stop();
            DismissPreview();
        }
    }

    /// <summary>Closes Quick Look and leaves keyboard focus on the file it was showing.</summary>
    private void DismissPreview()
    {
        preview.Dismiss();
        if (!IsVisible || closing || files.SelectedItem is not ListBoxItem selected) return;
        files.ScrollIntoView(selected);
        if (!IsActive) Activate();
        selected.Focus();
    }

    private void ShowSelected()
    {
        int index = files.SelectedIndex;
        if (index >= 0)
        {
            string path = paths[index];
            // Keep the file Quick Look is showing in view behind it.
            files.ScrollIntoView(files.SelectedItem);
            preview.Present(path, Native.Handle(this), index, paths.Length, () => Open(path), DismissPreview);
        }
    }

    private void Open(string path)
    {
        Dismiss();
        DesktopApps.Launch(path);
    }

    internal void Dismiss()
    {
        closing = true;
        if (IsVisible) Hide();
        frame.BeginAnimation(OpacityProperty, null);
        CancelPreview();
        closing = false;
    }

    private void ClosePanel()
    {
        if (!IsVisible || closing) return;
        closing = true;
        CancelPreview();
        WidgetPanel.AnimateClosing(frame, () => { if (closing) Dismiss(); });
    }

    private void CancelPreview()
    {
        heldKey = Key.None;
        hold.Stop();
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
        preview.Dismiss();
    }

    internal static string? KnownFolder()
    {
        Guid id = new("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(ref id, 0x4000, 0, out nint path);
        try { return result >= 0 ? Marshal.PtrToStringUni(path) : null; }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, nint token, out nint path);
}
