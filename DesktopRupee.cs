using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Networking.Connectivity;

namespace Midna;

internal sealed partial class DesktopShell
{
    private volatile bool windowsSessionLocked;
    private HashSet<string>? rupeeKnownApps;
    private HashSet<string>? rupeeDrives;
    private string? rupeeNetwork;
    private bool pollingRupeeTriggers;
    private long nextRupeeTriggerPoll;

    private bool DesktopLocked => windowsSessionLocked || lockScreen.IsLocked;

    private void DesktopSessionSwitched(object? sender, SessionSwitchEventArgs args)
    {
        if (args.Reason == SessionSwitchReason.SessionUnlock)
        {
            windowsSessionLocked = false;
            app.Dispatcher.BeginInvoke(() =>
            {
                if (disposed) return;
                UpdateCaptureMonitor();
                NotifyRupeeUnlocked();
            });
        }
        else if (args.Reason == SessionSwitchReason.SessionLock)
        {
            windowsSessionLocked = true;
            app.Dispatcher.BeginInvoke(() =>
            {
                if (disposed) return;
                UpdateCaptureMonitor();
                rupeeWindow?.Hide();
            });
        }
    }

    private void NotifyRupeeUnlocked()
    {
        if (!disposed && !DesktopLocked) errands?.Notify(ErrandCadence.Unlocks, "");
    }

    /// <summary>Starts "when an app opens" routines for apps whose first window just appeared.</summary>
    private void WatchRupeeApps(IReadOnlyList<DesktopWindow> current)
    {
        if (errands is not { } service) { rupeeKnownApps = null; return; }
        var previous = rupeeKnownApps;
        rupeeKnownApps = current.Select(window => window.AppKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (previous is null || !service.Watches(ErrandCadence.AppOpens)) return;
        foreach (var window in current.Where(window => !previous.Contains(window.AppKey)).DistinctBy(window => window.AppKey))
            service.Notify(ErrandCadence.AppOpens, window.Name, window.AppKey);
    }

    /// <summary>Polls drives and the network only while a routine waits for them.</summary>
    private async void PollRupeeTriggers()
    {
        if (errands is not { } service || pollingRupeeTriggers || Environment.TickCount64 < nextRupeeTriggerPoll) return;
        nextRupeeTriggerPoll = Environment.TickCount64 + (gamingQuiet ? 10_000 : 3000);
        bool drives = service.Watches(ErrandCadence.DriveConnects), network = service.Watches(ErrandCadence.NetworkConnects);
        if (!drives) rupeeDrives = null;
        if (!network) rupeeNetwork = null;
        if (!drives && !network) return;
        pollingRupeeTriggers = true;
        try
        {
            var (driveNames, networkName) = await Task.Run(() => (drives ? ReadDrives() : null, network ? ReadNetworkName() : null));
            if (disposed || errands != service) return;
            if (driveNames is not null)
            {
                var previous = rupeeDrives;
                rupeeDrives = driveNames.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (previous is not null)
                    foreach (var (root, label) in driveNames.Where(drive => !previous.Contains(drive.Key)))
                        service.Notify(ErrandCadence.DriveConnects, label.Length == 0 ? root : $"{root} {label}");
            }
            if (networkName is not null)
            {
                var previous = rupeeNetwork;
                rupeeNetwork = networkName;
                if (previous is not null && networkName.Length > 0 && networkName != previous)
                    service.Notify(ErrandCadence.NetworkConnects, networkName);
            }
        }
        finally { pollingRupeeTriggers = false; }

        static Dictionary<string, string> ReadDrives()
        {
            var drives = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType is DriveType.Network or DriveType.Ram || !drive.IsReady) continue;
                    drives[drive.Name.TrimEnd('\\')] = drive.VolumeLabel;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return drives;
        }

        // The Wi-Fi network's name, or the connection profile's name for other networks; empty while offline.
        static string? ReadNetworkName()
        {
            try
            {
                var profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile is null) return "";
                if (profile.IsWlanConnectionProfile && profile.WlanConnectionProfileDetails?.GetConnectedSsid() is { Length: > 0 } ssid) return ssid;
                return profile.ProfileName ?? "";
            }
            catch (COMException) { return null; }
        }
    }

    private void UpdateRupee()
    {
        var pending = errands?.Inbox.Reverse().ToArray() ?? [];
        foreach (var (bar, _) in bars.Values)
        {
            bar.UpdateRupee(errands?.Status);
            bar.UpdateRupeeDots(pending, rupeeWindow?.SelectedRunId);
        }
    }

    private void ShineRupee()
    {
        foreach (var (bar, _) in bars.Values)
            if (bar.IsVisible) bar.ShineRupee();
    }

    private void StartFocusTimer(int minutes)
    {
        dock.StartFocusTimer(minutes);
        UpdateDockApps();
    }

    private void PresentRupee(MenuBar bar, bool toggle, Guid? selection = null, DesktopWindow? about = null)
    {
        if (disposed || DesktopLocked || !bar.IsVisible || errands is not { } service) return;
        // Offer the app the user was working in, unless the composer is only being shown again.
        bool reopening = rupeeWindow?.IsVisible == true;
        if (rupeeWindow is null)
        {
            rupeeWindow = new(service);
            rupeeWindow.SelectionChanged += UpdateRupee;
            rupeeWindow.Closed += (_, _) => rupeeWindow = null;
        }
        if (!reopening || about is not null)
            rupeeWindow.SetContext(ErrandContext.From(about ?? (focused is { } window && Native.IsWindow(window.Handle) ? window : null)));
        rupeeWindow.Present(bar, toggle, selection);
    }

    private void SendSearchErrand(string? text)
    {
        if (DesktopLocked || errands is not { } service) return;
        var monitor = Native.MonitorFromWindow(searchWindow, 2);
        var bar = bars.Values.Select(item => item.Bar).FirstOrDefault(item => item.IsVisible && item.Display.Handle == monitor)
            ?? bars.Values.Select(item => item.Bar).FirstOrDefault(item => item.IsVisible);
        if (bar is null) return;
        var about = searchForeground is { } window && Native.IsWindow(window.Handle) ? window : null;
        PresentRupee(bar, toggle: false, about: about);
        if (!string.IsNullOrWhiteSpace(text) && !service.Submit(text, null, ErrandContext.From(about)))
            rupeeWindow?.ShowDraft(text);
    }

    private void ConfigureRupee()
    {
        if (!preferences.RupeeEnabled) { StopRupee(); return; }
        if (errands is null)
        {
            errands = new(Path.GetDirectoryName(settingsFile)!, () => windows, () => DesktopLocked)
                { StartFocusTimer = StartFocusTimer, ShowMidnaSettings = () => ShowSettings(null) };
            errands.Changed += UpdateRupee;
            errands.Completed += ShineRupee;
        }
        errands.Model = RupeeModel.Resolve(preferences.RupeeModelId);
        errands.VoiceEnabled = preferences.RupeeVoice;
        UpdateRupee();
    }

    private void StopRupee()
    {
        if (errands is not { } service) return;
        errands = null;
        service.Changed -= UpdateRupee;
        service.Completed -= ShineRupee;
        rupeeWindow?.Close();
        service.Dispose();
    }
}
