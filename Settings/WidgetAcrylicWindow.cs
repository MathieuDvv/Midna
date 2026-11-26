using System;

namespace Midna.Settings;

internal sealed class WidgetAcrylicWindow(nint anchor, int opacity, Action<bool> changed)
    : DesktopAcrylicSurface("Midna widget Acrylic", opacity)
{
    private FilePreviewMessage? area;
    private bool active;

    internal void Place(FilePreviewMessage bounds)
    {
        area = bounds;
        OnMaterialChanged();
    }

    protected override void OnMaterialChanged()
    {
        if (area is not { } bounds) return;
        bool live = IsAcrylicActive && PlaceBehind(anchor, bounds.Left, bounds.Top, bounds.Width, bounds.Height, bounds.Radius);
        if (!live) HideSurface();
        if (active == live) return;
        active = live;
        changed(live);
    }
}
