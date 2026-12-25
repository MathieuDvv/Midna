using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace Midna;

internal sealed class Preferences
{
    public bool AutoHideDock { get; set; }
    public bool HideNativeTaskbar { get; set; } = true;
    public bool LowMemoryMode { get; set; }
    public bool GamingModeEnabled { get; set; }
    public bool CaptureFsrEnabled { get; set; }
    public bool CaptureReflexEnabled { get; set; }
    public bool CaptureFrameGenerationEnabled { get; set; }
    public string GamingModeGames { get; set; } = "";
    public string GamingModeCloseApps { get; set; } = GamingModeOptions.DefaultCloseApps;
    /// <summary>While a game runs: a faster power mode, a higher game priority, and quieter Midna background work.</summary>
    public bool GamingModeBoost { get; set; } = true;
    public string GamingModeLowerApps { get; set; } = GamingBoostOptions.DefaultLowerApps;
    public bool PerformanceOverlay { get; set; }
    public bool PerformanceOverlayFrameRate { get; set; } = true;
    public int PerformanceOverlayCorner { get; set; }
    public string PerformanceOverlayHotkey { get; set; } = OverlayShortcutChoice.Default;
    /// <summary>Widgets in the dock, in order. Each kind appears at most once.</summary>
    public List<WidgetPlacement> Widgets { get; set; } = [new() { Id = WidgetCatalog.Media.Id }];
    public bool HideOnbunIsland { get; set; } = true;
    // Settings from WinOS 2, read once and folded into Widgets.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ClockWidget { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? MediaWidget { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? MediaCompact { get; set; }
    public bool Magnification { get; set; } = true;
    /// <summary>How opaque Midna's Acrylic is, from 0 (most transparent) to 100 (the original look).</summary>
    public int AcrylicOpacity { get; set; } = 100;
    /// <summary>Lock Screen in the Midna menu shows Midna's lock screen instead of the Windows one.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("WinOSLockScreen")]
    public bool MidnaLockScreen { get; set; } = true;
    /// <summary>Win+L opens the Midna lock screen; Windows' own lock is off while Midna runs.</summary>
    public bool ReplaceWindowsLock { get; set; }
    /// <summary>Up to two widgets in the middle of the lock screen, top first.</summary>
    public List<string> LockScreenWidgets { get; set; } = ["calendar", "battery"];
    public List<DesktopWidgetPlacement> DesktopWidgets { get; set; } = [];
    public List<DockGroup> Groups { get; set; } = [];
    public List<string> DockOrder { get; set; } = [];
    public int Version { get; set; }
    public bool WindowsKeyOpensMenu { get; set; } = true;
    public bool HoldFilePreview { get; set; } = true;
    public int FilePreviewKey { get; set; } = 0x20;
    /// <summary>Lights the likely next keys on a CHERRY MX-LP 2.1 while typing.</summary>
    public bool KeyboardAssistant { get; set; }
    public bool KeyboardCompleteWithTab { get; set; }
    public bool KeyboardCorrectWords { get; set; }
    /// <summary>Lights the keys of Midna's shortcuts while Alt or Ctrl+Alt is held.</summary>
    public bool KeyboardShortcutMap { get; set; }
    /// <summary>Shows progress, volume and spaces on Insert, Delete, Page Up and Page Down, which switch spaces with Alt.</summary>
    public bool KeyboardBar { get; set; }
    /// <summary>Plays a turning heart on the left side of the keyboard while nobody types.</summary>
    public bool KeyboardHeart { get; set; }
    public bool ShowDownloadsStack { get; set; } = true;
    public bool CompactMenuBar { get; set; }
    /// <summary>The menu bar clock shows the volume, spaces, the focus timer and Rupee for a moment when they change.</summary>
    public bool ClockFeedback { get; set; } = true;
    public bool SearchEnabled { get; set; } = true;
    public bool SearchInMenuBar { get; set; } = true;
    public bool CaptureInMenuBar { get; set; }
    public string SearchHotkey { get; set; } = SearchShortcutChoice.Default;
    public bool RupeeEnabled { get; set; } = true;
    public bool RupeeInMenuBar { get; set; } = true;
    /// <summary>Shows a push-to-talk microphone in the Rupee composer.</summary>
    public bool RupeeVoice { get; set; } = true;
    /// <summary>Midna arranges windows side by side on every display and space.</summary>
    public bool TileWindows { get; set; } = true;
    /// <summary>Alt shortcuts that focus, move and resize arranged windows and switch spaces.</summary>
    public bool WindowShortcuts { get; set; } = true;
    /// <summary>Ctrl+Alt shortcuts and a Snap menu, for when Midna isn't arranging windows itself.</summary>
    public bool WindowSnapping { get; set; } = true;
    /// <summary>A folder, such as one in OneDrive, that receives a backup each day; empty turns daily backups off.</summary>
    public string BackupFolder { get; set; } = "";
    public int MenuBarStartIcon { get; set; }
    public string RupeeModelId { get; set; } = RupeeModel.Default;
    public int MenuBarTextColor { get; set; }
    public bool UseGeistSans { get; set; }
    public List<string> HiddenTrayItems { get; set; } = [];
    public List<string> VisibleTrayItems { get; set; } = [];
    /// <summary>Keeps every tray icon behind the arrow until it is pinned, so new background apps don't crowd the bar.</summary>
    public bool HideNewTrayItems { get; set; }
    public List<string> TrayOrder { get; set; } = [];
    public bool ParsecAlwaysOnTop { get; set; }
    public int ParsecLockedWidth { get; set; }
    public int ParsecLockedHeight { get; set; }
    /// <summary>Names given to capture cards, by Windows device id, such as "Switch 2".</summary>
    public Dictionary<string, string> CaptureNames { get; set; } = [];
    /// <summary>Where Parsec streams and capture card viewers were last left, by "parsec:"/"capture:" and window title.</summary>
    public Dictionary<string, StreamPlacement> StreamPlacements { get; set; } = [];
    public List<string> OverlayApps { get; set; } = ["onbun"];
    public List<PinnedApp> Pins { get; set; } =
    [
        new("Files", "explorer.exe", "explorer", "\uE8B7", "#2F7BF6"),
        new("Microsoft Edge", "microsoft-edge:", "msedge", "\uE774", "#188688"),
        new("Terminal", "wt.exe", "windowsterminal", "\uE756", "#242730")
    ];

