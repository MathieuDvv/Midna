using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Midna;

internal sealed class GamingModeToast : Window
{
    private const int WidthDip = 216, HeightDip = 68;
    private readonly Border glow;
    private readonly DispatcherTimer dismiss = new(DispatcherPriority.Background);

    internal GamingModeToast()
    {
        Title = "Midna Gaming Mode";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Width = WidthDip;
        Height = HeightDip;
        var accent = Theme.PopupFocus;
        glow = new Border
        {
            CornerRadius = new CornerRadius(27), BorderThickness = new Thickness(5),
            BorderBrush = accent, Margin = new Thickness(7, 9, 7, 9), Opacity = 0
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(Theme.Symbol("\uE7FC", 15, accent));
        var label = Theme.Label("Gaming Mode on", 13, true);
        label.Margin = new Thickness(9, 0, 0, 0);
        row.Children.Add(label);
        Content = new Grid
        {
            IsHitTestVisible = false,
            Children =
            {
                glow,
                new Border
                {
                    Margin = new Thickness(11, 13, 11, 13), Padding = new Thickness(10, 0, 10, 0),
                    Background = Theme.PopupSurface, BorderBrush = Theme.PopupStroke, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(20), Child = row
                }
            }
        };
        row.VerticalAlignment = VerticalAlignment.Center;
        SourceInitialized += (_, _) =>
        {
            nint handle = Native.Handle(this);
            Native.MakeToolWindow(handle);
            Native.IgnoreMouse(handle);
        };
        dismiss.Tick += (_, _) => Dismiss();
    }

    internal void Present(Native.Display display)
    {
        Dismiss();
        bool animate = Motion.Enabled && !SystemParameters.HighContrast;
        var bounds = display.Bounds;
        int width = display.Pixels(WidthDip), height = display.Pixels(HeightDip);
        int left = bounds.Left + (bounds.Width - width) / 2, top = bounds.Top + display.Pixels(17);
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        Native.Place(handle, new Native.Rect(left, top, left + width, top + height));
        if (animate)
        {
            BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                KeyFrames =
                {
                    new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                    new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130)), Motion.EaseOut),
                    new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1560))),
                    new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1820)))
                }
            });
            glow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, .28, TimeSpan.FromMilliseconds(360))
                { AutoReverse = true, EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
        }
        Show();
        dismiss.Interval = TimeSpan.FromMilliseconds(1820);
        dismiss.Start();
    }

    internal void Dismiss()
    {
        dismiss.Stop();
        if (IsVisible) Hide();
        BeginAnimation(OpacityProperty, null);
        glow.BeginAnimation(OpacityProperty, null);
    }
}
