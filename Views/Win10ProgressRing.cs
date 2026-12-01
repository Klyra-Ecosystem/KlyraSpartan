using System;
using System.Diagnostics;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace Klyra_Remastered.Views
{
    /// <summary>
    /// Reproducao 1:1 para UWP do Windows.UI.Xaml.Controls.ProgressRing classico do Windows 10
    /// (SDK 10.0.19041.0 generic.xaml):
    /// - 5 esferas (Small &lt; 36px) ou 6 esferas (Large &gt;= 36px), defasadas em -6° e 167ms;
    /// - 7 SplineDoubleKeyFrames exatos com avaliacao Bezier cubica (KeySpline):
    ///   0.000s (-110°) -> 0.433s (10°, spline 0.02,0.33,0.38,0.77) -> 1.200s (93°, linear)
    ///   -> 1.617s (205°, spline 0.57,0.17,0.95,0.75) -> 2.017s (357°, spline 0,0.19,0.07,0.72)
    ///   -> 2.783s (439°, linear) -> 3.217s (585°, spline 0,0,0.95,0.37), ciclo total 4.305s.
    /// </summary>
    public sealed class Win10ProgressRing : Canvas
    {
        public static readonly DependencyProperty IsActiveProperty =
            DependencyProperty.Register(
                nameof(IsActive),
                typeof(bool),
                typeof(Win10ProgressRing),
                new PropertyMetadata(true, OnStateChanged));

        public static readonly DependencyProperty ForegroundProperty =
            DependencyProperty.Register(
                nameof(Foreground),
                typeof(Brush),
                typeof(Win10ProgressRing),
                new PropertyMetadata(new SolidColorBrush(Color.FromArgb(255, 0, 120, 215)), OnBrushChanged));

        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        private readonly Ellipse[] _dots = new Ellipse[6];
        private readonly Stopwatch _clock = new Stopwatch();
        private bool _isLoaded;
        private bool _rendering;

        public Win10ProgressRing()
        {
            Width = 20;
            Height = 20;
            MinWidth = 14;
            MinHeight = 14;
            IsHitTestVisible = false;

            Brush defaultBrush = Foreground ?? new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
            for (int i = 0; i < _dots.Length; i++)
            {
                var dot = new Ellipse
                {
                    Fill = defaultBrush,
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                };
                _dots[i] = dot;
                Children.Add(dot);
            }

            Loaded += (_, __) =>
            {
                _isLoaded = true;
                UpdateSubscription();
            };

            Unloaded += (_, __) =>
            {
                _isLoaded = false;
                StopRendering();
            };

            SizeChanged += (_, __) => RenderFrame();
            RegisterPropertyChangedCallback(VisibilityProperty, (_, __) => UpdateSubscription());
        }

        private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Win10ProgressRing ring)
            {
                ring.UpdateSubscription();
            }
        }

        private static void OnBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Win10ProgressRing ring)
            {
                Brush b = ring.Foreground ?? new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
                for (int i = 0; i < ring._dots.Length; i++)
                {
                    ring._dots[i].Fill = b;
                }
            }
        }

        private void UpdateSubscription()
        {
            if (_isLoaded && Visibility == Visibility.Visible && IsActive)
            {
                StartRendering();
            }
            else
            {
                StopRendering();
            }
        }

        private void StartRendering()
        {
            if (_rendering) return;
            _rendering = true;
            _clock.Restart();
            CompositionTarget.Rendering += OnCompositionRendering;
            RenderFrame();
        }

        private void StopRendering()
        {
            if (_rendering)
            {
                _rendering = false;
                _clock.Stop();
                CompositionTarget.Rendering -= OnCompositionRendering;
            }
            for (int i = 0; i < _dots.Length; i++)
            {
                _dots[i].Visibility = Visibility.Collapsed;
            }
        }

        private void OnCompositionRendering(object sender, object e)
        {
            if (Visibility != Visibility.Visible || !IsActive)
            {
                StopRendering();
                return;
            }
            RenderFrame();
        }

        private void RenderFrame()
        {
            if (!IsActive || Visibility != Visibility.Visible)
            {
                for (int i = 0; i < _dots.Length; i++)
                    _dots[i].Visibility = Visibility.Collapsed;
                return;
            }

            double w = ActualWidth > 0 ? ActualWidth : (!double.IsNaN(Width) && Width > 0 ? Width : 20.0);
            double h = ActualHeight > 0 ? ActualHeight : (!double.IsNaN(Height) && Height > 0 ? Height : 20.0);
            double side = Math.Min(w, h);
            if (side < 6.0) return;

            int dotCount = side >= 36.0 ? 6 : 5;
            double dotDiameter = side <= 20.0 ? 2.4 : (side <= 30.0 ? 3.0 : side * 0.10);
            double dotRadius = Math.Max(1.15, dotDiameter * 0.5);
            double orbitRadius = Math.Max(2.0, (side * 0.5) - dotRadius - 0.5);
            double cx = w * 0.5;
            double cy = h * 0.5;

            const double cycleDuration = 4.305;
            const double dotStagger = 0.167;
            const double activeDuration = 3.217;

            double elapsed = _clock.IsRunning ? _clock.Elapsed.TotalSeconds : 0.90;
            double cycleTime = elapsed % cycleDuration;

            Brush brush = Foreground ?? new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));

            for (int i = 0; i < _dots.Length; i++)
            {
                Ellipse dot = _dots[i];
                if (i >= dotCount)
                {
                    dot.Visibility = Visibility.Collapsed;
                    continue;
                }

                double local = cycleTime - (i * dotStagger);
                if (local < 0.0 || local >= activeDuration)
                {
                    dot.Visibility = Visibility.Collapsed;
                    continue;
                }

                double angleDeg = EvaluateUwpRingAngle(local) - (i * 6.0);
                double rad = angleDeg * (Math.PI / 180.0);

                double x = cx + (orbitRadius * Math.Sin(rad));
                double y = cy - (orbitRadius * Math.Cos(rad));

                dot.Width = dotDiameter;
                dot.Height = dotDiameter;
                dot.Fill = brush;
                SetLeft(dot, x - dotRadius);
                SetTop(dot, y - dotRadius);
                dot.Visibility = Visibility.Visible;
            }
        }

        private static double EvaluateUwpRingAngle(double t)
        {
            if (t <= 0.0) return -110.0;

            if (t < 0.433)
            {
                double u = t / 0.433;
                return Lerp(-110.0, 10.0, EvaluateKeySpline(u, 0.02, 0.33, 0.38, 0.77));
            }

            if (t < 1.200)
            {
                double u = (t - 0.433) / (1.200 - 0.433);
                return Lerp(10.0, 93.0, u);
            }

            if (t < 1.617)
            {
                double u = (t - 1.200) / (1.617 - 1.200);
                return Lerp(93.0, 205.0, EvaluateKeySpline(u, 0.57, 0.17, 0.95, 0.75));
            }

            if (t < 2.017)
            {
                double u = (t - 1.617) / (2.017 - 1.617);
                return Lerp(205.0, 357.0, EvaluateKeySpline(u, 0.00, 0.19, 0.07, 0.72));
            }

            if (t < 2.783)
            {
                double u = (t - 2.017) / (2.783 - 2.017);
                return Lerp(357.0, 439.0, u);
            }

            {
                double u = Clamp((t - 2.783) / (3.217 - 2.783), 0.0, 1.0);
                return Lerp(439.0, 585.0, EvaluateKeySpline(u, 0.00, 0.00, 0.95, 0.37));
            }
        }

        private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

        internal static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        internal static double EvaluateKeySpline(double x, double x1, double y1, double x2, double y2)
        {
            if (x <= 0.0) return 0.0;
            if (x >= 1.0) return 1.0;
            if (Math.Abs(x1 - y1) < 1e-6 && Math.Abs(x2 - y2) < 1e-6) return x;

            double s = x;
            for (int iter = 0; iter < 6; iter++)
            {
                double inv = 1.0 - s;
                double bx = (3.0 * inv * inv * s * x1) + (3.0 * inv * s * s * x2) + (s * s * s) - x;
                if (Math.Abs(bx) < 1e-7) break;

                double dbx = (3.0 * inv * inv * x1) + (6.0 * inv * s * (x2 - x1)) + (3.0 * s * s * (1.0 - x2));
                if (Math.Abs(dbx) < 1e-7) break;

                s = Clamp(s - (bx / dbx), 0.0, 1.0);
            }

            double u = 1.0 - s;
            return (3.0 * u * u * s * y1) + (3.0 * u * s * s * y2) + (s * s * s);
        }
    }
}