    internal static Preferences Load(string path)
    {
        if (!File.Exists(path)) return new Preferences { Version = 3 };
        var preferences = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new Preferences();
        preferences.GamingModeCloseApps = GamingModeOptions.WithoutDiscord(preferences.GamingModeCloseApps ?? GamingModeOptions.DefaultCloseApps);
        preferences.MenuBarTextColor = preferences.MenuBarTextColor is 1 or 2 ? preferences.MenuBarTextColor : 0;
        preferences.Pins = preferences.Pins?.Where(pin => pin is not null && !string.IsNullOrWhiteSpace(pin.Name) &&
            !string.IsNullOrWhiteSpace(pin.Target) && !string.IsNullOrWhiteSpace(pin.AppKey) &&
            !(pin.AppKey == "systemsettings" && pin.Target == "ms-settings:")).ToList() ?? new Preferences().Pins;
        preferences.OverlayApps = preferences.OverlayApps?.Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? ["onbun"];
        preferences.Groups = preferences.Groups?.Where(group => group is not null && group.Apps is not null)
            .Select(group => { group.Apps = group.Apps.Where(app => app is not null && !string.IsNullOrWhiteSpace(app.AppKey) && !string.IsNullOrWhiteSpace(app.Target)).ToList(); return group; })
            .ToList() ?? [];
        preferences.DockOrder = (preferences.DockOrder ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (preferences.Version < 2)
        {
            // WinOS 2 keeps Files (File Explorer) as the first dock item.
            preferences.Version = 2;
            preferences.Pins.RemoveAll(pin => pin.AppKey.Equals("explorer", StringComparison.OrdinalIgnoreCase));
            preferences.Pins.Insert(0, new PinnedApp("Files", "explorer.exe", "explorer", "\uE8B7", "#2F7BF6"));
        }
        if (preferences.Version < 3)
        {
            // WinOS 3 keeps widgets as one ordered list.
            preferences.Version = 3;
            preferences.Widgets = [];
            if (preferences.MediaWidget ?? true) preferences.Widgets.Add(new WidgetPlacement { Id = WidgetCatalog.Media.Id, Compact = preferences.MediaCompact ?? false });
            if (preferences.ClockWidget == true) preferences.Widgets.Add(new WidgetPlacement { Id = WidgetCatalog.Clock.Id });
        }
        preferences.MediaWidget = preferences.MediaCompact = preferences.ClockWidget = null;
        preferences.AcrylicOpacity = Math.Clamp(preferences.AcrylicOpacity, 0, 100);
        preferences.CaptureNames = new Dictionary<string, string>((preferences.CaptureNames ?? [])
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Value)), StringComparer.OrdinalIgnoreCase);
        preferences.StreamPlacements = new Dictionary<string, StreamPlacement>((preferences.StreamPlacements ?? [])
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Key) && entry.Value is { Width: >= 200 and <= 16384, Height: >= 150 and <= 16384 }),
            StringComparer.OrdinalIgnoreCase);
        if (preferences.FilePreviewKey is not (0x20 or 0x76 or 0x77)) preferences.FilePreviewKey = 0x20;
        preferences.HiddenTrayItems = (preferences.HiddenTrayItems ?? []).Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        preferences.VisibleTrayItems = (preferences.VisibleTrayItems ?? []).Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        preferences.TrayOrder = (preferences.TrayOrder ?? []).Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        preferences.LockScreenWidgets = (preferences.LockScreenWidgets ?? []).Where(id => WidgetCatalog.FindGlass(id) is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        preferences.DesktopWidgets = (preferences.DesktopWidgets ?? []).Where(widget => widget is not null && !string.IsNullOrWhiteSpace(widget.Id))
            .Select(widget => { widget.Id = WidgetCatalog.ResolvePlacementId(widget.Id); return widget; })
            .DistinctBy(widget => widget.Id, StringComparer.OrdinalIgnoreCase).ToList();
        preferences.Widgets = (preferences.Widgets ?? []).Where(widget => widget is not null && !string.IsNullOrWhiteSpace(widget.Id))
            .Select(widget => { widget.Id = WidgetCatalog.ResolvePlacementId(widget.Id); return widget; })
            .DistinctBy(widget => widget.Id, StringComparer.OrdinalIgnoreCase).ToList();
        return preferences;
    }

    /// <summary>Takes every setting from <paramref name="other"/>, keeping this instance that the shell shares.</summary>
    internal void CopyFrom(Preferences other)
    {
        foreach (var property in typeof(Preferences).GetProperties())
            if (property.CanRead && property.CanWrite) property.SetValue(this, property.GetValue(other));
    }

    internal void Save(string path)
    {
        var pending = path + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(pending, path, true);
    }
}

