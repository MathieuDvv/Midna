using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Automation;
using Microsoft.Win32;

namespace Midna;

internal readonly record struct DesktopPrivacy(string? CameraApps, string? MicrophoneApps, string? ScreenSharingApps)
{
    private const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    internal bool Camera => CameraApps is not null;
    internal bool Microphone => MicrophoneApps is not null;
    internal bool ScreenSharing => ScreenSharingApps is not null;

    // An empty string means activity was detected without an identifiable app.
    internal static DesktopPrivacy Read(IReadOnlyCollection<uint> cameraProcesses, string? discordSharing) => new(
        ActiveApps(CapabilityApps("webcam")) ?? ProcessApps(cameraProcesses),
        ActiveApps(CapabilityApps("microphone")) ?? ProcessApps(MicrophoneActivity.ActiveProcesses()),
        ActiveApps(CapabilityApps("graphicsCaptureProgrammatic").Concat(CapabilityApps("graphicsCaptureWithoutBorder"))
            .Concat(BrowserScreenSharing()).Append(discordSharing)));

    private static string? ProcessApps(IReadOnlyCollection<uint> processes) =>
        processes.Count == 0 ? null : ActiveApps(processes.Select(ProcessAppName)) ?? "";

    private static string? ActiveApps(IEnumerable<string?> names)
    {
        var apps = names.OfType<string>().ToArray();
        return apps.Length == 0 ? null : string.Join(", ", apps.Where(name => name.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase));
    }

    private static readonly Condition StopDiscordShare = new AndCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
        new OrCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Stop Streaming", PropertyConditionFlags.IgnoreCase),
            new PropertyCondition(AutomationElement.NameProperty, "Stop Sharing", PropertyConditionFlags.IgnoreCase),
            new PropertyCondition(AutomationElement.NameProperty, "Arrêter de streamer"),
            new PropertyCondition(AutomationElement.NameProperty, "Arrêter le partage")));

    internal static string? DiscordScreenSharing()
    {
        string? sharing = null;
        Native.EnumWindows((window, _) =>
        {
            if (Native.Class(window) != "Chrome_WidgetWin_1") return true;
            Native.GetWindowThreadProcessId(window, out uint pid);
            try
            {
                using var process = Process.GetProcessById((int)pid);
                string? name = process.ProcessName.ToLowerInvariant() switch
                {
                    "discord" => "Discord",
                    "discordptb" => "Discord PTB",
                    "discordcanary" => "Discord Canary",
                    _ => null
                };
                if (name is null) return true;
                // The local stop control is shown for the user's own stream.
                if (AutomationElement.FromHandle(window)?.FindFirst(TreeScope.Descendants, StopDiscordShare) is not null) sharing = name;
            }
            catch (Exception error) when (AppMenus.Unavailable(error) || error is System.ComponentModel.Win32Exception) { }
            return sharing is null;
        }, 0);
        return sharing;
    }

    private static List<string> CapabilityApps(string name)
    {
        var names = new List<string>();
        try
        {
            using var capability = Registry.CurrentUser.OpenSubKey(ConsentStore + name);
            if (capability is null) return names;
            using var desktopApps = capability.OpenSubKey("NonPackaged");
            ReadActiveApps(capability, names, packaged: true);
            if (desktopApps is not null) ReadActiveApps(desktopApps, names, packaged: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        return names;
    }

    private static void ReadActiveApps(RegistryKey group, List<string> names, bool packaged)
    {
        foreach (string name in group.GetSubKeyNames())
        {
            if (name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase)) continue;
            using var app = group.OpenSubKey(name);
            if (app?.GetValue("LastUsedTimeStart") is long start && start > 0 &&
                app.GetValue("LastUsedTimeStop") is 0L)
                names.Add(packaged ? PackageAppName(name) : ExecutableAppName(name.Replace('#', '\\')));
        }
    }

    private static string PackageAppName(string name)
    {
        int separator = name.IndexOf('!');
        string family = separator < 0 ? name : name[..separator];
        try
        {
            if (separator >= 0 && DesktopApps.ShellName(@"shell:AppsFolder\" + name) is { Length: > 0 } appName)
                return appName;
            var packages = new Windows.Management.Deployment.PackageManager();
            foreach (var package in packages.FindPackagesForUser("", family))
                if (!string.IsNullOrWhiteSpace(package.DisplayName)) return package.DisplayName;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        int publisher = family.LastIndexOf('_');
        return publisher > 0 ? family[..publisher] : family;
    }

    private static string ExecutableAppName(string path) =>
        DesktopApps.FriendlyName(Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), path);

    private static string ProcessAppName(uint pid)
    {
        if (pid == 0) return "";
        try
        {
            using var process = Process.GetProcessById((int)pid);
            string key = process.ProcessName;
            try { return DesktopApps.FriendlyName(key.ToLowerInvariant(), process.MainModule?.FileName); }
            catch (System.ComponentModel.Win32Exception) { return DesktopApps.FriendlyName(key.ToLowerInvariant(), null); }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; }
    }

    private static List<string> BrowserScreenSharing()
    {
        const int topmost = 0x00000008;
        var sharing = new List<string>();
        Native.EnumWindows((window, _) =>
        {
            if (!Native.IsWindowVisible(window) || (Native.WindowStyle(window) & topmost) == 0 ||
                !Native.Class(window).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal)) return true;
            // Chromium's desktop and window sharing notification uses its status text as the window title.
            string title = Native.Title(window);
            bool isSharing = title.Contains(" is sharing your screen", StringComparison.Ordinal) ||
                title.Contains(" is sharing a window", StringComparison.Ordinal) ||
                title.Contains(" partage votre écran", StringComparison.Ordinal) ||
                title.Contains(" partage une fenêtre", StringComparison.Ordinal) ||
                title.StartsWith("Votre écran est partagé par le biais de", StringComparison.Ordinal);
            if (isSharing)
            {
                Native.GetWindowThreadProcessId(window, out uint pid);
                sharing.Add(ProcessAppName(pid));
            }
            return true;
        }, 0);
        return sharing;
    }
}
