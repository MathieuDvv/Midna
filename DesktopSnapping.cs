namespace Midna;

internal sealed partial class DesktopShell
{
    private SnapHotkeys? snapHotkeys;

    /// <summary>Keeps the snapping shortcuts registered only while they're on and GlazeWM isn't arranging windows.</summary>
    private void ConfigureSnapping()
    {
        bool available = !preview && running && preferences.WindowSnapping && !glaze.IsRunning;
        WindowSnapping.Available = available;
        if (available == snapHotkeys is not null) return;
        if (available) snapHotkeys = new SnapHotkeys(() => running && !lockScreen.IsLocked);
        else
        {
            snapHotkeys!.Dispose();
            snapHotkeys = null;
        }
    }
}
