using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Midna;

internal sealed record TrayIcon(string Name, ImageSource? Image, Action Activate, string? Key = null,
    bool InitiallyHidden = false, bool PreserveSilhouette = false)
{
    internal string Identity => Key ?? Name;
    internal ImageBrush? MonochromeMask { get; } = CreateMask(Image, PreserveSilhouette);

    private static ImageBrush? CreateMask(ImageSource? image, bool preserveSilhouette)
    {
        if (image is null) return null;
        if (!preserveSilhouette && image is BitmapSource bitmap) image = BuildBitmapMask(bitmap);
        var mask = new ImageBrush(image) { Stretch = Stretch.Uniform };
        mask.Freeze();
        return mask;
    }

    private static BitmapSource BuildBitmapMask(BitmapSource bitmap)
    {
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        // A flat border belongs to the tile. Other icons use their dominant tone as the silhouette.
        bool changed = HasFlatBorder(pixels, width, height, stride)
            ? RemoveFlatBackground(pixels)
            : RevealTonalDetails(pixels);
        return changed
            ? BitmapSource.Create(width, height, bitmap.DpiX, bitmap.DpiY, PixelFormats.Bgra32, null, pixels, stride)
            : bitmap;
    }

    private static bool HasFlatBorder(byte[] pixels, int width, int height, int stride)
    {
        if (width < 3 || height < 3 || pixels[3] != 255) return false;
        for (int x = 0; x < width; x++)
            if (!MatchesBackground(x * 4) || !MatchesBackground((height - 1) * stride + x * 4)) return false;
        for (int y = 1; y < height - 1; y++)
            if (!MatchesBackground(y * stride) || !MatchesBackground((y + 1) * stride - 4)) return false;
        return true;

        bool MatchesBackground(int i) => pixels[i + 3] == 255 &&
            pixels[i] == pixels[0] && pixels[i + 1] == pixels[1] && pixels[i + 2] == pixels[2];
    }

    private static bool RemoveFlatBackground(byte[] pixels)
    {
        byte blue = pixels[0], green = pixels[1], red = pixels[2];
        int peak = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int difference = Math.Max(Math.Abs(pixels[i] - blue),
                Math.Max(Math.Abs(pixels[i + 1] - green), Math.Abs(pixels[i + 2] - red)));
            pixels[i + 3] = (byte)((difference * pixels[i + 3] + 127) / 255);
            peak = Math.Max(peak, pixels[i + 3]);
        }
        if (peak == 0) return false;
        for (int i = 3; i < pixels.Length; i += 4)
            pixels[i] = (byte)((pixels[i] * 255 + peak / 2) / peak);
        return true;
    }

    private static bool RevealTonalDetails(byte[] pixels)
    {
        Span<int> histogram = stackalloc int[16];
        histogram.Clear();
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i + 3] > 0) histogram[Tone(i) >> 4] += pixels[i + 3];

        int dominant = 0;
        for (int i = 1; i < histogram.Length; i++)
            if (histogram[i] > histogram[dominant]) dominant = i;
        int baseTone = dominant * 16 + 8;

        // Lighter and darker details both let the menu bar show through the silhouette.
        bool changed = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] == 0) continue;
            int difference = Math.Abs(Tone(i) - baseTone) - 12;
            if (difference <= 0) continue;
            pixels[i + 3] = (byte)((pixels[i + 3] * 48 + (48 + difference) / 2) / (48 + difference));
            changed = true;
        }
        return changed;

        int Tone(int i) => (54 * pixels[i + 2] + 183 * pixels[i + 1] + 19 * pixels[i]) >> 8;
    }
}

internal static class Tray
{
    private static readonly string[] OverflowClasses = ["TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow"];