internal sealed class DockGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Apps";
    public List<PinnedApp> Apps { get; set; } = [];
}

/// <summary>A window's outer bounds in physical pixels.</summary>
internal sealed record StreamPlacement(int Left, int Top, int Width, int Height);

internal record PinnedApp(string Name, string Target, string AppKey, string Glyph = "\uECAA", string Color = "#587596");
internal record DesktopWindow(nint Handle, string Name, string Title, string AppKey, string? Executable, string? ShellLink, nint Monitor)
{
    internal uint OwnerProcess { get; init; }
    internal uint OwnerThread { get; init; }

    internal bool IsSameWindow() => OwnerThread != 0 &&
        Native.GetWindowThreadProcessId(Handle, out uint process) == OwnerThread && process == OwnerProcess;
}

internal sealed class DesktopApps
{
    private readonly ConcurrentDictionary<uint, (string Name, string Key, string? Path, string? ShellLink, long LastSeen)> processes = new();
    private readonly ConcurrentDictionary<string, ImageSource?> icons = new(StringComparer.OrdinalIgnoreCase);

    internal DesktopWindow? Read(nint handle, bool includeToolWindows = false)
    {
        if (handle == 0 || !Native.IsWindowVisible(handle) || handle == Native.GetShellWindow()) return null;
        uint thread = Native.GetWindowThreadProcessId(handle, out uint owner);
        uint processId = owner;
        if (processId == Environment.ProcessId || processId == 0) return null;
        if (Native.IsCloaked(handle)) return null;

        string windowClass = Native.Class(handle);
        bool taskbarWindow = includeToolWindows || IsTaskbarWindow(handle);
        if (!taskbarWindow && windowClass != "MTY_Window") return null;
        string title = Native.Title(handle).Trim();
        if (title.Length == 0 || windowClass is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "TopLevelWindowForOverflowXamlIsland") return null;

        if (windowClass == "ApplicationFrameWindow")
        {
            var frame = processId;
            Native.EnumChildWindows(handle, (child, _) =>
            {
                Native.GetWindowThreadProcessId(child, out var owner);
                if (owner == 0 || owner == frame) return true;
                processId = owner;
                return false;
            }, 0);
        }

        if (!processes.TryGetValue(processId, out var app) || Environment.TickCount64 - app.LastSeen > 15_000)
        {
            try
            {
                using var process = Process.GetProcessById((int)processId);
                string key = process.ProcessName.ToLowerInvariant();
                string? path = null;
                try { path = process.MainModule?.FileName; }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                if (ParsecApp.IsExecutable(path)) key = ParsecApp.Key;
                app = (FriendlyName(key, path), key, path, PackagedAppLink(processId), Environment.TickCount64);
                processes[processId] = app;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
        }
        if (!taskbarWindow && app.Key != ParsecApp.Key) return null;
        if (!includeToolWindows && app.Key is ("shellhost" or "startmenuexperiencehost" or "shellexperiencehost" or "searchhost" or "textinputhost")) return null;
        // A capture card viewer is its own app, named after what it shows (Switch 2), not Midna Settings.
        if (app.Key is "midna.settings" or "winos.settings" && StreamViewer.IsViewer(handle))
            return new DesktopWindow(handle, title, title, StreamViewer.Key, app.Path, null, Native.MonitorFromWindow(handle, 2))
            {
                OwnerProcess = owner, OwnerThread = thread
            };
        return new DesktopWindow(handle, app.Name, title, app.Key, app.Path, app.ShellLink, Native.MonitorFromWindow(handle, 2))
        {
            OwnerProcess = owner, OwnerThread = thread
        };
    }

    private static bool IsTaskbarWindow(nint window)
    {
        int extended = Native.WindowStyle(window);
        if ((extended & Native.ToolWindow) != 0) return false;
        if ((extended & Native.AppWindow) != 0) return true;
        if ((extended & Native.NoActivate) != 0 || Native.GetWindow(window, 4) != 0) return false;
        int style = Native.StandardWindowStyle(window);
        // Borderless utilities commonly use a popup HWND with no minimize or resize capability.
        return (style & unchecked((int)0x80000000)) == 0 || (style & 0x00CE0000) != 0;
    }

    internal IReadOnlyList<DesktopWindow> Windows()
    {
        var windows = new List<DesktopWindow>();
        Native.EnumWindows((handle, _) =>
        {
            if (Read(handle) is { } window) windows.Add(window);
            return true;
        }, 0);
        if (processes.Count > 128)
        {
            foreach (var entry in processes)
                if (Environment.TickCount64 - entry.Value.LastSeen > 60_000) processes.TryRemove(entry);
        }
        return windows;
    }

    internal static string FriendlyName(string key, string? path) => key switch
    {
        "explorer" => "Files",
        "systemsettings" => "Settings",
        "windowsterminal" or "wt" => "Terminal",
        "msedge" => "Microsoft Edge",
        "chrome" => "Google Chrome",
        "firefox" => "Firefox",
        "code" => "Visual Studio Code",
        "notepad" => "Notepad",
        "winword" => "Word",
        "excel" => "Excel",
        "powerpnt" => "PowerPoint",
        ParsecApp.Key => "Parsec",
        _ => FileDescription(path) is { Length: > 0 } description ? description : key
    };

    private static string? FileDescription(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try { return FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }

    internal ImageSource? Icon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (icons.TryGetValue(path, out var cached)) return cached;
        try
        {
            if (path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)) return icons[path] = ShellIcon(path);
            if (!Path.IsPathFullyQualified(path)) return null;
            if (LargeIcon(path) is { } large) return icons[path] = large;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            return icons[path] = icon is null ? null : IconHandle(icon.Handle);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return icons[path] = null; }
    }

