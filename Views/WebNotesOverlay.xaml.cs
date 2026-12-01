using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics.Display;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Input.Inking;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public sealed partial class WebNotesOverlay : UserControl
    {
        private Color _currentColor = Color.FromArgb(255, 232, 17, 35);
        private bool _isHighlighter;
        private int _noteCounter;

        public event EventHandler ExitRequested;
        public event EventHandler<string> StatusMessageRequested;

        public WebNotesOverlay()
        {
            this.InitializeComponent();
            WebInkCanvas.InkPresenter.InputDeviceTypes =
                CoreInputDeviceTypes.Mouse |
                CoreInputDeviceTypes.Pen |
                CoreInputDeviceTypes.Touch;
            ApplyDrawingAttributes();
            ApplyLocalization();
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Unloaded += WebNotesOverlay_Unloaded;
        }

        private void WebNotesOverlay_Unloaded(object sender, RoutedEventArgs e)
        {
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, ApplyLocalization);
        }

        public void ApplyLocalization()
        {
            ToolTipService.SetToolTip(PenToolButton, L.T("Notes_PenTooltip"));
            ToolTipService.SetToolTip(HighlighterToolButton, L.T("Notes_HighlighterTooltip"));
            ToolTipService.SetToolTip(EraserToolButton, L.T("Notes_EraserTooltip"));
            ToolTipService.SetToolTip(TypedNoteButton, L.T("Notes_TypedNoteTooltip"));

            ToolTipService.SetToolTip(InkRedBtn, L.T("Notes_ColorRed"));
            ToolTipService.SetToolTip(InkYellowBtn, L.T("Notes_ColorYellow"));
            ToolTipService.SetToolTip(InkBlueBtn, L.T("Notes_ColorBlue"));
            ToolTipService.SetToolTip(InkGreenBtn, L.T("Notes_ColorGreen"));
            ToolTipService.SetToolTip(InkBlackBtn, L.T("Notes_ColorBlack"));

            ClearInkButton.Content = L.T("Notes_ClearInk");
            ToolTipService.SetToolTip(SaveAnnotationButton, L.T("Notes_SaveTooltip"));
            SaveAnnotationLabel.Text = L.T("Common_Save");
            ToolTipService.SetToolTip(ExitAnnotationButton, L.T("Notes_ExitTooltip"));
            ExitAnnotationLabel.Text = L.T("Notes_Exit");
        }

        public void BeginSession(ImageSource pageSnapshot)
        {
            SnapshotImage.Source = pageSnapshot;
            WebInkCanvas.InkPresenter.StrokeContainer.Clear();
            StickyNotesCanvas.Children.Clear();
            _noteCounter = 0;
            SetToolMode(isPen: true, isHighlighter: false, isEraser: false);
        }

        private void ApplyDrawingAttributes()
        {
            var attr = new InkDrawingAttributes
            {
                Color = _currentColor,
                DrawAsHighlighter = _isHighlighter,
                IgnorePressure = false,
                FitToCurve = true,
                Size = _isHighlighter ? new Size(16, 22) : new Size(3, 3)
            };
            WebInkCanvas.InkPresenter.UpdateDefaultDrawingAttributes(attr);
        }

        private void SetToolMode(bool isPen, bool isHighlighter, bool isEraser)
        {
            _isHighlighter = isHighlighter;

            PenToolButton.Background = new SolidColorBrush(isPen ? Color.FromArgb(56, 255, 255, 255) : Colors.Transparent);
            PenToolButton.BorderThickness = new Thickness(0, 0, 0, isPen ? 3 : 0);

            HighlighterToolButton.Background = new SolidColorBrush(isHighlighter ? Color.FromArgb(56, 255, 255, 255) : Colors.Transparent);
            HighlighterToolButton.BorderThickness = new Thickness(0, 0, 0, isHighlighter ? 3 : 0);
            HighlighterToolButton.BorderBrush = new SolidColorBrush(Colors.White);

            EraserToolButton.Background = new SolidColorBrush(isEraser ? Color.FromArgb(56, 255, 255, 255) : Colors.Transparent);
            EraserToolButton.BorderThickness = new Thickness(0, 0, 0, isEraser ? 3 : 0);
            EraserToolButton.BorderBrush = new SolidColorBrush(Colors.White);

            if (isEraser)
            {
                WebInkCanvas.InkPresenter.InputProcessingConfiguration.Mode = InkInputProcessingMode.Erasing;
            }
            else
            {
                WebInkCanvas.InkPresenter.InputProcessingConfiguration.Mode = InkInputProcessingMode.Inking;
                ApplyDrawingAttributes();
            }
        }

        private void PenToolButton_Click(object sender, RoutedEventArgs e)
        {
            SetToolMode(true, false, false);
        }

        private void HighlighterToolButton_Click(object sender, RoutedEventArgs e)
        {
            _currentColor = Color.FromArgb(255, 255, 235, 0);
            SetToolMode(false, true, false);
        }

        private void EraserToolButton_Click(object sender, RoutedEventArgs e)
        {
            SetToolMode(false, false, true);
        }

        private void InkColor_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string hex && hex.Length == 7)
            {
                byte r = Convert.ToByte(hex.Substring(1, 2), 16);
                byte g = Convert.ToByte(hex.Substring(3, 2), 16);
                byte b = Convert.ToByte(hex.Substring(5, 2), 16);
                _currentColor = Color.FromArgb(255, r, g, b);
                if (WebInkCanvas.InkPresenter.InputProcessingConfiguration.Mode == InkInputProcessingMode.Erasing)
                {
                    SetToolMode(true, false, false);
                }
                else
                {
                    ApplyDrawingAttributes();
                }
            }
        }

        private void TypedNoteButton_Click(object sender, RoutedEventArgs e)
        {
            _noteCounter++;
            var noteBorder = new Border
            {
                Width = 220,
                Background = new SolidColorBrush(Color.FromArgb(250, 255, 249, 196)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 92, 45, 145)),
                BorderThickness = new Thickness(1, 4, 1, 1),
                Padding = new Thickness(8),
                ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY
            };

            var stack = new StackPanel { Spacing = 4 };
            var headerGrid = new Grid();
            headerGrid.Children.Add(new TextBlock
            {
                Text = L.F("Notes_NoteHeader", _noteCounter),
                FontSize = 11,
                FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 92, 45, 145)),
                VerticalAlignment = VerticalAlignment.Center
            });

            var deleteBtn = new Button
            {
                Content = "\uE711",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 10,
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(Colors.Transparent),
                Foreground = new SolidColorBrush(Colors.Black),
                BorderThickness = new Thickness(0)
            };
            deleteBtn.Click += (_, __) => StickyNotesCanvas.Children.Remove(noteBorder);
            headerGrid.Children.Add(deleteBtn);

            var box = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 64,
                FontSize = 12,
                PlaceholderText = L.T("Notes_NotePlaceholder"),
                Background = new SolidColorBrush(Colors.Transparent),
                Foreground = new SolidColorBrush(Colors.Black),
                BorderThickness = new Thickness(0)
            };

            stack.Children.Add(headerGrid);
            stack.Children.Add(box);
            noteBorder.Child = stack;

            noteBorder.ManipulationDelta += (s, args) =>
            {
                double x = Canvas.GetLeft(noteBorder) + args.Delta.Translation.X;
                double y = Canvas.GetTop(noteBorder) + args.Delta.Translation.Y;
                Canvas.SetLeft(noteBorder, Math.Max(0, x));
                Canvas.SetTop(noteBorder, Math.Max(0, y));
            };

            Canvas.SetLeft(noteBorder, 60 + (_noteCounter * 24) % 300);
            Canvas.SetTop(noteBorder, 50 + (_noteCounter * 24) % 220);
            StickyNotesCanvas.Children.Add(noteBorder);
            box.Focus(FocusState.Programmatic);
        }

        private void ClearInk_Click(object sender, RoutedEventArgs e)
        {
            WebInkCanvas.InkPresenter.StrokeContainer.Clear();
            StickyNotesCanvas.Children.Clear();
        }

        private async void SaveAnnotation_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    SuggestedFileName = $"WebNote_{DateTime.Now:yyyyMMdd_HHmmss}"
                };
                picker.FileTypeChoices.Add(L.T("Notes_PngImage"), new List<string> { ".png" });

                StorageFile file = await picker.PickSaveFileAsync();
                if (file == null) return;

                var rtb = new RenderTargetBitmap();
                await rtb.RenderAsync(CaptureSurface);
                IBuffer pixelBuffer = await rtb.GetPixelsAsync();
                DisplayInformation displayInfo = DisplayInformation.GetForCurrentView();

                using (IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.ReadWrite))
                {
                    BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        (uint)rtb.PixelWidth,
                        (uint)rtb.PixelHeight,
                        displayInfo.RawDpiX,
                        displayInfo.RawDpiY,
                        pixelBuffer.ToArray());

                    // Also render InkCanvas strokes on top if RenderTargetBitmap omits DirectInk layer
                    await encoder.FlushAsync();
                }

                StatusMessageRequested?.Invoke(this, L.T("Notes_SavedSuccess"));
            }
            catch
            {
                StatusMessageRequested?.Invoke(this, L.T("Notes_SaveError"));
            }
        }

        private void ExitAnnotation_Click(object sender, RoutedEventArgs e)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}

