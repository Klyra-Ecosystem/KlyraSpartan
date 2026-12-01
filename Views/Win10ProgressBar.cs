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
    /// Reproducao 1:1 para UWP do Windows.UI.Xaml.Controls.ProgressBar classico do Windows 10
    /// (SDK 10.0.19041.0 generic.xaml linhas 12152-12431):
    /// - Suporta modo Indeterminate (5 esferas com KeySpline="0.4,0,0.6,1", ciclo 3.917s),
    ///   modo Determinate (Value/Minimum/Maximum), ShowPaused e ShowError.
    /// </summary>
    public sealed class Win10ProgressBar : Canvas
    {
        public static readonly DependencyProperty IsIndeterminateProperty =
            DependencyProperty.Register(
                nameof(IsIndeterminate),
                typeof(bool),
                typeof(Win10ProgressBar),
                new PropertyMetadata(true, OnStateChanged));

        public static readonly DependencyProperty ShowPausedProperty =
            DependencyProperty.Register(
                nameof(ShowPaused),
                typeof(bool),
                typeof(Win10ProgressBar),
                new PropertyMetadata(false, OnStateChanged));

        public static readonly DependencyProperty ShowErrorProperty =
            DependencyProperty.Register(
                nameof(ShowError),
                typeof(bool),
                typeof(Win10ProgressBar),
                new PropertyMetadata(false, OnStateChanged));

        public static readonly DependencyProperty ValueProperty =
            DependencyProperty.Register(
                nameof(Value),
                typeof(double),
                typeof(Win10ProgressBar),
                new PropertyMetadata(0.0, OnVisualValueChanged));

        public static readonly DependencyProperty MinimumProperty =
            DependencyProperty.Register(
                nameof(Minimum),
                typeof(double),
                typeof(Win10ProgressBar),
                new PropertyMetadata(0.0, OnVisualValueChanged));

        public static readonly DependencyProperty MaximumProperty =
            DependencyProperty.Register(
                nameof(Maximum),
                typeof(double),
                typeof(Win10ProgressBar),
                new PropertyMetadata(100.0, OnVisualValueChanged));

        public static readonly DependencyProperty ForegroundProperty =
            DependencyProperty.Register(
                nameof(Foreground),
                typeof(Brush),
                typeof(Win10ProgressBar),
                new PropertyMetadata(new SolidColorBrush(Color.FromArgb(255, 0, 120, 215)), OnVisualValueChanged));

        public static readonly DependencyProperty TrackBackgroundProperty =
            DependencyProperty.Register(
                nameof(TrackBackground),
                typeof(Brush),
                typeof(Win10ProgressBar),
                new PropertyMetadata(new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)), OnVisualValueChanged));

        public bool IsIndeterminate
        {
            get => (bool)GetValue(IsIndeterminateProperty);
            set => SetValue(IsIndeterminateProperty, value);
        }

        public bool ShowPaused
        {
            get => (bool)GetValue(ShowPausedProperty);
            set => SetValue(ShowPausedProperty, value);
        }

        public bool ShowError
        {
            get => (bool)GetValue(ShowErrorProperty);
            set => SetValue(ShowErrorProperty, value);
        }

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public double Minimum
        {
            get => (double)GetValue(MinimumProperty);
            set => SetValue(MinimumProperty, value);
        }

        public double Maximum
        {
            get => (double)GetValue(MaximumProperty);
            set => SetValue(MaximumProperty, value);
        }

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public Brush TrackBackground
        {
            get => (Brush)GetValue(TrackBackgroundProperty);
            set => SetValue(TrackBackgroundProperty, value);
        }

        private readonly Rectangle _trackRect;
        private readonly Rectangle _fillRect;
        private readonly Ellipse[] _dots = new Ellipse[5];
        private readonly Stopwatch _clock = new Stopwatch();
        private bool _isLoaded;
        private bool _rendering;

        public Win10ProgressBar()
        {
            MinHeight = 3;
            Height = 4;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            IsHitTestVisible = false;

            _trackRect = new Rectangle
            {
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _fillRect = new Rectangle
            {
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };

            Children.Add(_trackRect);
            Children.Add(_fillRect);

            for (int i = 0; i < _dots.Length; i++)
            {
                var dot = new Ellipse
                {
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                };
                _dots[i] = dot;
                Children.Add(dot);
            }

            Loaded += (_, __) =>
            {
                _isLoaded = true;
                UpdateClip();
                UpdateSubscription();
            };

            Unloaded += (_, __) =>
            {
                _isLoaded = false;
                StopRendering(resetClock: true);
            };

            SizeChanged += (_, __) =>
            {
                UpdateClip();
                RenderVisuals();
            };

            RegisterPropertyChangedCallback(VisibilityProperty, (_, __) => UpdateSubscription());
        }

        private void UpdateClip()
        {
            double w = ActualWidth;
            double h = ActualHeight > 0 ? ActualHeight : (!double.IsNaN(Height) && Height > 0 ? Height : 4.0);
            if (w > 0 && h > 0)
            {
                Clip = new RectangleGeometry { Rect = new Rect(0, 0, w, h) };
            }
        }

        private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Win10ProgressBar bar)
            {
                bar.UpdateSubscription();
            }
        }

        private static void OnVisualValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Win10ProgressBar bar)
            {
                bar.RenderVisuals();
            }
        }

        private void UpdateSubscription()
        {
            if (!_isLoaded || Visibility != Visibility.Visible || !IsIndeterminate || ShowError)
            {
                StopRendering(resetClock: true);
                RenderVisuals();
                return;
            }

            if (ShowPaused)
            {
                StopRendering(resetClock: false);
                RenderVisuals();
                return;
            }

            StartRendering();
        }

        private void StartRendering()
        {
            if (_rendering) return;
            _rendering = true;
            if (_clock.ElapsedTicks == 0) _clock.Restart();
            else _clock.Start();
            CompositionTarget.Rendering += OnCompositionRendering;
            RenderVisuals();
        }

        private void StopRendering(bool resetClock)
        {
            if (_rendering)
            {
                _rendering = false;
                CompositionTarget.Rendering -= OnCompositionRendering;
            }

            if (resetClock) _clock.Reset();
            else _clock.Stop();
        }

        private void OnCompositionRendering(object sender, object e)
        {
            if (Visibility != Visibility.Visible || !IsIndeterminate || ShowPaused || ShowError)
            {
                UpdateSubscription();
                return;
            }
            RenderVisuals();
        }

        private void RenderVisuals()
        {
            if (Visibility != Visibility.Visible)
            {
                HideAll();
                return;
            }

            double width = ActualWidth;
            double height = ActualHeight > 0 ? ActualHeight : (!double.IsNaN(Height) && Height > 0 ? Height : 4.0);
            if (width <= 4.0 || height <= 1.0) return;

            Brush fg = Foreground ?? new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
            double pauseOpacity = ShowPaused ? 0.6 : 1.0;

            if (!IsIndeterminate)
            {
                for (int i = 0; i < _dots.Length; i++)
                {
                    _dots[i].Visibility = Visibility.Collapsed;
                }

                Brush bg = TrackBackground;
                if (bg != null)
                {
                    double trackH = Math.Min(2.0, height);
                    _trackRect.Fill = bg;
                    _trackRect.Width = width;
                    _trackRect.Height = trackH;
                    SetLeft(_trackRect, 0);
                    SetTop(_trackRect, (height - trackH) * 0.5);
                    _trackRect.Visibility = Visibility.Visible;
                }
                else
                {
                    _trackRect.Visibility = Visibility.Collapsed;
                }

                if (ShowError)
                {
                    _fillRect.Visibility = Visibility.Collapsed;
                    return;
                }

                double range = Math.Max(1e-6, Maximum - Minimum);
                double ratio = Win10ProgressRing.Clamp((Value - Minimum) / range, 0.0, 1.0);
                double fillWidth = width * ratio;

                if (fillWidth > 0.5)
                {
                    _fillRect.Fill = fg;
                    _fillRect.Opacity = pauseOpacity;
                    _fillRect.Width = fillWidth;
                    _fillRect.Height = height;
                    SetLeft(_fillRect, 0);
                    SetTop(_fillRect, 0);
                    _fillRect.Visibility = Visibility.Visible;
                }
                else
                {
                    _fillRect.Visibility = Visibility.Collapsed;
                }
                return;
            }

            // Indeterminate Mode (5 Windows 10 flying spheres)
            _trackRect.Visibility = Visibility.Collapsed;
            _fillRect.Visibility = Visibility.Collapsed;

            if (ShowError)
            {
                for (int i = 0; i < _dots.Length; i++)
                    _dots[i].Visibility = Visibility.Collapsed;
                return;
            }

            double dotDiameter = width <= 180.0 ? 3.0 : 4.0;
            dotDiameter = Math.Min(dotDiameter, Math.Max(3.0, height));
            double dotRadius = dotDiameter * 0.5;
            double ellipseOffset = width <= 180.0 ? 4.0 : (width <= 280.0 ? 6.0 : 7.0);
            double step = dotDiameter + ellipseOffset;
            double cy = height * 0.5;

            const int dotCount = 5;
            const double cycleDuration = 3.917;
            const double dotStagger = 0.167;
            const double dotLifetime = 3.000;

            double elapsed = (_clock.ElapsedTicks > 0) ? _clock.Elapsed.TotalSeconds : 1.75;
            double t = elapsed % cycleDuration;

            double containerStart = -(0.34 * width) - (4.0 * step);
            double containerEnd = 0.66 * width;
            double wellPos = 0.36 * width;
            double endPos = (0.66 * width) + 50.0;

            double containerX = containerStart + ((containerEnd - containerStart) * (t / cycleDuration));

            for (int i = 0; i < dotCount; i++)
            {
                Ellipse dot = _dots[i];
                double s = i * dotStagger;

                if (t < s || t >= s + dotLifetime)
                {
                    dot.Visibility = Visibility.Collapsed;
                    continue;
                }

                double initialStackX = ((dotCount - 1 - i) * step) + dotRadius;

                double bx;
                if (t < 0.5 + s)
                {
                    bx = -50.0 * (1.0 - (t / (0.5 + s)));
                }
                else if (t < 2.0 + s)
                {
                    bx = 0.0;
                }
                else
                {
                    bx = 100.0 * ((t - (2.0 + s)) / 1.0);
                }

                double ex;
                double local = t - s;
                if (local < 1.0)
                {
                    ex = wellPos * Win10ProgressRing.EvaluateKeySpline(local, 0.4, 0.0, 0.6, 1.0);
                }
                else if (local < 2.0)
                {
                    ex = wellPos;
                }
                else
                {
                    double exitU = local - 2.0;
                    double eased = Win10ProgressRing.EvaluateKeySpline(exitU, 0.4, 0.0, 0.6, 1.0);
                    ex = wellPos + ((endPos - wellPos) * eased);
                }

                double x = initialStackX + containerX + bx + ex;
                if (x < -dotRadius || x > width + dotRadius)
                {
                    dot.Visibility = Visibility.Collapsed;
                    continue;
                }

                dot.Width = dotDiameter;
                dot.Height = dotDiameter;
                dot.Fill = fg;
                dot.Opacity = pauseOpacity;
                SetLeft(dot, x - dotRadius);
                SetTop(dot, cy - dotRadius);
                dot.Visibility = Visibility.Visible;
            }
        }

        private void HideAll()
        {
            _trackRect.Visibility = Visibility.Collapsed;
            _fillRect.Visibility = Visibility.Collapsed;
            for (int i = 0; i < _dots.Length; i++)
            {
                _dots[i].Visibility = Visibility.Collapsed;
            }
        }
    }
}