    /// <summary>Reads the 48 px shell icon so dock artwork stays sharp instead of upscaling a 32 px icon.</summary>
    private static ImageSource? LargeIcon(string path)
    {
        var info = new FileInfoData();
        if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<FileInfoData>(), 0x4000) == 0) return null;
        return LargeShellIcon(info.IconIndex);
    }

    internal static ImageSource? LargeShellIcon(int index)
    {
        var id = typeof(IImageList).GUID;
        if (SHGetImageList(2, ref id, out var list) < 0 || list is null) return null;
        try
        {
            if (list.GetIcon(index, 1, out var handle) < 0 || handle == 0) return null;
            try { return IconHandle(handle); }
            finally { DestroyIcon(handle); }
        }
        finally { Marshal.ReleaseComObject(list); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoData
    {
        internal nint Icon;
        internal int IconIndex;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string TypeName;
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        [PreserveSig] int Add(nint image, nint mask, out int index);
        [PreserveSig] int ReplaceIcon(int index, nint icon, out int result);
        [PreserveSig] int SetOverlayImage(int image, int overlay);
        [PreserveSig] int Replace(int index, nint image, nint mask);
        [PreserveSig] int AddMasked(nint image, int mask, out int index);
        [PreserveSig] int Draw(nint parameters);
        [PreserveSig] int Remove(int index);
        [PreserveSig] int GetIcon(int index, int flags, out nint icon);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfo(string path, uint attributes, ref FileInfoData info, uint size, uint flags);
    [DllImport("shell32.dll", EntryPoint = "#727")] private static extern int SHGetImageList(int size, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IImageList? list);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);

    internal static ImageSource IconHandle(nint handle)
    {
        var result = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        result.Freeze();
        return result;
    }

    internal static string? PinnedExecutable(PinnedApp? pin) => pin?.AppKey switch
    {
        "explorer" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
        "msedge" => new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }
            .Select(root => Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe")).FirstOrDefault(File.Exists),
        "windowsterminal" => @"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
        _ => pin?.Target
    };

    internal static bool Launch(string target, string? arguments = null)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Arguments = arguments ?? "" }); return true; }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    private static string? PackagedAppLink(uint processId)
    {
        using var handle = OpenProcess(0x1000, false, processId);
        if (handle.IsInvalid) return null;
        var id = new StringBuilder(160);
        uint size = (uint)id.Capacity;
        return GetApplicationUserModelId(handle, ref size, id) == 0 ? @"shell:AppsFolder\" + id : null;
    }

    private static ImageSource? ShellIcon(string item)
    {
        nint bitmap = ShellItemImages.Icon(item, 48);
        if (bitmap == 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DeleteObject(bitmap); }
    }

    /// <summary>The display name the shell shows for a parsing name such as shell:AppsFolder\\{AUMID}.</summary>
    internal static string? ShellName(string item)
    {
        var id = typeof(IShellItem).GUID;
        if (SHCreateShellItem(item, 0, ref id, out var shellItem) < 0 || shellItem is null) return null;
        try
        {
            if (shellItem.GetDisplayName(0, out var text) < 0 || text == 0) return null;
            try { return Marshal.PtrToStringUni(text); }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        finally { Marshal.ReleaseComObject(shellItem); }
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, ref Guid handler, ref Guid id, out nint result);
        [PreserveSig] int GetParent(out nint parent);
        [PreserveSig] int GetDisplayName(uint kind, out nint name);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "SHCreateItemFromParsingName")]
    private static extern int SHCreateShellItem(string path, nint bind, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint objectHandle);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder id);
}
