using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Midna.Settings;

public sealed partial class LauncherWindow
{
    private bool clipboardLayout;
    private string? clipboardPreviewId;
    private CancellationTokenSource? clipboardPreviewRequest;

    private void SetClipboardLayout(bool active)
    {
        if (clipboardLayout == active) return;
        clipboardLayout = active;
        ClipboardPane.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ClipboardPreviewColumn.Width = active ? new GridLength(1.15, GridUnitType.Star) : new GridLength(0);
        ScopeName.Text = (active ? LauncherScope.Clipboard : scope).ToString();
        if (!active)
        {
            clipboard = [];
            clipboardLoaded = clipboardRequested = false;
            SendToShell?.Invoke(new(searchSession, "search-clipboard-stop"));
            UpdateClipboardPreview(null);
        }
    }

    private void UpdateClipboardPreview(LauncherResult? item)
    {
        if (!clipboardLayout || item?.IsClipboard != true) item = null;
        ClipboardPinGlyph.Visibility = item?.Kind == LauncherKind.Pinned ? Visibility.Visible : Visibility.Collapsed;
        if (clipboardPreviewId == item?.Target) return;
        clipboardPreviewRequest?.Cancel();
        clipboardPreviewId = item?.Target;
        ClipboardPreviewGlyph.Glyph = item?.Glyph ?? "\uE77F";
        ClipboardPreviewTitle.Text = item?.ClipboardFormat switch
        {
            "Image" => item.Name,
            "Files" => "Copied files",
            "Text" => "Copied text",
            _ => "Preview"
        };
        ClipboardPreviewScroll.ChangeView(null, 0, null, disableAnimation: true);
        ClipboardPreviewScroll.Visibility = ClipboardPreviewImage.Visibility = Visibility.Collapsed;
        ClipboardPreviewImage.Source = null;
        ClipboardPreviewText.Text = "";
        ClipboardPreviewEmpty.Text = item is null ? "Select an item to preview" : "Loading preview…";
        ClipboardPreviewEmpty.Visibility = Visibility.Visible;
        if (item is not null && SendToShell is not null) _ = RequestClipboardPreview(item.Target);
    }

    private async Task RequestClipboardPreview(string id)
    {
        using var request = new CancellationTokenSource();
        clipboardPreviewRequest = request;
        try
        {
            await Task.Delay(90, request.Token);
            SendToShell?.Invoke(new(searchSession, "search-clipboard-preview", Text: id));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (clipboardPreviewRequest == request) clipboardPreviewRequest = null; }
    }

    private async Task ShowClipboardPreview(FilePreviewMessage message)
    {
        bool IsCurrent() => visible && clipboardLayout && message.Id == searchSession && message.Title == clipboardPreviewId;
        if (!IsCurrent()) return;
        if (message.Kind == "Image" && message.Image is { Length: > 0 } image)
        {
            try
            {
                using var stream = new MemoryStream(image, writable: false);
                using var random = stream.AsRandomAccessStream();
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(random);
                if (!IsCurrent()) return;
                ClipboardPreviewImage.Source = bitmap;
                ClipboardPreviewImage.Visibility = Visibility.Visible;
                ClipboardPreviewEmpty.Visibility = Visibility.Collapsed;
                return;
            }
            catch (COMException) { }
        }
        else if (message.Kind is "Text" or "Files")
        {
            ClipboardPreviewText.Text = message.Paths is { } paths ? string.Join("\n", paths) : message.Text ?? "";
            ClipboardPreviewScroll.Visibility = Visibility.Visible;
            ClipboardPreviewEmpty.Visibility = Visibility.Collapsed;
            return;
        }
        if (IsCurrent()) ClipboardPreviewEmpty.Text = "Preview unavailable";
    }
}
