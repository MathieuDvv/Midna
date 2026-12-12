using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Midna;

/// <summary>Shared motion timing for Midna-owned surfaces. Every helper honors the Windows animation setting.</summary>
internal static class Motion
{
    /// <summary>Hover and press easing, within the 70–100 ms range.</summary>
    internal const int HoverMilliseconds = 90;
    /// <summary>Menus, tooltips, and small panels, within the 100–140 ms range.</summary>
    internal const int SurfaceMilliseconds = 120;
    /// <summary>Distance a surface travels from its anchor while it appears, within 4–6 DIP.</summary>
    internal const double EntranceOffset = 5;

    internal static bool Enabled => SystemParameters.ClientAreaAnimation && !Quiet;

    /// <summary>Set while a game runs, so Midna's surfaces skip their animations.</summary>
    internal static bool Quiet { get; set; }

    internal static Duration Length(int milliseconds) => TimeSpan.FromMilliseconds(Enabled ? milliseconds : 0);

    internal static readonly IEasingFunction EaseOut = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });

    private static IEasingFunction Frozen(CubicEase ease) { ease.Freeze(); return ease; }

    /// <summary>
    /// Fades an already placed and sized surface in, travelling a few DIP from its anchor.
    /// The surface accepts input from the first frame; only its visuals move.
    /// </summary>
    /// <param name="fromAbove">True when the anchor sits above the surface, so the surface drops down into place.</param>
    internal static void Enter(UIElement surface, bool fromAbove)
    {
        surface.BeginAnimation(UIElement.OpacityProperty, null);
        if (!Enabled) return;
        var duration = TimeSpan.FromMilliseconds(SurfaceMilliseconds);
        surface.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop });
        var shift = surface.RenderTransform as TranslateTransform;
        if (shift is null || shift.IsFrozen)
        {
            if (surface.RenderTransform is not null && surface.RenderTransform != Transform.Identity) return;
            surface.RenderTransform = shift = new TranslateTransform();
        }
        shift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(fromAbove ? -EntranceOffset : EntranceOffset, 0, duration) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>Gives a popup the shared entrance each time it opens.</summary>
    internal static void EnterOnOpen(Popup popup, UIElement surface, Func<bool> fromAbove) =>
        popup.Opened += (_, _) => Enter(surface, fromAbove());
}
