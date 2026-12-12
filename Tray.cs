using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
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
    internal string? Executable { get; init; }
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
    private static readonly SemaphoreSlim ContextMenuGate = new(1);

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
                bool parsec = ParsecApp.IsExecutable(snapshot?.Executable);
                var executable = parsec ? ParsecApp.InstalledExecutable() ?? snapshot?.Executable : snapshot?.Executable;
                icons.Add(new TrayIcon(name, snapshot?.Image() ?? apps.Icon(executable),
                    () => AppMenus.RunAutomation(() => Invoke(node)), snapshot?.Identity ?? (string.IsNullOrWhiteSpace(help) ? null : help.Trim()),
                    initiallyHidden && !parsec, PreserveSilhouette: snapshot?.IsWindowsUpdate == true) { Executable = executable });
            }
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { }
        return icons;
    }

    internal static Task<IReadOnlyList<MenuEntry>> ReadContextMenu(TrayIcon icon, FlyoutAnchor anchor, CancellationToken cancellation) =>
        WithContextMenu(icon, anchor, cancellation, (capture, point) => capture.Read(point));

    internal static async Task<bool> QuitParsec()
    {
        const uint trayId = 1337; // libmatoya APP_TRAY_UID
        nint owner = 0;
        uint processId = 0;
        Native.Rect bounds = default;
        Native.EnumWindows((window, _) =>
        {
            if (Native.Class(window) != "MTY_Window") return true;
            Native.GetWindowThreadProcessId(window, out uint pid);
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (!ParsecApp.IsExecutable(process.MainModule?.FileName ?? process.ProcessName)) return true;
                var identifier = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = window, Id = trayId };
                if (Shell_NotifyIconGetRect(ref identifier, out bounds) != 0) return true;
                owner = window;
                processId = pid;
                return false;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
        }, 0);
        if (owner == 0) return false;
        var point = Center(bounds);
        nint monitor = Native.MonitorFromPoint(point, 2);
        var display = Native.Displays().FirstOrDefault(display => display.Handle == monitor);
        if (display is null) return false;

        await ContextMenuGate.WaitAsync();
        try
        {
            using var process = Process.GetProcessById((int)processId);
            var anchor = new FlyoutAnchor(display, point.X, point.Y, false);
            var icon = new TrayIcon("Parsec", null, () => { });
            using var capture = new TrayContextMenu(icon, anchor, CancellationToken.None);
            capture.ExpectProcessMenu(processId);
            try
            {
                AllowSetForegroundWindow(processId);
                // libmatoya's tray callback opens the application's own menu for this icon.
                if (!Native.PostMessage(owner, 0x0400 + 510, (nint)trayId, 0x0205) ||
                    !await capture.InvokeParsecQuit(owner, point)) return false;
            }
            finally { await capture.Dismiss(point); }
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally { ContextMenuGate.Release(); }
    }

    internal static async Task<IReadOnlyList<MenuEntry>> WithContextMenu(TrayIcon icon, FlyoutAnchor anchor,
        CancellationToken cancellation, Func<TrayContextMenu, Native.Point, Task<IReadOnlyList<MenuEntry>>> use)
    {
        await ContextMenuGate.WaitAsync(cancellation);
        using var capture = new TrayContextMenu(icon, anchor, cancellation);
        using var overflowMask = new ShellFlyouts.OpeningMask(IsExplorerOverflow);
        var pointer = Native.GetCursorPos(out var currentPointer) ? currentPointer : new Native.Point(anchor.X, anchor.Y);
        Native.Point? clicked = null;
        bool openedOverflow = false;
        try
        {
            var electron = await Task.Run(() => FindElectronIcon(icon), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (electron is { } target && Native.GetCursorPos(out var current))
            {
                capture.ExpectProcessMenu(target.Process);
                if (PostElectronContextMenu(target.Window, target.Process, target.Id))
                {
                    clicked = current;
                    return await use(capture, current);
                }
                capture.ExpectProcessMenu(0);
            }

            var taskbar = Native.FindWindow("Shell_TrayWnd", null);
            var primary = await FocusTrayIcon(taskbar, icon);
            cancellation.ThrowIfCancellationRequested();
            if (primary is { } nativeIcon)
                return await OpenFocusedMenu(taskbar, nativeIcon) ? await use(capture, pointer) : [];

            var overflow = FindOverflow(visible: true);
            if (overflow == 0)
            {
                Native.EnumWindows((window, _) =>
                {
                    if (IsExplorerOverflow(window)) overflowMask.Hide(window);
                    return true;
                }, 0);
                if (!await ToggleOverflow()) return [];
                openedOverflow = true;
            }
            for (int attempt = 0; attempt < 15; attempt++)
            {
                overflow = FindOverflow(visible: true);
                if (overflow != 0 && overflowMask.Hide(overflow))
                {
                    var bounds = await FocusTrayIcon(overflow, icon);
                    cancellation.ThrowIfCancellationRequested();
                    if (bounds is { } iconBounds)
                        return await OpenFocusedMenu(overflow, iconBounds) ? await use(capture, pointer) : [];
                }
                await Task.Delay(20, cancellation);
            }
            return [];
        }
        finally
        {
            try
            {
                await capture.Dismiss(clicked);
                if (openedOverflow) await CloseCapturedOverflow();
            }
            finally { ContextMenuGate.Release(); }
        }

        async Task<bool> OpenFocusedMenu(nint surface, Native.Rect bounds)
        {
            capture.ExpectNear(Center(bounds));
            clicked = pointer;
            // Explorer may report the new UIA focus before its input queue is ready.
            await Task.Delay(75, cancellation);
            if (await RequestMenu(0x10, 0x79)) return true; // Shift+F10
            if (await FocusTrayIcon(surface, icon) is null) return false;
            await Task.Delay(75, cancellation);
            return await RequestMenu(0x5D); // Menu key

            async Task<bool> RequestMenu(params ushort[] keys)
            {
                Native.GetWindowThreadProcessId(surface, out uint explorer);
                var foregroundWindow = Native.GetForegroundWindow();
                if (foregroundWindow != surface && Native.Class(foregroundWindow) is not ("Shell_TrayWnd" or
                    "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow")) return false;
                Native.GetWindowThreadProcessId(foregroundWindow, out uint foreground);
                if (explorer == 0 || explorer != foreground) return false;
                await Native.TrayMenuShortcut(keys);
                return await capture.FindPopup(pointer);
            }
        }
    }

    private static async Task CloseCapturedOverflow()
    {
        var window = FindOverflow(visible: true);
        if (window == 0) return;
        await ToggleOverflow();
        for (int attempt = 0; attempt < 18 && Native.IsWindowVisible(window) && !Native.IsCloaked(window); attempt++)
            await Task.Delay(16);
        if (Native.IsWindowVisible(window) && !Native.IsCloaked(window))
        {
            Native.ShowWindowAsync(window, 0); // SW_HIDE
            for (int attempt = 0; attempt < 10 && Native.IsWindowVisible(window); attempt++) await Task.Delay(16);
        }
    }

    private static (nint Window, uint Process, uint Id)? FindElectronIcon(TrayIcon icon)
    {
        if (icon.Executable is null) return null;
        const string hostClass = "Electron_NotifyIconHostWindow";
        for (nint window = 0; (window = Native.FindWindowEx(0, window, hostClass, null)) != 0;)
        {
            Native.GetWindowThreadProcessId(window, out uint pid);
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (!string.Equals(process.MainModule?.FileName, icon.Executable, StringComparison.OrdinalIgnoreCase)) continue;
                // Discord registers its persistent tray icon after Electron's first icon.
                const uint discordIcon = 3;
                if (string.Equals(Path.GetFileName(icon.Executable), "Discord.exe", StringComparison.OrdinalIgnoreCase) &&
                    Guid.TryParse(DiscordIconGuid, out var guid) &&
                    string.Equals(icon.Identity, $"guid:{guid:D}", StringComparison.OrdinalIgnoreCase) &&
                    HasElectronIcon(window, discordIcon, guid)) return (window, pid, discordIcon);
                if (!icon.Identity.StartsWith("guid:", StringComparison.OrdinalIgnoreCase) &&
                    HasElectronIcon(window, FirstElectronIcon) &&
                    ReadIconCache().Count(item => string.Equals(item.Executable, icon.Executable, StringComparison.OrdinalIgnoreCase)) == 1)
                    return (window, pid, FirstElectronIcon);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return null;
    }

    private static Task<Native.Rect?> FocusTrayIcon(nint window, TrayIcon icon) => Task.Run<Native.Rect?>(() =>
    {
        if (window == 0) return null;
        try
        {
            var candidates = FindInTaskbar(window, Id("NotifyItemIcon"))
                .Select(element => (Element: element, Info: element.Current))
                .Select(item => (item.Element, item.Info.Name, item.Info.HelpText, Bounds: item.Info.BoundingRectangle))
                .Where(item => !item.Bounds.IsEmpty && item.Bounds.Width > 0 && item.Bounds.Height > 0).ToArray();
            if (icon.Identity.StartsWith("guid:", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(icon.Identity.AsSpan(5), out var id))
            {
                var identifier = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Guid = id };
                if (Shell_NotifyIconGetRect(ref identifier, out var rect) == 0 && rect.Width > 0 && rect.Height > 0)
                {
                    var center = Center(rect);
                    foreach (var candidate in candidates)
                        if (candidate.Bounds.Contains(center.X, center.Y)) return Focus(candidate.Element, candidate.Bounds);
                }
            }

            var matches = candidates.Where(item => SameLabel(item.Name, icon.Name) || SameLabel(item.HelpText, icon.Name)).ToArray();
            if (matches.Length == 0)
                matches = candidates.Where(item => LabelStartsWith(item.Name, icon.Name) || LabelStartsWith(icon.Name, item.Name)).ToArray();
            if (matches.Length == 1) return Focus(matches[0].Element, matches[0].Bounds);
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { }
        return null;

        static Native.Rect? Focus(AutomationElement element, System.Windows.Rect bounds)
        {
            for (int depth = 0; depth < 3 && element is not null; depth++, element = TreeWalker.ControlViewWalker.GetParent(element))
            {
                if (!element.Current.IsKeyboardFocusable) continue;
                element.SetFocus();
                if (element.Current.HasKeyboardFocus)
                    return new Native.Rect((int)bounds.Left, (int)bounds.Top, (int)bounds.Right, (int)bounds.Bottom);
            }
            return null;
        }
    });

    private static Native.Point Center(Native.Rect rect) => new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);

    internal static async Task<bool> OpenOverflow(FlyoutAnchor anchor)
    {
        long timing = ResponsivenessTrace.Log.Begin();
        ShellFlyouts.HoldTaskbar();
        bool wasOpen = FindOverflow(visible: true) != 0;
        nint returnFocus = Native.GetForegroundWindow();
        using var mask = new ShellFlyouts.OpeningMask(wasOpen ? null : IsExplorerOverflow);
        if (!wasOpen) mask.Hide(FindOverflow(visible: false));
        if (!await ToggleOverflow()) return false;
        if (wasOpen) return true;
        for (int attempt = 0; attempt < 26; attempt++)
        {
            var handle = FindOverflow(visible: true);
            if (handle != 0) return await ShellFlyouts.RevealTray(handle, anchor, returnFocus, mask, timing);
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

        if (!HasElectronIcon(host, FirstElectronIcon) || !PostElectronContextMenu(host, process, FirstElectronIcon)) return false;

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

    private const uint FirstElectronIcon = 2;
    private const string DiscordIconGuid = "699e423d-73da-42ba-b94e-881ff8672467";

    private static bool HasElectronIcon(nint host, uint id, Guid guid = default)
    {
        var identifier = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = host, Id = id, Guid = guid };
        return Shell_NotifyIconGetRect(ref identifier, out _) == 0;
    }

    private static bool PostElectronContextMenu(nint host, uint process, uint id)
    {
        AllowSetForegroundWindow(process);
        return Native.PostMessage(host, 0x8001, (nint)id, 0x007B); // WM_APP + 1, WM_CONTEXTMENU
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
                }, icon.Identity, InitiallyHidden: !icon.Promoted && !ParsecApp.IsExecutable(executable), PreserveSilhouette: icon.IsWindowsUpdate) { Executable = executable };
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
        nint result = 0;
        Native.EnumWindows((window, _) =>
        {
            if (!IsExplorerOverflow(window) || (visible && (!Native.IsWindowVisible(window) || Native.IsCloaked(window)))) return true;
            result = window;
            return false;
        }, 0);
        return result;
    }

    private static bool IsExplorerOverflow(nint window)
    {
        if (!OverflowClasses.Contains(Native.Class(window))) return false;
        Native.GetWindowThreadProcessId(Native.FindWindow("Shell_TrayWnd", null), out uint explorer);
        Native.GetWindowThreadProcessId(window, out uint process);
        return explorer != 0 && explorer == process;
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
