using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public sealed partial class BrowserPopupWindow : UserControl
    {
        private bool _isClosed;
        private readonly Dictionary<ulong, string> _pendingNavigations = new Dictionary<ulong, string>();
        private DateTime _lastDownloadStartedUtc = DateTime.MinValue;
        private string _lastCommittedPopupUrl;

        public event EventHandler CloseRequested;
        public event EventHandler BringToFrontRequested;
        public event EventHandler<string> PromoteToTabRequested;

        public string CurrentUrl { get; private set; } = string.Empty;
        public CoreWebView2 CoreWebView => PopupWebView?.CoreWebView2;

        public BrowserPopupWindow()
        {
            this.InitializeComponent();
            ApplyLocalization();
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Unloaded += BrowserPopupWindow_Unloaded;

            PopupErrorOverlay.RetryRequested += (s, retryUrl) =>
            {
                PopupErrorOverlay.Visibility = Visibility.Collapsed;
                PopupWebView.Visibility = Visibility.Visible;
                if (!string.IsNullOrWhiteSpace(retryUrl) && PopupWebView?.CoreWebView2 != null)
                {
                    try { PopupWebView.CoreWebView2.Navigate(retryUrl); } catch { }
                }
            };

            PopupErrorOverlay.SearchWebRequested += (s, query) =>
            {
                PromoteToTabRequested?.Invoke(this, query);
                RequestClose();
            };
        }

        private void BrowserPopupWindow_Unloaded(object sender, RoutedEventArgs e)
        {
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, ApplyLocalization);
        }

        public void ApplyLocalization()
        {
            if (string.IsNullOrWhiteSpace(CurrentUrl))
            {
                PopupTitleText.Text = L.T("Common_Loading");
            }
            ToolTipService.SetToolTip(PopupOpenInTabButton, L.T("Popup_OpenInTabTooltip"));
            ToolTipService.SetToolTip(PopupCloseButton, L.T("Popup_CloseTooltip"));
            ToolTipService.SetToolTip(PopupResizeGrip, L.T("Popup_ResizeTooltip"));
        }

        public async Task<CoreWebView2> InitializePopupCoreWebView2Async(
            bool isDark,
            string initialUriHint,
            Action<CoreWebView2WebMessageReceivedEventArgs> autofillHandler,
            Action<string> openUrlInNewTab,
            Action<string> openUrlInNewWindow,
            Action<PendingSitePermissionRequest> showPermissionBar)
        {
            if (!string.IsNullOrWhiteSpace(initialUriHint))
            {
                CurrentUrl = initialUriHint;
                UpdateUrlVisuals(initialUriHint);
            }

            await PopupWebView.EnsureCoreWebView2Async();

            if (_isClosed || PopupWebView.CoreWebView2 == null)
            {
                return null;
            }

            CoreWebView2 core = PopupWebView.CoreWebView2;

            // Subscribe strictly to CoreWebView2 (main-frame only, never <iframe> subframes!)
            core.DownloadStarting += (s, dlArgs) =>
            {
                _lastDownloadStartedUtc = DateTime.UtcNow;
                var ignoredDl = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isClosed) return;
                    PopupErrorOverlay.Visibility = Visibility.Collapsed;
                    PopupWebView.Visibility = Visibility.Visible;
                    if (!string.IsNullOrWhiteSpace(_lastCommittedPopupUrl))
                    {
                        CurrentUrl = _lastCommittedPopupUrl;
                        UpdateUrlVisuals(_lastCommittedPopupUrl);
                    }
                });
            };

            core.NavigationStarting += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Uri) &&
                    (e.Uri.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                     e.Uri.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase)))
                {
                    e.Cancel = true;
                    return;
                }

                ulong navId = e.NavigationId;
                string navUri = e.Uri;

                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isClosed) return;
                    if (!string.IsNullOrWhiteSpace(navUri))
                    {
                        if (_pendingNavigations.Count > 32) _pendingNavigations.Clear();
                        _pendingNavigations[navId] = navUri;
                    }
                    PopupErrorOverlay.Visibility = Visibility.Collapsed;
                    PopupWebView.Visibility = Visibility.Visible;
                    PopupLoadingBar.Visibility = Visibility.Visible;
                    if (!string.IsNullOrWhiteSpace(navUri) && !navUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        UpdateUrlVisuals(navUri);
                    }
                });
            };

            core.NavigationCompleted += (s, e) =>
            {
                ulong navId = e.NavigationId;
                bool isSuccess = e.IsSuccess;
                CoreWebView2WebErrorStatus status = e.WebErrorStatus;

                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    if (_isClosed) return;
                    PopupLoadingBar.Visibility = Visibility.Collapsed;

                    string attemptedUri = CurrentUrl;
                    if (_pendingNavigations.TryGetValue(navId, out string tracked))
                    {
                        attemptedUri = tracked;
                        _pendingNavigations.Remove(navId);
                    }

                    if (!isSuccess)
                    {
                        bool ignoreAbort =
                            status == CoreWebView2WebErrorStatus.OperationCanceled ||
                            status == CoreWebView2WebErrorStatus.ConnectionAborted ||
                            status == CoreWebView2WebErrorStatus.ValidAuthenticationCredentialsRequired ||
                            status == CoreWebView2WebErrorStatus.Unknown ||
                            (DateTime.UtcNow - _lastDownloadStartedUtc) < TimeSpan.FromSeconds(5.0);

                        if (!ignoreAbort && status != CoreWebView2WebErrorStatus.Disconnected)
                        {
                            await Task.Delay(250);
                            if (_isClosed) return;
                            if ((DateTime.UtcNow - _lastDownloadStartedUtc) < TimeSpan.FromSeconds(5.0))
                            {
                                ignoreAbort = true;
                            }
                        }

                        if (!ignoreAbort)
                        {
                            PopupWebView.Visibility = Visibility.Collapsed;
                            PopupErrorOverlay.ShowNavigationError(attemptedUri, status);
                            PopupErrorOverlay.Visibility = Visibility.Visible;
                        }
                        return;
                    }

                    if (PopupWebView?.CoreWebView2 != null)
                    {
                        string src = PopupWebView.CoreWebView2.Source;
                        if (!string.IsNullOrWhiteSpace(src))
                        {
                            CurrentUrl = src;
                            _lastCommittedPopupUrl = src;
                            UpdateUrlVisuals(src);
                        }
                        string title = PopupWebView.CoreWebView2.DocumentTitle;
                        if (!string.IsNullOrWhiteSpace(title))
                        {
                            PopupTitleText.Text = title;
                        }
                        try
                        {
                            await PopupWebView.ExecuteScriptAsync(AutofillService.Instance.BuildPushProfilesScript());
                        }
                        catch { }
                    }
                });
            };

            ApplyTheme(isDark);
            WebView2NativeUiHandler.ConfigureWebView2Engine(PopupWebView, core, isDark);

            WebView2NativeUiHandler.AttachShieldHandlers(
                PopupWebView,
                core,
                () => this.RequestedTheme,
                openUrlInNewTab,
                openUrlInNewWindow,
                showPermissionBar,
                statusText =>
                {
                    if (_isClosed) return;
                    if (string.IsNullOrWhiteSpace(statusText))
                    {
                        PopupStatusLinkBorder.Visibility = Visibility.Collapsed;
                        PopupStatusLinkText.Text = string.Empty;
                    }
                    else
                    {
                        PopupStatusLinkText.Text = statusText;
                        PopupStatusLinkBorder.Visibility = Visibility.Visible;
                    }
                });

            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                AutofillService.Instance.BuildDocumentCreatedScript());
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                WebViewFileDropService.BuildDocumentCreatedScript());

            WebViewFileDropService.Attach(PopupWebView, core);

            if (autofillHandler != null)
            {
                PopupWebView.WebMessageReceived += (s, args) => autofillHandler(args);
            }

            core.DocumentTitleChanged += (sender, evt) =>
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isClosed) return;
                    if (!string.IsNullOrWhiteSpace(sender.DocumentTitle))
                    {
                        PopupTitleText.Text = sender.DocumentTitle;
                    }
                });
            };

            core.SourceChanged += (sender, evt) =>
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isClosed) return;
                    string src = sender.Source;
                    if (!string.IsNullOrWhiteSpace(src))
                    {
                        CurrentUrl = src;
                        UpdateUrlVisuals(src);
                    }
                });
            };

            core.FaviconChanged += (sender, evt) =>
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isClosed) return;
                    try
                    {
                        string fav = sender.FaviconUri;
                        if (!string.IsNullOrWhiteSpace(fav) && Uri.TryCreate(fav, UriKind.Absolute, out Uri favUri))
                        {
                            PopupFaviconImage.Source = new BitmapImage(favUri) { DecodePixelWidth = 32 };
                            PopupFaviconImage.Visibility = Visibility.Visible;
                            PopupDefaultGlyph.Visibility = Visibility.Collapsed;
                        }
                    }
                    catch { }
                });
            };

            // Automatically close popup when OAuth login calls window.close()
            core.WindowCloseRequested += (sender, evt) =>
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    RequestClose();
                });
            };

            return core;
        }

        public void ApplyTheme(bool isDark)
        {
            this.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
            WebView2NativeUiHandler.ApplyThemeSurface(PopupWebView, PopupWebView?.CoreWebView2, isDark);
        }

        private void UpdateUrlVisuals(string url)
        {
            PopupUrlText.Text = url ?? string.Empty;
            if (!string.IsNullOrEmpty(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                PopupSslIcon.Glyph = "\uE72E";
                PopupSslIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 16, 124, 16));
            }
            else if (!string.IsNullOrEmpty(url) && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                PopupSslIcon.Glyph = "\uE785";
                PopupSslIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 202, 80, 16));
            }
            else
            {
                PopupSslIcon.Glyph = "\uE946";
                PopupSslIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 130, 130, 130));
            }
        }

        private void RootPopup_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            BringToFrontRequested?.Invoke(this, EventArgs.Empty);
        }

        private void TitleBar_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            BringToFrontRequested?.Invoke(this, EventArgs.Empty);

            Canvas host = this.Parent as Canvas;
            double maxW = (host != null && host.ActualWidth > 0) ? host.ActualWidth : Window.Current.Bounds.Width;
            double maxH = (host != null && host.ActualHeight > 0) ? host.ActualHeight : Window.Current.Bounds.Height;

            double nextLeft = Canvas.GetLeft(this) + e.Delta.Translation.X;
            double nextTop = Canvas.GetTop(this) + e.Delta.Translation.Y;

            nextLeft = Math.Max(-this.Width + 100, Math.Min(maxW - 80, nextLeft));
            nextTop = Math.Max(0, Math.Min(maxH - 42, nextTop));

            Canvas.SetLeft(this, nextLeft);
            Canvas.SetTop(this, nextTop);
        }

        private void ResizeGrip_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            BringToFrontRequested?.Invoke(this, EventArgs.Empty);

            Canvas host = this.Parent as Canvas;
            double maxW = (host != null && host.ActualWidth > 0) ? host.ActualWidth : Window.Current.Bounds.Width;
            double maxH = (host != null && host.ActualHeight > 0) ? host.ActualHeight : Window.Current.Bounds.Height;

            double newW = Math.Max(320, Math.Min(maxW - 16, this.Width + e.Delta.Translation.X));
            double newH = Math.Max(240, Math.Min(maxH - 16, this.Height + e.Delta.Translation.Y));

            this.Width = newW;
            this.Height = newH;
        }

        private void PopupCloseButton_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            PopupCloseButton.Background = new SolidColorBrush(Color.FromArgb(255, 232, 17, 35));
            PopupCloseIcon.Foreground = new SolidColorBrush(Colors.White);
        }

        private void PopupCloseButton_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            PopupCloseButton.Background = new SolidColorBrush(Colors.Transparent);
            bool isDark = this.ActualTheme == ElementTheme.Dark;
            PopupCloseIcon.Foreground = new SolidColorBrush(isDark ? Colors.White : Color.FromArgb(255, 31, 31, 31));
        }

        private void OpenInTabButton_Click(object sender, RoutedEventArgs e)
        {
            string url = CurrentUrl;
            if (!string.IsNullOrWhiteSpace(url) && !url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            {
                PromoteToTabRequested?.Invoke(this, url);
                RequestClose();
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            RequestClose();
        }

        private void RequestClose()
        {
            if (_isClosed) return;
            _isClosed = true;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        public void DestroyPopup()
        {
            _isClosed = true;
            try
            {
                PopupWebView?.Close();
            }
            catch { }
        }
    }
}

