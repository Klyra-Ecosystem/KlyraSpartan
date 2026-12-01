using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public sealed partial class AppUpdateDialog : ContentDialog
    {
        private readonly string _currentVersion;
        private readonly AppReleaseInfo _release;
        private CancellationTokenSource _downloadCts;
        private bool _isDownloading;
        private DownloadRecord _downloadedExeRecord;

        public bool RemindMeLaterRequested { get; private set; }
        public string NavigateReleaseUrlRequested { get; private set; }

        public AppUpdateDialog(string currentVersion, AppReleaseInfo release)
        {
            this.InitializeComponent();

            _currentVersion = string.IsNullOrWhiteSpace(currentVersion)
                ? AppUpdateService.GetCurrentInstalledVersionString()
                : currentVersion;
            _release = release;

            bool isDark = BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
            this.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

            ApplyLocalization();

            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Unloaded += AppUpdateDialog_Unloaded;
            this.Closing += AppUpdateDialog_Closing;
        }

        private void AppUpdateDialog_Unloaded(object sender, RoutedEventArgs e)
        {
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
            CancelActiveDownloadInternal();
        }

        private void AppUpdateDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            if (_isDownloading)
            {
                CancelActiveDownloadInternal();
            }
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, ApplyLocalization);
        }

        public void ApplyLocalization()
        {
            string targetVersion = _release?.VersionString ?? _currentVersion;

            BrandHeaderText.Text = L.T("Update_HeaderBrand");
            ToolTipService.SetToolTip(HeaderCloseButton, L.T("Update_SecondaryBtn"));
            DialogTitleText.Text = L.T("Update_DialogTitle");
            VersionTransitionText.Text = L.F("Update_VersionTransition", _currentVersion, targetVersion);
            BodyReasonText.Text = L.T("Update_BodyReason");
            DownloadAndInstallButton.Content = L.T("Update_PrimaryBtn");
            RemindLaterButton.Content = L.T("Update_SecondaryBtn");
            CancelDownloadButton.Content = L.T("Update_CancelDownload");
            OpenDownloadsFolderButton.Content = L.T("Update_OpenDownloadsBtn");
            CloseAfterExeButton.Content = L.T("Common_Close");
        }

        private void ShowBanner(string message, bool isError)
        {
            StatusBannerBorder.BorderBrush = new SolidColorBrush(
                isError ? Color.FromArgb(255, 197, 15, 31) : Color.FromArgb(255, 16, 124, 16));
            StatusBannerText.Text = message ?? string.Empty;
            StatusBannerBorder.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void DownloadAndInstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading) return;

            StatusBannerBorder.Visibility = Visibility.Collapsed;
            AppReleaseAsset bestAsset = AppUpdateService.Instance.SelectBestAsset(_release);

            // Fallback: release tag exists on GitHub without attached binary assets -> open release web page cleanly
            if (bestAsset == null || string.IsNullOrWhiteSpace(bestAsset.DownloadUrl))
            {
                NavigateReleaseUrlRequested = _release?.HtmlUrl ?? AppUpdateService.ReleasesPageUrl;
                RemindMeLaterRequested = false;
                this.Hide();
                return;
            }

            // .appinstaller direct protocol launch with file download fallback
            if (bestAsset.Kind == UpdateInstallerKind.AppInstaller)
            {
                try
                {
                    Uri appInstallerUri = new Uri("ms-appinstaller:?source=" + Uri.EscapeDataString(bestAsset.DownloadUrl));
                    bool protocolLaunched = await Launcher.LaunchUriAsync(appInstallerUri);
                    if (protocolLaunched)
                    {
                        RemindMeLaterRequested = false;
                        this.Hide();
                        return;
                    }
                }
                catch { }
            }

            _isDownloading = true;
            _downloadCts = new CancellationTokenSource();

            InitialActionsPanel.Visibility = Visibility.Collapsed;
            HeaderCloseButton.IsEnabled = false;
            DownloadingActionsPanel.Visibility = Visibility.Visible;
            DownloadProgressPanel.Visibility = Visibility.Visible;
            UpdateDownloadProgressBar.IsIndeterminate = true;
            UpdateDownloadProgressBar.Value = 0;
            DownloadStatusText.Text = L.F("Update_DownloadingIndet", "0 B");

            var progressReporter = new Progress<AppUpdateDownloadProgress>(p =>
            {
                if (p.TotalBytes > 0)
                {
                    UpdateDownloadProgressBar.IsIndeterminate = false;
                    UpdateDownloadProgressBar.Value = p.Percentage;
                    DownloadStatusText.Text = L.F(
                        "Update_DownloadingPct",
                        p.Percentage,
                        UrlHelper.FormatBytes(p.BytesReceived),
                        UrlHelper.FormatBytes(p.TotalBytes));
                }
                else
                {
                    UpdateDownloadProgressBar.IsIndeterminate = true;
                    DownloadStatusText.Text = L.F(
                        "Update_DownloadingIndet",
                        UrlHelper.FormatBytes(p.BytesReceived));
                }
            });

            try
            {
                if (bestAsset.Kind == UpdateInstallerKind.Win32Executable)
                {
                    // UWP blocks Launcher.LaunchFileAsync on .exe/.msi -> save directly to Downloads folder & open Explorer
                    StorageFolder targetDownloads = await DownloadsStorageHelper.GetOrRequestDownloadsFolderAsync(allowPickerIfBlocked: true);
                    StorageFile downloadedExe;
                    if (targetDownloads != null)
                    {
                        downloadedExe = await AppUpdateService.Instance.DownloadAssetToFolderAsync(
                            bestAsset,
                            targetDownloads,
                            progressReporter,
                            _downloadCts.Token);
                    }
                    else
                    {
                        StorageFile tempExe = await AppUpdateService.Instance.DownloadAssetToFolderAsync(
                            bestAsset,
                            ApplicationData.Current.TemporaryFolder,
                            progressReporter,
                            _downloadCts.Token);

                        StorageFile dlDest = await DownloadsFolder.CreateFileAsync(
                            tempExe.Name,
                            CreationCollisionOption.GenerateUniqueName);
                        await tempExe.CopyAndReplaceAsync(dlDest);
                        try { await tempExe.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                        downloadedExe = dlDest;
                    }

                    _isDownloading = false;
                    _downloadedExeRecord = new DownloadRecord
                    {
                        FileName = downloadedExe.Name,
                        FilePath = downloadedExe.Path,
                        PickedStorageFile = downloadedExe,
                        State = DownloadStateKind.Completed
                    };

                    DownloadProgressPanel.Visibility = Visibility.Collapsed;
                    DownloadingActionsPanel.Visibility = Visibility.Collapsed;
                    HeaderCloseButton.IsEnabled = true;
                    ExeReadyActionsPanel.Visibility = Visibility.Visible;
                    ShowBanner(L.F("Update_ExeSavedReady", downloadedExe.Name), isError: false);

                    await DownloadsStorageHelper.OpenDownloadsFolderInExplorerAsync(_downloadedExeRecord);
                }
                else
                {
                    // .msixbundle / .msix / .appinstaller -> download to TemporaryFolder & invoke native Windows App Installer
                    StorageFile packageFile = await AppUpdateService.Instance.DownloadAssetToFolderAsync(
                        bestAsset,
                        ApplicationData.Current.TemporaryFolder,
                        progressReporter,
                        _downloadCts.Token);

                    _isDownloading = false;
                    DownloadStatusText.Text = L.T("Update_LaunchingInstaller");
                    UpdateDownloadProgressBar.IsIndeterminate = true;

                    bool launched = await Launcher.LaunchFileAsync(packageFile);
                    if (!launched)
                    {
                        try
                        {
                            Uri appInstallerProtocol = new Uri("ms-appinstaller:?source=" + Uri.EscapeDataString(bestAsset.DownloadUrl));
                            launched = await Launcher.LaunchUriAsync(appInstallerProtocol);
                        }
                        catch { }
                    }

                    if (launched)
                    {
                        RemindMeLaterRequested = false;
                        await Task.Delay(350);
                        this.Hide();
                    }
                    else
                    {
                        // Fallback if system lacks Desktop App Installer: copy MSIX into Downloads and offer 1-click folder open
                        StorageFolder directDl = await DownloadsStorageHelper.GetOrRequestDownloadsFolderAsync(allowPickerIfBlocked: true);
                        StorageFile savedCopy = directDl != null
                            ? await directDl.CreateFileAsync(packageFile.Name, CreationCollisionOption.GenerateUniqueName)
                            : await DownloadsFolder.CreateFileAsync(packageFile.Name, CreationCollisionOption.GenerateUniqueName);
                        await packageFile.CopyAndReplaceAsync(savedCopy);

                        _downloadedExeRecord = new DownloadRecord
                        {
                            FileName = savedCopy.Name,
                            FilePath = savedCopy.Path,
                            PickedStorageFile = savedCopy,
                            State = DownloadStateKind.Completed
                        };

                        DownloadProgressPanel.Visibility = Visibility.Collapsed;
                        DownloadingActionsPanel.Visibility = Visibility.Collapsed;
                        HeaderCloseButton.IsEnabled = true;
                        ExeReadyActionsPanel.Visibility = Visibility.Visible;
                        ShowBanner(L.F("Update_ExeSavedReady", savedCopy.Name), isError: false);
                        await DownloadsStorageHelper.OpenDownloadsFolderInExplorerAsync(_downloadedExeRecord);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _isDownloading = false;
                DownloadProgressPanel.Visibility = Visibility.Collapsed;
                DownloadingActionsPanel.Visibility = Visibility.Collapsed;
                InitialActionsPanel.Visibility = Visibility.Visible;
                HeaderCloseButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                _isDownloading = false;
                DownloadProgressPanel.Visibility = Visibility.Collapsed;
                DownloadingActionsPanel.Visibility = Visibility.Collapsed;
                InitialActionsPanel.Visibility = Visibility.Visible;
                HeaderCloseButton.IsEnabled = true;
                ShowBanner(L.F("Update_DownloadError", ex.Message), isError: true);
            }
        }

        private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            CancelActiveDownloadInternal();
        }

        private void CancelActiveDownloadInternal()
        {
            try
            {
                _downloadCts?.Cancel();
            }
            catch { }
        }

        private void RemindLaterButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading) return;
            RemindMeLaterRequested = true;
            this.Hide();
        }

        private async void OpenDownloadsFolderButton_Click(object sender, RoutedEventArgs e)
        {
            await DownloadsStorageHelper.OpenDownloadsFolderInExplorerAsync(_downloadedExeRecord);
            RemindMeLaterRequested = false;
            this.Hide();
        }

        private void CloseAfterExeButton_Click(object sender, RoutedEventArgs e)
        {
            RemindMeLaterRequested = false;
            this.Hide();
        }
    }
}

