using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Midna;

internal static class PointerDrag
{
    internal static void Attach(Button button, Func<FrameworkElement> face, Action begin, Action<Native.Point> move,
        Action<Native.Point, bool> finish)
    {
        Native.Point? press = null;
        Ghost? ghost = null;
        bool following = false;
        Native.Point last = default;
        double opacity = 1;
        bool tipsEnabled = true;

        // Follow the pointer once per displayed frame, so the icon keeps up on fast displays.
        void Follow(bool on)
        {
            if (following == on) return;
            following = on;
            if (on) FrameClock.Tick += Frame;
            else FrameClock.Tick -= Frame;
        }

        void End(bool commit)
        {
            Follow(false);
            ghost?.Close();
            ghost = null;
            button.Opacity = opacity;
            ToolTipService.SetIsEnabled(button, tipsEnabled);
            finish(last, commit);
        }

        button.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (ghost is not null || !Native.GetCursorPos(out var pointer)) return;
            press = pointer;
            Follow(true);
        };
        button.PreviewMouseLeftButtonUp += (_, _) =>
        {
            press = null;
            if (ghost is null) Follow(false);
        };

        void Frame(TimeSpan now)
        {
            bool held = (Native.GetAsyncKeyState(1) & 0x8000) != 0;
            bool cancelled = !button.IsVisible || (Native.GetAsyncKeyState(0x1B) & 0x8000) != 0;
            if (ghost is null)
            {
                if (!held || cancelled || press is not { } start) { Follow(false); press = null; return; }
                if (!Native.GetCursorPos(out last)) return;
                var dpi = VisualTreeHelper.GetDpi(button);
                if (Math.Abs(last.X - start.X) < SystemParameters.MinimumHorizontalDragDistance * dpi.DpiScaleX &&
                    Math.Abs(last.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance * dpi.DpiScaleY) return;
                if (face() is not { ActualWidth: > 0, ActualHeight: > 0 } icon) return;
                press = null;
                ghost = new Ghost(icon, icon.PointFromScreen(new Point(start.X, start.Y)));
                if (button.IsMouseCaptured) button.ReleaseMouseCapture();
                tipsEnabled = ToolTipService.GetIsEnabled(button);
                if (button.ToolTip is ToolTip tip) tip.IsOpen = false;
                ToolTipService.SetIsEnabled(button, false);
                opacity = button.Opacity;
                button.Opacity = 0;
                begin();
                ghost.Follow(last);
                move(last);
                return;
            }
            if (cancelled) { End(false); return; }
            if (Native.GetCursorPos(out var pointer) && pointer != last)
            {
                last = pointer;
                ghost.Follow(last);
                move(last);
            }
            if (!held) End(true);
        }
    }

    internal static void Animate(TranslateTransform transform, double offset)
    {
        double from = transform.X;
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.X = offset;
        if (from != offset && Motion.Enabled)
            transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, offset, TimeSpan.FromMilliseconds(145))
                { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
    }

    private sealed class Ghost : Overlay
    {
        private readonly int width, height, grabX, grabY;

        internal Ghost(FrameworkElement icon, Point grab) : base("Midna dragged icon", true)
        {
            var dpi = VisualTreeHelper.GetDpi(icon);
            Width = icon.ActualWidth;
            Height = icon.ActualHeight;
            width = (int)Math.Ceiling(Width * dpi.DpiScaleX);
            height = (int)Math.Ceiling(Height * dpi.DpiScaleY);
            grabX = (int)Math.Round(Math.Clamp(grab.X, 0, Width) * dpi.DpiScaleX);
            grabY = (int)Math.Round(Math.Clamp(grab.Y, 0, Height) * dpi.DpiScaleY);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
                dc.DrawRectangle(new VisualBrush(icon) { Stretch = Stretch.Fill }, null, new Rect(0, 0, Width, Height));
            var snapshot = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            snapshot.Render(drawing);
            snapshot.Freeze();
            Content = new Image { Source = snapshot };
            SourceInitialized += (_, _) => Native.IgnoreMouse(Native.Handle(this));
        }

        internal void Follow(Native.Point pointer)
        {
            var bounds = new Native.Rect(pointer.X - grabX, pointer.Y - grabY,
                pointer.X - grabX + width, pointer.Y - grabY + height);
            if (!IsVisible) { Place(bounds); Show(); }
            Native.MoveWithoutRestacking(Native.Handle(this), bounds);
        }
    }
}