    internal static IReadOnlyList<TrayIcon> ReadAll(DesktopApps apps)
    {
        var cache = ReadIconCache();
        var taskbar = Native.FindWindow("Shell_TrayWnd", null);
        var native = ReadTrayWindow(taskbar, apps, cache, initiallyHidden: false)
            .Concat(ReadTrayWindow(FindOverflow(visible: false), apps, cache, initiallyHidden: true))
            .DistinctBy(icon => icon.Identity, StringComparer.OrdinalIgnoreCase).ToArray();
        return native.Concat(ReadFallback(apps, native, cache)).DistinctBy(icon => icon.Identity, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IReadOnlyList<TrayIcon> ReadTrayWindow(nint taskbar, DesktopApps apps, IReadOnlyList<IconSnapshot> cache, bool initiallyHidden)
    {
        var icons = new List<TrayIcon>();
        if (taskbar == 0) return icons;
        try
        {
            var nodes = FindInTaskbar(taskbar, Id("NotifyItemIcon"));
            var snapshots = cache.OrderByDescending(icon => icon.Promoted).ToArray();
            List<(Native.Rect Bounds, IconSnapshot Icon)>? positions = null;
            foreach (var node in nodes.Take(20))
            {
                var name = node.Current.Name.Trim();
                if (string.IsNullOrEmpty(name)) continue;
                var help = node.Current.HelpText;
                var snapshot = snapshots.FirstOrDefault(icon => SameLabel(name, icon.Name) || SameLabel(help, icon.Name)) ??
                    snapshots.FirstOrDefault(icon => LabelStartsWith(name, icon.Name) || LabelStartsWith(icon.Name, name)) ??
                    snapshots.FirstOrDefault(icon => LabelStartsWith(name, Path.GetFileNameWithoutExtension(icon.Executable)));
                if (snapshot is null && !node.Current.BoundingRectangle.IsEmpty)
                {
                    positions ??= ReadIconPositions(snapshots);
                    var bounds = node.Current.BoundingRectangle;
                    snapshot = positions.FirstOrDefault(candidate =>
                        Math.Abs((candidate.Bounds.Left + candidate.Bounds.Right) / 2.0 - (bounds.Left + bounds.Right) / 2.0) < 4).Icon;
                }
                icons.Add(new TrayIcon(name, snapshot?.Image() ?? apps.Icon(snapshot?.Executable),
                    () => AppMenus.RunAutomation(() => Invoke(node)), snapshot?.Identity ?? (string.IsNullOrWhiteSpace(help) ? null : help.Trim()),
                    initiallyHidden, PreserveSilhouette: snapshot?.IsWindowsUpdate == true));
            }
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { }
        return icons;
    }

    internal static async Task<bool> OpenOverflow(FlyoutAnchor anchor)
    {
        ShellFlyouts.HoldTaskbar();
        bool wasOpen = FindOverflow(visible: true) != 0;
        nint returnFocus = Native.GetForegroundWindow();
        using var mask = new ShellFlyouts.OpeningMask();
        if (!wasOpen) mask.Hide(FindOverflow(visible: false));
        if (!await ToggleOverflow()) return false;
        if (wasOpen) return true;
        for (int attempt = 0; attempt < 26; attempt++)
        {
            var handle = FindOverflow(visible: true);
            if (handle != 0 && await ShellFlyouts.RevealTray(handle, anchor, returnFocus, mask)) return true;
            await Task.Delay(14);
        }
        return false;
    }

    internal static Task<bool> ToggleOverflow() => Task.Run(() =>
    {
        try
        {
            var taskbar = Native.FindWindow("Shell_TrayWnd", null);
            if (taskbar == 0) return false;
            var candidates = FindInTaskbar(taskbar, new OrCondition(Id("SystemTrayIcon"), Id("Chevron"),
                new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.ChevronIconView")));
            var chevron = candidates.FirstOrDefault(element => element.Current.ClassName.Contains("Chevron", StringComparison.OrdinalIgnoreCase) ||
                element.Current.AutomationId == "Chevron" || element.Current.Name.Contains("hidden icons", StringComparison.OrdinalIgnoreCase) ||
                element.Current.Name.Contains("icônes masquées", StringComparison.OrdinalIgnoreCase) ||
                element.Current.Name.Contains("icônes cachées", StringComparison.OrdinalIgnoreCase));
            if (chevron is null)
            {
                var buttons = candidates.Where(element => element.Current.ClassName == "SystemTray.NormalButton" && element.Current.AutomationId == "SystemTrayIcon").ToArray();
                if (buttons.Length == 1) chevron = buttons[0];
            }
            return chevron is not null && Invoke(chevron);
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { }
        return false;
    });

    internal static Task<bool> InvokePanel(ShellPanel panel) => Task.Run(() =>
    {
        if (panel == ShellPanel.Start) return false;
        try
        {
            var taskbar = Native.FindWindow("Shell_TrayWnd", null);
            if (taskbar == 0) return false;
            string buttonClass = panel == ShellPanel.QuickSettings ? "SystemTray.OmniButtonRight" : "SystemTray.OmniButton";
            var buttons = FindInTaskbar(taskbar, new AndCondition(Id("SystemTrayIcon"),
                new PropertyCondition(AutomationElement.ClassNameProperty, buttonClass)));
            foreach (var button in buttons)
                if (Invoke(button)) return true;
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { }
        return false;
    });

    internal static async Task<bool> OpenOnbunSettings(nint island)
    {
        Native.GetWindowThreadProcessId(island, out uint process);
        if (process == 0) return false;
        var host = nint.Zero;
        Native.EnumWindows((window, _) =>
        {
            if (Native.Class(window) != "Electron_NotifyIconHostWindow") return true;
            Native.GetWindowThreadProcessId(window, out uint owner);
            if (owner != process) return true;
            host = window;
            return false;
        }, 0);
        if (host == 0) return false;

        // Onbun creates one Electron tray icon. Verify that Explorer still has that icon before using its callback.
        const uint firstElectronIcon = 2;
        var identifier = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = host, Id = firstElectronIcon };
        if (Shell_NotifyIconGetRect(ref identifier, out _) != 0) return false;
        AllowSetForegroundWindow(process);
        if (!Native.PostMessage(host, 0x8001, (nint)firstElectronIcon, 0x007B)) return false;

        var settingsItem = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "Settings…"),
                new PropertyCondition(AutomationElement.NameProperty, "Settings...")));
        for (int attempt = 0; attempt < 14; attempt++)
        {
            nint menu = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(menu, out uint foregroundProcess);
            if (foregroundProcess == process)
            {
                try
                {
                    var entry = AutomationElement.RootElement.FindFirst(TreeScope.Children,
                        new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, (int)process),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu)));
                    var setting = entry?.FindFirst(TreeScope.Descendants, settingsItem) ??
                        AutomationElement.FromHandle(menu).FindFirst(TreeScope.Descendants, settingsItem);
                    if (setting is not null && Invoke(setting)) return true;
                }
                catch (Exception error) when (AppMenus.Unavailable(error)) { }
            }
            await Task.Delay(60).ConfigureAwait(false);
        }
        return false;
    }

