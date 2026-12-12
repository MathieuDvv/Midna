using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Midna;

internal static class PanelPopup
{
    internal static Popup Create(Button anchor, UIElement content, double padding)
    {
        var frame = new Border
        {
            Background = Theme.PopupSurface, BorderBrush = Theme.PopupStroke, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(padding), Child = content
        };
        var popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Custom, AllowsTransparency = true, StaysOpen = false,
            CustomPopupPlacementCallback = (size, target, _) =>
                [new CustomPopupPlacement(new Point((target.Width - size.Width) / 2, target.Height + 9), PopupPrimaryAxis.Horizontal)],
            Child = frame
        };
        PopupMaterial.Attach(popup, frame);
        Motion.EnterOnOpen(popup, frame, () => true);
        return popup;
    }
}
