using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Windows.Automation;
using Microsoft.Win32;

namespace Midna;

internal readonly record struct DesktopPrivacy(bool Camera, bool Microphone, bool ScreenSharing)
{
    private const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    internal static DesktopPrivacy Read(bool streamingCamera, bool discordSharing) => new(
        streamingCamera || CapabilityInUse("webcam"),
        CapabilityInUse("microphone") || MicrophoneActivity.IsActive(),
        discordSharing || CapabilityInUse("graphicsCaptureProgrammatic") || CapabilityInUse("graphicsCaptureWithoutBorder") ||
        BrowserScreenSharing());

    private static readonly Condition StopDiscordShare = new AndCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
        new OrCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Stop Streaming", PropertyConditionFlags.IgnoreCase),
            new PropertyCondition(AutomationElement.NameProperty, "Stop Sharing", PropertyConditionFlags.IgnoreCase),
            new PropertyCondition(AutomationElement.NameProperty, "Arrêter de streamer"),
            new PropertyCondition(AutomationElement.NameProperty, "Arrêter le partage")));

    internal static bool DiscordScreenSharing()
    {
        bool sharing = false;
        Native.EnumWindows((window, _) =>
        {
            if (Native.Class(window) != "Chrome_WidgetWin_1") return true;
            Native.GetWindowThreadProcessId(window, out uint pid);
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.ProcessName.ToLowerInvariant() is not ("discord" or "discordptb" or "discordcanary")) return true;
                // The local stop control is shown for the user's own stream.
                sharing = AutomationElement.FromHandle(window)?.FindFirst(TreeScope.Descendants, StopDiscordShare) is not null;
            }
            catch (Exception error) when (AppMenus.Unavailable(error) || error is System.ComponentModel.Win32Exception) { }
            return !sharing;
        }, 0);
        return sharing;
    }

    private static bool CapabilityInUse(string name)
    {
        try
        {
            using var capability = Registry.CurrentUser.OpenSubKey(ConsentStore + name);
            if (capability is null) return false;
            using var desktopApps = capability.OpenSubKey("NonPackaged");
            return HasActiveApp(capability) || desktopApps is not null && HasActiveApp(desktopApps);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static bool HasActiveApp(RegistryKey group)
    {
        foreach (string name in group.GetSubKeyNames())
        {
            if (name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase)) continue;
            using var app = group.OpenSubKey(name);
            if (app?.GetValue("LastUsedTimeStart") is long start && start > 0 &&
                app.GetValue("LastUsedTimeStop") is 0L) return true;
        }
        return false;
    }

    private static bool BrowserScreenSharing()
    {
        const int topmost = 0x00000008;
        bool sharing = false;
        Native.EnumWindows((window, _) =>
        {
            if (!Native.IsWindowVisible(window) || (Native.WindowStyle(window) & topmost) == 0 ||
                !Native.Class(window).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal)) return true;
            // Chromium's desktop and window sharing notification uses its status text as the window title.
            string title = Native.Title(window);
            sharing = title.Contains(" is sharing your screen", StringComparison.Ordinal) ||
                title.Contains(" is sharing a window", StringComparison.Ordinal) ||
                title.Contains(" partage votre écran", StringComparison.Ordinal) ||
                title.Contains(" partage une fenêtre", StringComparison.Ordinal) ||
                title.StartsWith("Votre écran est partagé par le biais de", StringComparison.Ordinal);
            return !sharing;
        }, 0);
        return sharing;
    }
}