    private static IReadOnlyList<TrayIcon> ReadFallback(DesktopApps apps, IReadOnlyCollection<TrayIcon> promoted, IReadOnlyList<IconSnapshot> cache)
    {
        var snapshots = cache.Where(icon => !promoted.Any(item => item.Identity.Equals(icon.Identity, StringComparison.OrdinalIgnoreCase) ||
            SameLabel(item.Name, icon.Name))).ToArray();
        var candidates = snapshots.Select(icon => Path.GetFileNameWithoutExtension(icon.Executable)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var running = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (!candidates.Contains(process.ProcessName)) continue;
                try
                {
                    if (process.MainModule?.FileName is { } executable) running.TryAdd(process.ProcessName, executable);
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return snapshots.Reverse().Where(icon => running.ContainsKey(Path.GetFileNameWithoutExtension(icon.Executable)))
            .OrderByDescending(icon => icon.Promotion == 0)
            .DistinctBy(icon => (Path.GetFileName(icon.Executable).ToUpperInvariant(), icon.Name.ToUpperInvariant()))
            .Select(icon =>
            {
                var executable = running[Path.GetFileNameWithoutExtension(icon.Executable)];
                return new TrayIcon(icon.Name, icon.Image() ?? apps.Icon(executable), () =>
                {
                    var window = apps.Windows().FirstOrDefault(item => string.Equals(item.Executable, executable, StringComparison.OrdinalIgnoreCase));
                    if (window is not null) Native.Activate(window.Handle);
                    else DesktopApps.Launch(executable);
                }, icon.Identity, InitiallyHidden: !icon.Promoted, PreserveSilhouette: icon.IsWindowsUpdate);
            }).OrderBy(icon => icon.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static PropertyCondition Id(string value) => new(AutomationElement.AutomationIdProperty, value);

    private static IReadOnlyList<AutomationElement> FindInTaskbar(nint taskbar, Condition condition)
    {
        var roots = new List<nint> { taskbar };
        Native.EnumChildWindows(taskbar, (window, _) =>
        {
            if (Native.Class(window) == "Windows.UI.Composition.DesktopWindowContentBridge") roots.Add(window);
            return true;
        }, 0);
        foreach (var window in roots)
        {
            var found = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants, condition);
            if (found.Count > 0) return found.Cast<AutomationElement>().ToArray();
        }
        return [];
    }

    private static bool Invoke(AutomationElement element)
    {
        for (int step = 0; step < 3 && element is not null; step++, element = TreeWalker.ControlViewWalker.GetParent(element))
        {
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) { ((InvokePattern)invoke).Invoke(); return true; }
            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle)) { ((TogglePattern)toggle).Toggle(); return true; }
            if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand)) { ((ExpandCollapsePattern)expand).Expand(); return true; }
        }
        return false;
    }

    private static nint FindOverflow(bool visible)
    {
        var taskbar = Native.FindWindow("Shell_TrayWnd", null);
        Native.GetWindowThreadProcessId(taskbar, out var explorer);
        nint result = 0;
        Native.EnumWindows((window, _) =>
        {
            if (!OverflowClasses.Contains(Native.Class(window)) || (visible && !Native.IsWindowVisible(window))) return true;
            Native.GetWindowThreadProcessId(window, out var process);
            if (explorer == 0 || explorer != process) return true;
            result = window;
            return false;
        }, 0);
        return result;
    }

    private static bool SameLabel(string first, string second) => !string.IsNullOrEmpty(first) && FirstLine(first).Equals(FirstLine(second), StringComparison.CurrentCultureIgnoreCase);
    private static string FirstLine(string value) => value.Split('\n', 2)[0].Trim();

    private static bool LabelStartsWith(string label, string prefix)
    {
        prefix = FirstLine(prefix);
        label = FirstLine(label);
        return prefix.Length >= 4 && label.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase) &&
            (label.Length == prefix.Length || !char.IsLetterOrDigit(label[prefix.Length]));
    }

    private static IReadOnlyList<IconSnapshot> ReadIconCache()
    {
        var snapshots = new List<IconSnapshot>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (root is null) return snapshots;
            foreach (var key in root.GetSubKeyNames())
            {
                using var icon = root.OpenSubKey(key);
                if (icon?.GetValue("ExecutablePath") is not string executable || string.IsNullOrWhiteSpace(executable)) continue;
                var name = (icon.GetValue("InitialTooltip") as string)?.Trim();
                if (string.IsNullOrEmpty(name)) name = Path.GetFileNameWithoutExtension(executable);
                Guid.TryParse(icon.GetValue("IconGuid") as string, out var id);
                snapshots.Add(new IconSnapshot(name, executable, id, icon.GetValue("IsPromoted") as int?, icon.GetValue("IconSnapshot") as byte[]));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return snapshots;
    }

    private static List<(Native.Rect Bounds, IconSnapshot Icon)> ReadIconPositions(IEnumerable<IconSnapshot> icons)
    {
        var positions = new List<(Native.Rect, IconSnapshot)>();
        foreach (var icon in icons.Where(icon => icon.Id != Guid.Empty))
        {
            var identifier = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Guid = icon.Id };
            if (Shell_NotifyIconGetRect(ref identifier, out var rect) == 0 && rect.Width > 0) positions.Add((rect, icon));
        }
        return positions;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier
    {
        internal uint Size;
        internal nint Window;
        internal uint Id;
        internal Guid Guid;
    }

    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref IconIdentifier identifier, out Native.Rect rect);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint process);

    private sealed record IconSnapshot(string Name, string Executable, Guid Id, int? Promotion, byte[]? Png)
    {
        internal bool Promoted => Promotion == 1;
        internal string Identity => Id == Guid.Empty ? $"exe:{Executable}|{Name}" : $"guid:{Id:D}";
        // The status dot covers more pixels than the arrows and would otherwise become the dominant tone.
        internal bool IsWindowsUpdate => Path.GetFileName(Executable).Equals("MoNotificationUx.exe", StringComparison.OrdinalIgnoreCase);

        internal ImageSource? Image()
        {
            if (Png is not { Length: > 0 and < 1_000_000 }) return null;
            try
            {
                using var stream = new MemoryStream(Png, writable: false);
                var image = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                image.Freeze();
                return image;
            }
            catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException) { return null; }
        }
    }
}
