using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Midna;

internal sealed class SearchClipboard : IDisposable
{
    private sealed record Entry(string Id, string Name, string? Text, string[]? Files, byte[]? Image, bool Pinned = false)
    {
        internal string Format => Image is not null ? "Image" : Files is not null ? "Files" : "Text";
    }
    private readonly List<Entry> entries = [];
    private readonly HwndSource listener;
    private readonly Func<string[]> ignore;
    private bool encoding, disposed;
    private readonly string pinsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Midna", "clipboard-pins.dat");
    private static readonly uint Excluded = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint History = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint Password = RegisterClipboardFormat("Clipboard Viewer Ignore");
    internal event Action? Changed;

    internal SearchClipboard(Func<string[]> ignore)
    {
        this.ignore = ignore;
        try
        {
            if (File.Exists(pinsFile)) entries.AddRange((JsonSerializer.Deserialize<Entry[]>(ProtectedData.Unprotect(
                File.ReadAllBytes(pinsFile), null, DataProtectionScope.CurrentUser)) ?? [])
                .Where(entry => entry.Pinned).Take(16));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or CryptographicException) { }
        listener = new(new HwndSourceParameters("Midna clipboard") { ParentWindow = new nint(-3) });
        listener.AddHook(OnMessage);
        AddClipboardFormatListener(listener.Handle);
    }

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x031D) Capture();
        return 0;
    }

    private async void Capture()
    {
        var ignored = ignore();
        if (IsClipboardFormatAvailable(Excluded) || IsClipboardFormatAvailable(Password) ||
            PrivateOwner(GetClipboardOwner(), ignored) || PrivateOwner(Native.GetForegroundWindow(), ignored) || !AllowsHistory()) return;
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null) return;
            Entry? entry = null;
            string id = Guid.NewGuid().ToString("N");
            if (data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 and <= 64 } files)
                entry = new(id, Path.GetFileName(files[0]) + (files.Length > 1 ? $" and {files.Length - 1} more" : ""), null, files, null);
            else if (data.GetData(DataFormats.UnicodeText) is string { Length: > 0 and <= 65536 } value)
            {
                string title = value.Length > 140 ? value[..140] + "…" : value;
                entry = new(id, title.Replace('\r', ' ').Replace('\n', ' '), value, null, null);
            }
            else if (!encoding && data.GetData(DataFormats.Bitmap) is BitmapSource image &&
                (long)image.PixelWidth * image.PixelHeight <= 4_000_000)
            {
                uint sequence = GetClipboardSequenceNumber();
                string name = $"Image · {image.PixelWidth} × {image.PixelHeight}";
                if (!image.IsFrozen)
                {
                    if (!image.CanFreeze) return;
                    image.Freeze();
                }
                byte[]? encoded;
                encoding = true;
                try { encoded = await Task.Run(() => EncodeImage(image)); }
                finally { encoding = false; }
                if (encoded is not null && sequence == GetClipboardSequenceNumber() && !disposed)
                    entry = new(id, name, null, null, encoded);
            }
            if (entry is null) return;
            var previous = entries.FindIndex(item => item.Text == entry.Text &&
                (item.Files ?? []).SequenceEqual(entry.Files ?? []) && (item.Image ?? []).SequenceEqual(entry.Image ?? []));
            if (previous >= 0)
            {
                entry = entries[previous];
                entries.RemoveAt(previous);
            }
            entries.Insert(0, entry);
            int count = 0, bytes = 0;
            entries.RemoveAll(item => !item.Pinned && (++count > 60 || (bytes += item.Image?.Length ?? 0) > 12_000_000));
            Changed?.Invoke();
        }
        catch (Exception error) when (error is COMException or ExternalException or ArgumentException or InvalidOperationException or NotSupportedException) { }
    }

    private static byte[]? EncodeImage(BitmapSource image)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
        return stream.Length <= 2_000_000 ? stream.ToArray() : null;
    }

    internal LauncherEntry[] Results() => entries.OrderByDescending(item => item.Pinned)
        .Select(item => new LauncherEntry(item.Name, item.Text is not null ? item.Text[..Math.Min(item.Text.Length, 8192)] :
            item.Files is not null ? string.Join("  ·  ", item.Files) : "Clipboard image", item.Id, item.Pinned ? "Pinned" : "Clipboard",
            item.Format))
        .ToArray();

    internal FilePreviewMessage Preview(long session, string id)
    {
        var item = entries.Find(entry => entry.Id == id);
        return new(session, "search-clipboard-preview-result", Title: id, Kind: item?.Format ?? "",
            Text: item?.Text, Image: item?.Image, Paths: item?.Files);
    }

    internal bool Use(string id, string command)
    {
        int index = entries.FindIndex(item => item.Id == id);
        if (command == "clear")
        {
            entries.RemoveAll(item => !item.Pinned);
            Changed?.Invoke();
            return true;
        }
        if (index < 0) return false;
        var item = entries[index];
        try
        {
            if (command == "copy")
            {
                if (item.Text is not null) Clipboard.SetText(item.Text);
                else if (item.Files is not null) Clipboard.SetDataObject(new DataObject(DataFormats.FileDrop, item.Files), true);
                else if (item.Image is not null)
                {
                    using var stream = new MemoryStream(item.Image);
                    Clipboard.SetImage(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
                }
                return true;
            }
            if (command is not ("pin" or "delete") ||
                command == "pin" && !item.Pinned && entries.Count(entry => entry.Pinned) >= 16) return false;
            if (item.Pinned || command == "pin")
            {
                var pins = entries.Where(entry => entry.Pinned && entry.Id != id).ToList();
                if (!item.Pinned && command == "pin") pins.Add(item with { Pinned = true });
                Directory.CreateDirectory(Path.GetDirectoryName(pinsFile)!);
                string temporary = pinsFile + ".tmp";
                File.WriteAllBytes(temporary, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(pins),
                    null, DataProtectionScope.CurrentUser));
                File.Move(temporary, pinsFile, overwrite: true);
            }
            if (command == "delete") entries.RemoveAt(index);
            else entries[index] = item with { Pinned = !item.Pinned };
            Changed?.Invoke();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or InvalidOperationException or CryptographicException) { return false; }
    }

    internal static bool PrivateOwner(nint window, string[]? custom = null)
    {
        Native.GetWindowThreadProcessId(window, out uint id);
        if (id == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)id);
            string name = process.ProcessName;
            return custom?.Any(entry => name.Equals(Path.GetFileNameWithoutExtension(entry), StringComparison.OrdinalIgnoreCase)) == true ||
                name.Contains("keepass", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("1password", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("bitwarden", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("dashlane", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("lastpass", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("protonpass", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("enpass", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("passwordsafe", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static string ReadSnippetText()
    {
        if (IsClipboardFormatAvailable(Excluded) || IsClipboardFormatAvailable(Password) ||
            PrivateOwner(GetClipboardOwner()) || !AllowsHistory() || !OpenClipboard(0)) return "";
        try
        {
            nint handle = GetClipboardData(13);
            if (handle == 0 || GlobalSize(handle) is < 2 or > 8194) return "";
            nint data = GlobalLock(handle);
            if (data == 0) return "";
            try { return Marshal.PtrToStringUni(data, (int)GlobalSize(handle) / 2).Split('\0', 2)[0]; }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    private static bool AllowsHistory()
    {
        if (!IsClipboardFormatAvailable(History)) return true;
        if (!OpenClipboard(0)) return false;
        try
        {
            nint handle = GetClipboardData(History);
            if (handle == 0 || GlobalSize(handle) < sizeof(int)) return false;
            nint data = GlobalLock(handle);
            if (data == 0) return false;
            try { return Marshal.ReadInt32(data) != 0; }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    public void Dispose()
    {
        disposed = true;
        RemoveClipboardFormatListener(listener.Handle);
        listener.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint handle);
}
