using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public enum HubSectionKind
    {
        Favorites = 0,
        ReadingList = 1,
        History = 2,
        Downloads = 3
    }

    public sealed partial class HubPane : UserControl
    {
        private bool _isPinned;
        private HubSectionKind _activeSection = HubSectionKind.Favorites;

        public event EventHandler CloseRequested;
        public event EventHandler<bool> PinStateChanged;
        public event EventHandler<string> NavigateRequested;
        public event EventHandler<string> StatusMessageRequested;
        public event EventHandler<DownloadRecord> AcceptDownloadRequested;
        public event EventHandler<DownloadRecord> SaveAsDownloadRequested;
        public event EventHandler<DownloadRecord> CancelDownloadRequested;
        public event EventHandler<DownloadRecord> LaunchDownloadRequested;

        public HubPane()
        {
            this.InitializeComponent();

            ReadingListView.ItemsSource = BrowserDataService.Instance.ReadingList;
            DownloadsListView.ItemsSource = BrowserDataService.Instance.Downloads;

            BrowserDataService.Instance.FavoritesChanged += OnFavoritesChanged;
            BrowserDataService.Instance.ReadingListChanged += OnReadingListChanged;
            BrowserDataService.Instance.HistoryChanged += OnHistoryChanged;
            BrowserDataService.Instance.DownloadsChanged += OnDownloadsChanged;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;

            this.Unloaded += HubPane_Unloaded;

            ApplyLocalization();
            RefreshFavoritesList();
            RefreshReadingListState();
            RefreshHistoryList();
            RefreshDownloadsState();
        }

        private void HubPane_Unloaded(object sender, RoutedEventArgs e)
        {
            BrowserDataService.Instance.FavoritesChanged -= OnFavoritesChanged;
            BrowserDataService.Instance.ReadingListChanged -= OnReadingListChanged;
            BrowserDataService.Instance.HistoryChanged -= OnHistoryChanged;
            BrowserDataService.Instance.DownloadsChanged -= OnDownloadsChanged;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                ApplyLocalization();
                foreach (var fav in BrowserDataService.Instance.Favorites) fav.RefreshLocalizedLabels();
                foreach (var rl in BrowserDataService.Instance.ReadingList) rl.RefreshLocalizedLabels();
                foreach (var dl in BrowserDataService.Instance.Downloads) dl.RefreshLocalizedStatus();
                RefreshHistoryList();
            });
        }

        public void ApplyLocalization()
        {
            ToolTipService.SetToolTip(RailFavoritesButton, L.T("Hub_Favorites"));
            ToolTipService.SetToolTip(RailReadingListButton, L.T("Hub_ReadingList"));
            ToolTipService.SetToolTip(RailHistoryButton, L.T("Hub_History"));
            ToolTipService.SetToolTip(RailDownloadsButton, L.T("Hub_Downloads"));

            ToolTipService.SetToolTip(PinHubButton, L.T("Hub_PinTooltip"));
            ToolTipService.SetToolTip(CloseHubHeaderButton, L.T("Hub_CloseTooltip"));

            ImportHtmlLink.Content = L.T("Hub_ImportHtml");
            ExportHtmlLink.Content = L.T("Hub_ExportHtml");
            FavoritesFilterBox.PlaceholderText = L.T("Hub_SearchFavorites");
            FavoritesEmptyHintText.Text = L.T("Hub_FavoritesEmpty");

            ReadingListEmptyHintText.Text = L.T("Hub_ReadingListEmpty");

            ClearHistoryLink.Content = L.T("Hub_ClearAllHistory");
            HistoryFilterBox.PlaceholderText = L.T("Hub_SearchHistory");
            HistoryEmptyHintText.Text = L.T("Hub_HistoryEmpty");

            OpenDownloadsFolderLink.Content = L.T("Dl_OpenFolder");
            ClearDownloadsLink.Content = L.T("Hub_ClearAllDownloads");
            DownloadsEmptyHintText.Text = L.T("Hub_DownloadsEmpty");

            UpdateSectionHeaderText();
        }

        private void UpdateSectionHeaderText()
        {
            switch (_activeSection)
            {
                case HubSectionKind.Favorites:
                    SectionTitleText.Text = L.T("Hub_Favorites");
                    break;
                case HubSectionKind.ReadingList:
                    SectionTitleText.Text = L.T("Hub_ReadingList");
                    break;
                case HubSectionKind.History:
                    SectionTitleText.Text = L.T("Hub_History");
                    break;
                case HubSectionKind.Downloads:
                    SectionTitleText.Text = L.T("Hub_Downloads");
                    break;
            }
        }

        public void ShowSection(HubSectionKind section)
        {
            _activeSection = section;
            FavoritesSectionGrid.Visibility = section == HubSectionKind.Favorites ? Visibility.Visible : Visibility.Collapsed;
            ReadingListSectionGrid.Visibility = section == HubSectionKind.ReadingList ? Visibility.Visible : Visibility.Collapsed;
            HistorySectionGrid.Visibility = section == HubSectionKind.History ? Visibility.Visible : Visibility.Collapsed;
            DownloadsSectionGrid.Visibility = section == HubSectionKind.Downloads ? Visibility.Visible : Visibility.Collapsed;

            FavIndicator.Visibility = section == HubSectionKind.Favorites ? Visibility.Visible : Visibility.Collapsed;
            ReadingListIndicator.Visibility = section == HubSectionKind.ReadingList ? Visibility.Visible : Visibility.Collapsed;
            HistoryIndicator.Visibility = section == HubSectionKind.History ? Visibility.Visible : Visibility.Collapsed;
            DownloadsIndicator.Visibility = section == HubSectionKind.Downloads ? Visibility.Visible : Visibility.Collapsed;

            UpdateSectionHeaderText();

            switch (section)
            {
                case HubSectionKind.Favorites:
                    RefreshFavoritesList();
                    break;
                case HubSectionKind.ReadingList:
                    RefreshReadingListState();
                    break;
                case HubSectionKind.History:
                    RefreshHistoryList();
                    break;
                case HubSectionKind.Downloads:
                    RefreshDownloadsState();
                    break;
            }
        }

        private void OnFavoritesChanged(object sender, EventArgs e) => RefreshFavoritesList();
        private void OnReadingListChanged(object sender, EventArgs e) => RefreshReadingListState();
        private void OnHistoryChanged(object sender, EventArgs e) => RefreshHistoryList();
        private void OnDownloadsChanged(object sender, EventArgs e) => RefreshDownloadsState();

        private void RefreshFavoritesList()
        {
            string q = FavoritesFilterBox?.Text?.Trim();
            IEnumerable<FavoriteItem> items = BrowserDataService.Instance.Favorites;
            if (!string.IsNullOrWhiteSpace(q))
            {
                items = items.Where(f =>
                    (f.Title != null && f.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (f.Url != null && f.Url.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            }
            var list = items.ToList();
            FavoritesListView.ItemsSource = list;
            FavoritesEmptyPanel.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FavoritesListView.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshReadingListState()
        {
            bool empty = BrowserDataService.Instance.ReadingList.Count == 0;
            ReadingListEmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ReadingListView.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshHistoryList()
        {
            string q = HistoryFilterBox?.Text?.Trim();
            var groups = BrowserDataService.Instance.GetGroupedHistory(q);
            HistoryGroupsControl.ItemsSource = groups;
            HistoryEmptyPanel.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            HistoryScrollViewer.Visibility = groups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshDownloadsState()
        {
            bool empty = BrowserDataService.Instance.Downloads.Count == 0;
            DownloadsEmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            DownloadsListView.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SelectFavoritesTab_Click(object sender, RoutedEventArgs e) => ShowSection(HubSectionKind.Favorites);
        private void SelectReadingListTab_Click(object sender, RoutedEventArgs e) => ShowSection(HubSectionKind.ReadingList);
        private void SelectHistoryTab_Click(object sender, RoutedEventArgs e) => ShowSection(HubSectionKind.History);
        private void SelectDownloadsTab_Click(object sender, RoutedEventArgs e) => ShowSection(HubSectionKind.Downloads);

        private void PinHubButton_Click(object sender, RoutedEventArgs e)
        {
            _isPinned = !_isPinned;
            PinHubIcon.Glyph = _isPinned ? "\uE77A" : "\uE718";
            PinStateChanged?.Invoke(this, _isPinned);
        }

        private void CloseHubButton_Click(object sender, RoutedEventArgs e)
        {
            _isPinned = false;
            PinHubIcon.Glyph = "\uE718";
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private void FavoritesFilterBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshFavoritesList();
        private void HistoryFilterBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshHistoryList();

        private void FavoritesListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is FavoriteItem fav && !string.IsNullOrWhiteSpace(fav.Url))
            {
                NavigateRequested?.Invoke(this, fav.Url);
            }
        }

        private async void DeleteFavorite_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is FavoriteItem fav)
            {
                await BrowserDataService.Instance.RemoveFavoriteAsync(fav);
            }
        }

        private async void ImportFavorites_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".html");
                picker.FileTypeFilter.Add(".htm");

                StorageFile file = await picker.PickSingleFileAsync();
                if (file != null)
                {
                    string html = await FileIO.ReadTextAsync(file);
                    int count = await BrowserDataService.Instance.ImportFavoritesFromHtmlAsync(html);
                    StatusMessageRequested?.Invoke(this, L.F("Hub_ImportedSuccess", count));
                }
            }
            catch
            {
                StatusMessageRequested?.Invoke(this, L.T("Hub_ImportError"));
            }
        }

        private async void ExportFavorites_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = $"KlyraSpartan_Favorites_{DateTime.Now:yyyy_MM_dd}"
                };
                picker.FileTypeChoices.Add(L.T("Hub_HtmlDoc"), new List<string> { ".html" });

                StorageFile file = await picker.PickSaveFileAsync();
                if (file != null)
                {
                    string html = BrowserDataService.Instance.ExportFavoritesToHtml();
                    await FileIO.WriteTextAsync(file, html);
                    StatusMessageRequested?.Invoke(this, L.T("Hub_ExportSuccess"));
                }
            }
            catch
            {
                StatusMessageRequested?.Invoke(this, L.T("Hub_ExportError"));
            }
        }

        private void ReadingListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is ReadingListItem item && !string.IsNullOrWhiteSpace(item.Url))
            {
                NavigateRequested?.Invoke(this, item.Url);
            }
        }

        private async void DeleteReadingListItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ReadingListItem item)
            {
                await BrowserDataService.Instance.RemoveReadingListItemAsync(item);
            }
        }

        private void OpenHistoryItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is HistoryItem item && !string.IsNullOrWhiteSpace(item.Url))
            {
                NavigateRequested?.Invoke(this, item.Url);
            }
        }

        private async void DeleteHistoryItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is HistoryItem item)
            {
                await BrowserDataService.Instance.RemoveHistoryItemAsync(item);
            }
        }

        private async void ClearHistoryLink_Click(object sender, RoutedEventArgs e)
        {
            await BrowserDataService.Instance.ClearHistoryAsync();
            StatusMessageRequested?.Invoke(this, L.T("Hub_HistoryCleared"));
        }

        private async void OpenDownloadedFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is DownloadRecord record)
            {
                if (LaunchDownloadRequested != null)
                {
                    LaunchDownloadRequested.Invoke(this, record);
                    return;
                }

                try
                {
                    StorageFile file = await DownloadsStorageHelper.TryResolveDownloadedFileAsync(record);
                    if (file == null || !await Launcher.LaunchFileAsync(file))
                    {
                        await DownloadsStorageHelper.OpenDownloadsFolderInExplorerAsync(record);
                    }
                }
                catch
                {
                    StatusMessageRequested?.Invoke(this, L.T("Hub_CannotOpenFile"));
                }
            }
        }

        private void AcceptPendingDownload_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is DownloadRecord record && record.IsAwaitingDecision)
            {
                if (AcceptDownloadRequested != null)
                {
                    AcceptDownloadRequested.Invoke(this, record);
                }
                else
                {
                    record.ConfirmStart(autoRun: false);
                }
            }
        }

        private void SaveAsPendingDownload_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is DownloadRecord record && record.IsAwaitingDecision)
            {
                SaveAsDownloadRequested?.Invoke(this, record);
            }
        }

        private void RetryInterruptedDownload_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is DownloadRecord record && record.IsInterrupted)
            {
                record.ResetFinalizationFlag();
                if (!record.TryResume() && !string.IsNullOrWhiteSpace(record.Url))
                {
                    NavigateRequested?.Invoke(this, record.Url);
                }
            }
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is DownloadRecord record)
            {
                if (CancelDownloadRequested != null)
                {
                    CancelDownloadRequested.Invoke(this, record);
                }
                else
                {
                    record.CancelDownload();
                }
            }
        }

        private async void OpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
        {
            bool opened = await DownloadsStorageHelper.OpenDownloadsFolderInExplorerAsync();
            if (!opened)
            {
                StatusMessageRequested?.Invoke(this, L.T("Toast_SelectDownloadsFolder"));
            }
        }

        private async void ClearDownloads_Click(object sender, RoutedEventArgs e)
        {
            await BrowserDataService.Instance.ClearDownloadsAsync();
        }
    }
}

