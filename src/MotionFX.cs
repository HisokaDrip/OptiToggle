using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace OptiToggle
{
    /// <summary>120 Hz GPU-composited motion primitives and vector gauge sweep for OptiToggle.</summary>
    public static class MotionFX
    {
        private static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        private static readonly IEasingFunction SoftEase = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        private static readonly IEasingFunction SpringEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.20 };

        public static void EnsureTransform(FrameworkElement el)
        {
            if (el == null) return;
            TransformGroup tg = el.RenderTransform as TransformGroup;
            if (tg != null && tg.Children.Count >= 2 && tg.Children[0] is ScaleTransform && tg.Children[1] is TranslateTransform)
                return;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(1.0, 1.0));
            tg.Children.Add(new TranslateTransform(0.0, 0.0));
            el.RenderTransform = tg;
        }

        public static void SlideFadeIn(FrameworkElement el, double fromX, double fromY, int ms)
        {
            if (el == null) return;
            EnsureTransform(el);
            TransformGroup tg = (TransformGroup)el.RenderTransform;
            TranslateTransform tr = (TranslateTransform)tg.Children[1];

            el.BeginAnimation(UIElement.OpacityProperty, null);
            tr.BeginAnimation(TranslateTransform.XProperty, null);
            tr.BeginAnimation(TranslateTransform.YProperty, null);

            DoubleAnimation fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(120, ms - 20)))
            {
                EasingFunction = SoftEase,
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(fade, 120);

            el.Opacity = 1.0;
            el.BeginAnimation(UIElement.OpacityProperty, fade);

            if (Math.Abs(fromX) > 0.1)
            {
                DoubleAnimation ax = new DoubleAnimation(fromX, 0.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
                Timeline.SetDesiredFrameRate(ax, 120);
                tr.X = 0.0;
                tr.BeginAnimation(TranslateTransform.XProperty, ax);
            }
            if (Math.Abs(fromY) > 0.1)
            {
                DoubleAnimation ay = new DoubleAnimation(fromY, 0.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
                Timeline.SetDesiredFrameRate(ay, 120);
                tr.Y = 0.0;
                tr.BeginAnimation(TranslateTransform.YProperty, ay);
            }
        }

        public static void SpringModalOpen(FrameworkElement layer, FrameworkElement card)
        {
            if (layer != null)
            {
                DoubleAnimation bgFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = SoftEase, FillBehavior = FillBehavior.Stop };
                Timeline.SetDesiredFrameRate(bgFade, 120);
                layer.Opacity = 1.0;
                layer.BeginAnimation(UIElement.OpacityProperty, bgFade);
            }
            if (card == null) return;
            EnsureTransform(card);
            TransformGroup tg = (TransformGroup)card.RenderTransform;
            ScaleTransform sc = (ScaleTransform)tg.Children[0];
            TranslateTransform tr = (TranslateTransform)tg.Children[1];

            DoubleAnimation sx = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = SpringEase, FillBehavior = FillBehavior.Stop };
            DoubleAnimation sy = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = SpringEase, FillBehavior = FillBehavior.Stop };
            DoubleAnimation ty = new DoubleAnimation(12.0, 0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop };
            Timeline.SetDesiredFrameRate(sx, 120);
            Timeline.SetDesiredFrameRate(sy, 120);
            Timeline.SetDesiredFrameRate(ty, 120);

            sc.ScaleX = 1.0; sc.ScaleY = 1.0; tr.Y = 0.0;
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
            tr.BeginAnimation(TranslateTransform.YProperty, ty);
        }

        public static void SweepBarX(FrameworkElement bar, int ms)
        {
            if (bar == null) return;
            ScaleTransform st = bar.RenderTransform as ScaleTransform;
            if (st == null)
            {
                bar.RenderTransformOrigin = new Point(0.0, 0.5);
                st = new ScaleTransform(1.0, 1.0);
                bar.RenderTransform = st;
            }
            DoubleAnimation anim = new DoubleAnimation(0.04, 1.0, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = EaseOut,
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(anim, 120);
            st.ScaleX = 1.0;
            st.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        }

        public static void DrawArcGauge(Path arcPath, double centerX, double centerY, double radius, double ratio)
        {
            if (arcPath == null) return;
            double clamped = Math.Max(0.0, Math.Min(0.9999, ratio));
            if (clamped < 0.005)
            {
                arcPath.Data = null;
                return;
            }

            double startAngle = -90.0;
            double sweepAngle = clamped * 360.0;
            double endAngle = startAngle + sweepAngle;

            double radStart = startAngle * Math.PI / 180.0;
            double radEnd = endAngle * Math.PI / 180.0;

            Point startPt = new Point(centerX + radius * Math.Cos(radStart), centerY + radius * Math.Sin(radStart));
            Point endPt = new Point(centerX + radius * Math.Cos(radEnd), centerY + radius * Math.Sin(radEnd));

            PathFigure fig = new PathFigure { StartPoint = startPt, IsClosed = false };
            fig.Segments.Add(new ArcSegment
            {
                Point = endPt,
                Size = new Size(radius, radius),
                IsLargeArc = sweepAngle > 180.0,
                SweepDirection = SweepDirection.Clockwise
            });

            PathGeometry geo = new PathGeometry();
            geo.Figures.Add(fig);
            arcPath.Data = geo;
        }

        public static void AnimateArcGauge(Path arcPath, double centerX, double centerY, double radius, double fromRatio, double toRatio, int ms)
        {
            if (arcPath == null) return;
            Stopwatch sw = Stopwatch.StartNew();
            EventHandler handler = null;
            handler = delegate
            {
                double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / Math.Max(1.0, ms));
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                double cur = fromRatio + (toRatio - fromRatio) * eased;
                DrawArcGauge(arcPath, centerX, centerY, radius, cur);
                if (t >= 1.0) CompositionTarget.Rendering -= handler;
            };
            CompositionTarget.Rendering += handler;
        }
    }
}
