using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Midna.Settings;

internal sealed partial class AcrylicTintSample : UserControl
{
    private double opacity;

    internal AcrylicTintSample()
    {
        InitializeComponent();
        Loaded += (_, _) => Update();
        ActualThemeChanged += (_, _) => Update();
    }

    internal double TintOpacity
    {
        set { opacity = value; Update(); }
    }

    private void Update()
    {
        if (Tint.Fill is AcrylicBrush acrylic) acrylic.TintOpacity = opacity;
    }
}
