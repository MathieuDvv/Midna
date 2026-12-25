using System;
using System.Linq;
using System.Windows.Threading;

namespace Midna;

/// <summary>Feeds the menu bar clock and the panels that hang from the bar.</summary>
internal sealed partial class DesktopShell
{
    private DesktopFeedback? feedback;
    private NotificationFeed? notifications;
    private NativePanelGuard? nativePanels;

    private void ConfigureFeedback()
    {
        if (!preview && preferences.ClockFeedback) feedback ??= new DesktopFeedback(ShowFeedback);
        else StopFeedback();
        UpdateFeedback();
    }

    private void ShowFeedback(FeedbackNote note) => app.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        if (!running) return;
        foreach (var (bar, _) in bars.Values) bar.ShowFeedback(note);
    }));

    private void UpdateFeedback()
    {
        bool visible = !DesktopLocked && bars.Values.Any(pair => pair.Bar.IsVisible);
        keyboard?.EnablePanelChords(visible);
        if (!preview) nativePanels ??= new NativePanelGuard(TogglePanel);
        if (nativePanels is not null) nativePanels.Enabled = visible;
        if (notifications is not null) notifications.Paused = !visible || gamingQuiet;
        if (feedback is null) return;
        feedback.Paused = !visible || gamingQuiet;
        feedback.Update(dock.FocusTimer, errands?.Status);
    }

    private void StopFeedback()
    {
        feedback?.Dispose();
        feedback = null;
    }
}
