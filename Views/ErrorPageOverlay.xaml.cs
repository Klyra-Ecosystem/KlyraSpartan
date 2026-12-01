using System;
using Windows.Networking.Connectivity;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public sealed partial class ErrorPageOverlay : UserControl
    {
        private bool _detailsExpanded;
        private bool _isBlockedInternalMode;
        private CoreWebView2WebErrorStatus _lastStatus = CoreWebView2WebErrorStatus.Unknown;

        public string FailedUrl { get; private set; } = string.Empty;

        public event EventHandler<string> RetryRequested;
        public event EventHandler<string> SearchWebRequested;

        public ErrorPageOverlay()
        {
            this.InitializeComponent();
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Unloaded += ErrorPageOverlay_Unloaded;
            ApplyStaticLabels();
        }

        private void ErrorPageOverlay_Unloaded(object sender, RoutedEventArgs e)
        {
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                ApplyStaticLabels();
                if (!string.IsNullOrEmpty(FailedUrl) || _isBlockedInternalMode)
                {
                    if (_isBlockedInternalMode)
                        ShowBlockedInternalAddress(FailedUrl);
                    else
                        ShowNavigationError(FailedUrl, _lastStatus);
                }
            });
        }

        private void ApplyStaticLabels()
        {
            CheckUrlPrefixRun.Text = L.T("Err_CheckUrlPrefix");
            OfflineAirplaneBulletText.Text = L.T("Err_OfflineAirplane");
            OfflineRouterBulletText.Text = L.T("Err_OfflineRouter");
            RefreshPageButton.Content = L.T("Err_RefreshBtn");
            NetworkSettingsButton.Content = L.T("Err_NetSettingsBtn");
            DetailsToggleLabel.Text = L.T("Err_Details");
        }

        public void ShowBlockedInternalAddress(string attemptedInput)
        {
            _isBlockedInternalMode = true;
            FailedUrl = attemptedInput ?? string.Empty;
            ApplyStaticLabels();
            SetDetailsExpanded(false);

            ErrorLeadIcon.Glyph = "\uE946";
            ErrorLeadIcon.ClearValue(FontIcon.ForegroundProperty);

            ErrorHeaderText.Text = L.T("Err_BlockedTitle");
            ErrorHeaderText.ClearValue(TextBlock.ForegroundProperty);
            ErrorSubtitleText.Text = L.T("Err_BlockedSub");

            TryThisHeaderText.Text = L.T("Err_TryThis");
            TryThisHeaderText.Visibility = Visibility.Visible;
            BulletNetworkText.Text = L.T("Err_BlockedBullet");
            BulletCheckUrlText.Visibility = Visibility.Visible;
            FailedUrlInlineRun.Text = FailedUrl;
            OfflineExtraBulletsPanel.Visibility = Visibility.Collapsed;
            SearchWebBulletPanel.Visibility = Visibility.Collapsed;
            RefreshPageButton.Visibility = Visibility.Collapsed;
            NetworkSettingsButton.Visibility = Visibility.Collapsed;

            TechnicalSummaryText.Text = L.T("Err_BlockedTech");
            TechnicalCodeText.Text = L.F("Err_CodePrefix", "INET_E_INVALID_URL (BLOCKED_INTERNAL_SCHEME)");
        }

        public void ShowNavigationError(string failedUrl, CoreWebView2WebErrorStatus status)
        {
            _isBlockedInternalMode = false;
            _lastStatus = status;
            FailedUrl = failedUrl ?? string.Empty;
            ApplyStaticLabels();
            SetDetailsExpanded(false);
            RefreshPageButton.Visibility = Visibility.Visible;

            string displayHostOrUrl = UrlHelper.ExtractDomain(FailedUrl);
            if (string.IsNullOrWhiteSpace(displayHostOrUrl))
            {
                displayHostOrUrl = FailedUrl;
            }

            bool isOffline = status == CoreWebView2WebErrorStatus.Disconnected || !IsSystemInternetConnected();
            bool isCertError =
                status == CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect ||
                status == CoreWebView2WebErrorStatus.CertificateExpired ||
                status == CoreWebView2WebErrorStatus.ClientCertificateContainsErrors ||
                status == CoreWebView2WebErrorStatus.CertificateRevoked ||
                status == CoreWebView2WebErrorStatus.CertificateIsInvalid;

            FailedUrlInlineRun.Text = displayHostOrUrl;
            SearchOnWebHyperlink.Content = L.F("Err_SearchWebFormat", displayHostOrUrl);

            if (isOffline)
            {
                ErrorLeadIcon.Glyph = "\uE701";
                ErrorLeadIcon.ClearValue(FontIcon.ForegroundProperty);

                ErrorHeaderText.Text = L.T("Err_OfflineTitle");
                ErrorHeaderText.ClearValue(TextBlock.ForegroundProperty);
                ErrorSubtitleText.Text = L.T("Err_OfflineSub");

                TryThisHeaderText.Text = L.T("Err_OfflineTry");
                TryThisHeaderText.Visibility = Visibility.Visible;
                BulletNetworkText.Text = L.T("Err_OfflineCables");
                BulletCheckUrlText.Visibility = Visibility.Collapsed;
                OfflineExtraBulletsPanel.Visibility = Visibility.Visible;
                SearchWebBulletPanel.Visibility = Visibility.Collapsed;
                NetworkSettingsButton.Visibility = Visibility.Visible;

                TechnicalSummaryText.Text = L.T("Err_OfflineTech");
                TechnicalCodeText.Text = L.F("Err_CodePrefix", "INET_E_RESOURCE_NOT_FOUND (ERR_INTERNET_DISCONNECTED)");
            }
            else if (isCertError)
            {
                var warnBrush = new SolidColorBrush(Color.FromArgb(255, 216, 59, 1));
                ErrorLeadIcon.Glyph = "\uE72E";
                ErrorLeadIcon.Foreground = warnBrush;

                ErrorHeaderText.Text = L.T("Err_CertTitle");
                ErrorHeaderText.Foreground = warnBrush;
                ErrorSubtitleText.Text = L.T("Err_CertSub");

                TryThisHeaderText.Text = L.T("Err_TryThis");
                TryThisHeaderText.Visibility = Visibility.Visible;
                BulletNetworkText.Text = L.T("Err_CertClockBullet");
                BulletCheckUrlText.Visibility = Visibility.Visible;
                OfflineExtraBulletsPanel.Visibility = Visibility.Collapsed;
                SearchWebBulletPanel.Visibility = Visibility.Visible;
                NetworkSettingsButton.Visibility = Visibility.Collapsed;

                TechnicalSummaryText.Text = DescribeCertificateError(status);
                TechnicalCodeText.Text = L.F("Err_CodePrefix", $"DLG_FLAGS_INVALID_CA ({MapTechnicalErrorName(status)})");
            }
            else
            {
                ErrorLeadIcon.Glyph = "\uE774";
                ErrorLeadIcon.ClearValue(FontIcon.ForegroundProperty);

                ErrorHeaderText.Text = L.T("Err_ReachTitle");
                ErrorHeaderText.ClearValue(TextBlock.ForegroundProperty);
                ErrorSubtitleText.Text = DescribeGeneralError(status);

                TryThisHeaderText.Text = L.T("Err_TryThis");
                TryThisHeaderText.Visibility = Visibility.Visible;
                BulletNetworkText.Text = L.T("Err_CheckNetBullet");
                BulletCheckUrlText.Visibility = Visibility.Visible;
                OfflineExtraBulletsPanel.Visibility = Visibility.Collapsed;
                SearchWebBulletPanel.Visibility = Visibility.Visible;
                NetworkSettingsButton.Visibility = Visibility.Collapsed;

                TechnicalSummaryText.Text = L.F("Err_FailedAccessFormat", FailedUrl);
                TechnicalCodeText.Text = L.F("Err_CodePrefix", $"{MapLegacyInetCode(status)} ({MapTechnicalErrorName(status)})");
            }
        }

        private static bool IsSystemInternetConnected()
        {
            try
            {
                ConnectionProfile profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile == null) return false;
                NetworkConnectivityLevel level = profile.GetNetworkConnectivityLevel();
                return level == NetworkConnectivityLevel.InternetAccess ||
                       level == NetworkConnectivityLevel.ConstrainedInternetAccess ||
                       level == NetworkConnectivityLevel.LocalAccess;
            }
            catch
            {
                return true;
            }
        }

        private static string DescribeCertificateError(CoreWebView2WebErrorStatus status)
        {
            switch (status)
            {
                case CoreWebView2WebErrorStatus.CertificateExpired:
                    return L.T("Err_CertExpired");
                case CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect:
                    return L.T("Err_CertNameMismatch");
                case CoreWebView2WebErrorStatus.CertificateRevoked:
                    return L.T("Err_CertRevoked");
                default:
                    return L.T("Err_CertUntrusted");
            }
        }

        private static string DescribeGeneralError(CoreWebView2WebErrorStatus status)
        {
            switch (status)
            {
                case CoreWebView2WebErrorStatus.HostNameNotResolved:
                    return L.T("Err_DnsNotResolved");
                case CoreWebView2WebErrorStatus.Timeout:
                    return L.T("Err_Timeout");
                case CoreWebView2WebErrorStatus.ConnectionReset:
                    return L.T("Err_ConnReset");
                case CoreWebView2WebErrorStatus.CannotConnect:
                case CoreWebView2WebErrorStatus.ServerUnreachable:
                    return L.T("Err_ConnRefused");
                case CoreWebView2WebErrorStatus.RedirectFailed:
                    return L.T("Err_TooManyRedirects");
                default:
                    return L.T("Err_GenericFail");
            }
        }

        private static string MapLegacyInetCode(CoreWebView2WebErrorStatus status)
        {
            switch (status)
            {
                case CoreWebView2WebErrorStatus.HostNameNotResolved:
                case CoreWebView2WebErrorStatus.ServerUnreachable:
                case CoreWebView2WebErrorStatus.Disconnected:
                    return "INET_E_RESOURCE_NOT_FOUND";
                case CoreWebView2WebErrorStatus.Timeout:
                    return "INET_E_CONNECTION_TIMEOUT";
                case CoreWebView2WebErrorStatus.CannotConnect:
                    return "INET_E_CANNOT_CONNECT";
                case CoreWebView2WebErrorStatus.ConnectionReset:
                case CoreWebView2WebErrorStatus.ConnectionAborted:
                    return "INET_E_DOWNLOAD_FAILURE";
                case CoreWebView2WebErrorStatus.RedirectFailed:
                    return "INET_E_REDIRECT_FAILED";
                default:
                    return "INET_E_DATA_NOT_AVAILABLE";
            }
        }

        private static string MapTechnicalErrorName(CoreWebView2WebErrorStatus status)
        {
            switch (status)
            {
                case CoreWebView2WebErrorStatus.Disconnected: return "ERR_INTERNET_DISCONNECTED";
                case CoreWebView2WebErrorStatus.HostNameNotResolved: return "ERR_NAME_NOT_RESOLVED";
                case CoreWebView2WebErrorStatus.Timeout: return "ERR_CONNECTION_TIMED_OUT";
                case CoreWebView2WebErrorStatus.CannotConnect: return "ERR_CONNECTION_REFUSED";
                case CoreWebView2WebErrorStatus.ConnectionReset: return "ERR_CONNECTION_RESET";
                case CoreWebView2WebErrorStatus.ServerUnreachable: return "ERR_ADDRESS_UNREACHABLE";
                case CoreWebView2WebErrorStatus.RedirectFailed: return "ERR_TOO_MANY_REDIRECTS";
                case CoreWebView2WebErrorStatus.CertificateExpired: return "ERR_CERT_DATE_INVALID";
                case CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect: return "ERR_CERT_COMMON_NAME_INVALID";
                case CoreWebView2WebErrorStatus.CertificateRevoked: return "ERR_CERT_REVOKED";
                case CoreWebView2WebErrorStatus.CertificateIsInvalid: return "ERR_CERT_INVALID";
                default: return status.ToString();
            }
        }

        private void SetDetailsExpanded(bool expanded)
        {
            _detailsExpanded = expanded;
            TechnicalDetailsPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            DetailsChevronIcon.Glyph = expanded ? "\uE70E" : "\uE70D";
        }

        private void DetailsToggleHyperlink_Click(object sender, RoutedEventArgs e)
        {
            SetDetailsExpanded(!_detailsExpanded);
        }

        private void RefreshPageButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(FailedUrl))
            {
                RetryRequested?.Invoke(this, FailedUrl);
            }
        }

        private void SearchOnWebHyperlink_Click(object sender, RoutedEventArgs e)
        {
            string query = UrlHelper.ExtractDomain(FailedUrl);
            if (string.IsNullOrWhiteSpace(query)) query = FailedUrl;
            if (!string.IsNullOrWhiteSpace(query))
            {
                SearchWebRequested?.Invoke(this, query);
            }
        }

        private async void NetworkSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await Launcher.LaunchUriAsync(new Uri("ms-settings:network-status"));
            }
            catch { }
        }
    }
}
