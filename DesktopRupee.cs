using System;
using System.Linq;
using System.IO;
using Microsoft.Win32;

namespace Midna;

internal sealed partial class DesktopShell
{
    private volatile bool rupeeSessionLocked;

    private bool RupeeLocked() => rupeeSessionLocked || lockScreen.IsLocked;

    private void RupeeSessionSwitched(object? sender, SessionSwitchEventArgs args)
    {
        if (args.Reason == SessionSwitchReason.SessionUnlock) rupeeSessionLocked = false;
        else if (args.Reason == SessionSwitchReason.SessionLock)
        {
            rupeeSessionLocked = true;
            app.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) rupeeWindow?.Hide(); }));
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

    private void PresentRupee(MenuBar bar, bool toggle, Guid? selection = null)
    {
        if (disposed || RupeeLocked() || !bar.IsVisible || errands is not { } service) return;
        if (rupeeWindow is null)
        {
            rupeeWindow = new(service);
            rupeeWindow.SelectionChanged += UpdateRupee;
            rupeeWindow.Closed += (_, _) => rupeeWindow = null;
        }
        rupeeWindow.Present(bar, toggle, selection);
    }

    private void SendSearchErrand(string? text)
    {
        if (RupeeLocked() || errands is not { } service) return;
        var monitor = Native.MonitorFromWindow(searchWindow, 2);
        var bar = bars.Values.Select(item => item.Bar).FirstOrDefault(item => item.IsVisible && item.Display.Handle == monitor)
            ?? bars.Values.Select(item => item.Bar).FirstOrDefault(item => item.IsVisible);
        if (bar is null) return;
        PresentRupee(bar, toggle: false);
        if (!string.IsNullOrWhiteSpace(text) && !service.Submit(text))
            rupeeWindow?.ShowDraft(text);
    }

    private void ConfigureRupee()
    {
        if (!preferences.RupeeEnabled) { StopRupee(); return; }
        if (errands is null)
        {
            errands = new(Path.GetDirectoryName(settingsFile)!, () => windows, RupeeLocked)
                { StartFocusTimer = StartFocusTimer, ShowMidnaSettings = () => ShowSettings(null) };
            errands.Changed += UpdateRupee;
            errands.Completed += ShineRupee;
        }
        errands.Model = RupeeModel.Resolve(preferences.RupeeModelId);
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
