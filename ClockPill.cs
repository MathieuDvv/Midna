using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Midna;

/// <summary>
/// The date and time. When something changes, they roll away for a moment and a white or black pill shows it in their place.
/// The pill has the width of the clock, so nothing beside it moves.
/// </summary>
internal sealed class ClockPill : Border
{
    internal const string Fill = "Midna.ClockFill", Ink = "Midna.ClockInk";
    private const int RollMilliseconds = 170, MeterWidth = 58;
    private const double RollDistance = 13, Inset = 13;
    private readonly TextBlock clock = Label("", MenuBar.BarForeground);
    private readonly Border pill = new() { Opacity = 0, IsHitTestVisible = false };
    private readonly ContentControl note = new()
    {
        Focusable = false, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Inset, 0, Inset, 0)
    };
    private readonly Ellipse unread = new()
    {
        Width = 6, Height = 6, Fill = Theme.Brush("#EF4444"), Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0)
    };
    private readonly Slot slot = new();
    private readonly DispatcherTimer rest = new();
    private bool showing;

    internal ClockPill()
    {
        pill.SetResourceReference(BackgroundProperty, Fill);
        // Centers the visible characters with the icons beside them.
        clock.Margin = new Thickness(Inset, 2, Inset, 0);
        clock.RenderTransform = new TranslateTransform();
        note.RenderTransform = new TranslateTransform();
        slot.Children.Add(clock);
        slot.Children.Add(unread);
        slot.Children.Add(pill);
        slot.Children.Add(note);
        ClipToBounds = true;
        Child = slot;
        SizeChanged += (_, _) => pill.CornerRadius = new CornerRadius(ActualHeight / 2);
        rest.Tick += (_, _) => Rest();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Rest(animate: false); };
    }

    internal string Time { set => clock.Text = value; }

    internal bool Unread { set => unread.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }

    internal void Show(FeedbackNote value)
    {
        if (!IsVisible) return;
        note.Content = Draw(value);
        rest.Stop();
        rest.Interval = TimeSpan.FromMilliseconds(value.Milliseconds);
        rest.Start();
        // Holding a volume key updates the note in place; only the first one rolls in.
        if (showing) return;
        showing = true;
        Roll(clock, note, up: true, animate: true);
    }

    private void Rest(bool animate = true)
    {
        rest.Stop();
        if (!showing) return;
        showing = false;
        Roll(note, clock, up: false, animate);
    }

    private void Roll(FrameworkElement from, FrameworkElement to, bool up, bool animate)
    {
        // The clock is hidden rather than collapsed, because its size is the pill's size.
        var gone = from == clock ? Visibility.Hidden : Visibility.Collapsed;
        to.Visibility = Visibility.Visible;
        pill.Opacity = up ? 1 : 0;
        if (!animate || !Motion.Enabled)
        {
            pill.BeginAnimation(OpacityProperty, null);
            foreach (var item in new[] { from, to })
            {
                item.BeginAnimation(OpacityProperty, null);
                item.RenderTransform.BeginAnimation(TranslateTransform.YProperty, null);
            }
            from.Visibility = gone;
            return;
        }
        double distance = up ? RollDistance : -RollDistance;
        var length = TimeSpan.FromMilliseconds(RollMilliseconds);
        var leave = new DoubleAnimation(1, 0, length) { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop };
        leave.Completed += (_, _) => { if (showing == (from == clock)) from.Visibility = gone; };
        from.BeginAnimation(OpacityProperty, leave);
        to.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, length) { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
        pill.BeginAnimation(OpacityProperty, new DoubleAnimation(up ? 0 : 1, up ? 1 : 0, length) { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
        Slide(from, 0, -distance);
        Slide(to, distance, 0);

        void Slide(FrameworkElement item, double start, double end) => item.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(start, end, length) { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
    }

    private static UIElement Draw(FeedbackNote value)
    {
        // The last item gets what is left, so a long name ends in an ellipsis.
        var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        if (value.Rupee is not null)
        {
            var gem = Icons.Brand(BrandGlyphs.Rupee, 13, Brushes.White);
            gem.SetResourceReference(Shape.FillProperty, Ink);
            Add(gem);
        }
        else if (value.Glyph.Length > 0)
        {
            var glyph = Theme.Symbol(value.Glyph, 14, Brushes.White);
            glyph.SetResourceReference(TextBlock.ForegroundProperty, Ink);
            Add(glyph);
        }
        if (value.Space is { } spaces)
        {
            var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int space = 1; space <= Math.Min(spaces.Count, 6); space++)
            {
                bool current = space == spaces.Current;
                var dot = Bar(current ? 14 : 5, 5, current ? 1 : .35);
                dot.Margin = new Thickness(space == 1 ? 0 : 3, 0, 0, 0);
                dots.Children.Add(dot);
            }
            Add(dots);
        }
        if (value.Level is { } level)
        {
            var meter = new Grid { Width = MeterWidth, Height = 5, VerticalAlignment = VerticalAlignment.Center };
            meter.Children.Add(Bar(MeterWidth, 5, .25));
            if (level > 0)
            {
                var filled = Bar(Math.Max(5, MeterWidth * Math.Clamp(level, 0, 1)), 5, 1);
                filled.HorizontalAlignment = HorizontalAlignment.Left;
                meter.Children.Add(filled);
            }
            Add(meter);
        }
        if (value.Text.Length > 0) Add(Label(value.Text, Ink));
        return row;

        void Add(FrameworkElement item)
        {
            if (row.Children.Count > 0) item.Margin = new Thickness(7, 0, 0, 0);
            row.Children.Add(item);
        }
    }

    private static Border Bar(double width, double height, double opacity)
    {
        var bar = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(height / 2), Opacity = opacity };
        bar.SetResourceReference(BackgroundProperty, Ink);
        return bar;
    }

    private static TextBlock Label(string text, string color)
    {
        var label = new TextBlock
        {
            Text = text, FontFamily = Theme.UiFont, FontSize = 13, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, color);
        return label;
    }

    /// <summary>Takes its size from its first child alone. The others have to fit in it.</summary>
    private sealed class Slot : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            var size = new Size();
            for (int index = 0; index < Children.Count; index++)
            {
                Children[index].Measure(index == 0 ? available : size);
                if (index == 0) size = Children[0].DesiredSize;
            }
            return size;
        }

        protected override Size ArrangeOverride(Size final)
        {
            foreach (UIElement child in Children) child.Arrange(new Rect(final));
            return final;
        }
    }
}
