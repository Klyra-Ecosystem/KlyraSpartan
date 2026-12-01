using System;
using System.Collections.Generic;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public sealed partial class NewTabView : UserControl
    {
        private TopSiteItem _editingItem;
        private bool _suppressToggleEvent;
        private bool _isInPrivate;
        private bool _suppressAutocomplete;
        private bool _lastKeyWasDeleteOrBack;
        private AutocompleteSuggestion _activeInlineSuggestion;
        private List<AutocompleteSuggestion> _currentSuggestions = new List<AutocompleteSuggestion>();

        public event EventHandler<string> NavigateRequested;

        public NewTabView()
        {
            this.InitializeComponent();
            TopSitesGridView.ItemsSource = BrowserDataService.Instance.TopSites;
            ApplyLocalization();
            SyncFromSettings();
            BrowserDataService.Instance.SettingsChanged += OnSettingsChanged;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Unloaded += NewTabView_Unloaded;
        }

        private void NewTabView_Unloaded(object sender, RoutedEventArgs e)
        {
            BrowserDataService.Instance.SettingsChanged -= OnSettingsChanged;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                ApplyLocalization();
                foreach (var site in BrowserDataService.Instance.TopSites)
                {
                    site.RefreshLocalizedTooltip();
                }
            });
        }

        public void ApplyLocalization()
        {
            bool prevSuppress = _suppressToggleEvent;
            _suppressToggleEvent = true;
            try
            {
                ToolTipService.SetToolTip(CustomizeButton, L.T("Ntp_CustomizeTooltip"));
                CustomizeHeaderText.Text = L.T("Ntp_CustomizeHeader");
                ShowTopSitesToggle.Header = L.T("Ntp_ShowTopSites");
                ShowTopSitesToggle.OnContent = L.T("Common_On");
                ShowTopSitesToggle.OffContent = L.T("Ntp_BlankPage");
                FlyoutAddTopSiteBtn.Content = L.T("Ntp_AddSiteBtn");
                ResetTopSitesBtn.Content = L.T("Ntp_ResetDefaultSites");

                InPrivateTitleText.Text = L.T("Ntp_InPrivateTitle");
                InPrivateDescText.Text = L.T("Ntp_InPrivateDesc");

                NewTabSearchBox.PlaceholderText = L.T("Ntp_SearchPlaceholder");
                ToolTipService.SetToolTip(SearchSubmitButton, L.T("Ntp_SearchTooltip"));

                TopSitesHeaderText.Text = L.T("Ntp_TopSitesHeader");
                AddSiteInlineLabel.Text = L.T("Ntp_AddSiteLink");

                ModalTitleText.Text = _editingItem != null ? L.T("Ntp_EditSite") : L.T("Ntp_AddSiteLink");
                SiteTitleInput.Header = L.T("Ntp_SiteTitleHeader");
                SiteTitleInput.PlaceholderText = L.T("Ntp_SiteTitlePlaceholder");
                SiteUrlInput.Header = L.T("Ntp_SiteUrlHeader");
                SitePinCheckBox.Content = L.T("Ntp_PinCheckBox");
                ModalSaveSiteBtn.Content = L.T("Common_Save");
                ModalCancelSiteBtn.Content = L.T("Common_Cancel");
            }
            finally
            {
                _suppressToggleEvent = prevSuppress;
            }
        }

        public void SetInPrivateMode(bool isInPrivate)
        {
            _isInPrivate = isInPrivate;
            if (isInPrivate)
            {
                StandardHeaderPanel.Visibility = Visibility.Collapsed;
                InPrivateBanner.Visibility = Visibility.Visible;
            }
            else
            {
                StandardHeaderPanel.Visibility = Visibility.Visible;
                InPrivateBanner.Visibility = Visibility.Collapsed;
            }
        }

        public void FocusSearchBox()
        {
            NewTabSearchBox.Focus(FocusState.Programmatic);
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            SyncFromSettings();
        }

        private void SyncFromSettings()
        {
            _suppressToggleEvent = true;
            bool showTop = BrowserDataService.Instance.Settings.ShowTopSitesOnNewTab;
            ShowTopSitesToggle.IsOn = showTop;
            TopSitesSection.Visibility = showTop ? Visibility.Visible : Visibility.Collapsed;
            _suppressToggleEvent = false;
        }

        private void ClearAutocompleteVisuals()
        {
            _activeInlineSuggestion = null;
            _currentSuggestions.Clear();
            SearchGhostPrefixRun.Text = string.Empty;
            SearchGhostSuffixRun.Text = string.Empty;
            NewTabSuggestionsBorder.Visibility = Visibility.Collapsed;
            NewTabSuggestionsList.ItemsSource = null;
        }

        private void NewTabSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressAutocomplete) return;

            string text = NewTabSearchBox.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                ClearAutocompleteVisuals();
                return;
            }

            _currentSuggestions = BrowserDataService.Instance.GetAutocompleteSuggestions(text, 6);
            if (_currentSuggestions.Count == 0)
            {
                ClearAutocompleteVisuals();
                return;
            }

            NewTabSuggestionsList.ItemsSource = _currentSuggestions;
            NewTabSuggestionsList.SelectedIndex = _lastKeyWasDeleteOrBack ? -1 : 0;
            NewTabSuggestionsBorder.Visibility = Visibility.Visible;

            if (!_lastKeyWasDeleteOrBack)
            {
                AutocompleteSuggestion top = _currentSuggestions[0];
                if (top.CompletionText != null &&
                    top.CompletionText.Length > text.Length &&
                    top.CompletionText.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                {
                    _activeInlineSuggestion = top;
                    SearchGhostPrefixRun.Text = text;
                    SearchGhostSuffixRun.Text = top.CompletionText.Substring(text.Length);
                    return;
                }
            }

            _activeInlineSuggestion = null;
            SearchGhostPrefixRun.Text = string.Empty;
            SearchGhostSuffixRun.Text = string.Empty;
        }

        private void ApplySuggestionToBox(AutocompleteSuggestion suggestion)
        {
            if (suggestion == null) return;
            _suppressAutocomplete = true;
            NewTabSearchBox.Text = suggestion.CompletionText ?? suggestion.DisplayPrimary ?? string.Empty;
            NewTabSearchBox.SelectionStart = NewTabSearchBox.Text.Length;
            NewTabSearchBox.SelectionLength = 0;
            _suppressAutocomplete = false;

            _activeInlineSuggestion = suggestion;
            SearchGhostPrefixRun.Text = string.Empty;
            SearchGhostSuffixRun.Text = string.Empty;
        }

        private void NewTabSearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            _lastKeyWasDeleteOrBack = (e.Key == VirtualKey.Back || e.Key == VirtualKey.Delete);

            if (e.Key == VirtualKey.Tab)
            {
                AutocompleteSuggestion target = (NewTabSuggestionsList.SelectedItem as AutocompleteSuggestion) ?? _activeInlineSuggestion;
                if (target != null && NewTabSuggestionsBorder.Visibility == Visibility.Visible)
                {
                    e.Handled = true;
                    ApplySuggestionToBox(target);
                    NewTabSuggestionsBorder.Visibility = Visibility.Collapsed;
                }
            }
            else if (e.Key == VirtualKey.Down && NewTabSuggestionsBorder.Visibility == Visibility.Visible && _currentSuggestions.Count > 0)
            {
                e.Handled = true;
                int next = (NewTabSuggestionsList.SelectedIndex + 1) % _currentSuggestions.Count;
                NewTabSuggestionsList.SelectedIndex = next;
                ApplySuggestionToBox(_currentSuggestions[next]);
            }
            else if (e.Key == VirtualKey.Up && NewTabSuggestionsBorder.Visibility == Visibility.Visible && _currentSuggestions.Count > 0)
            {
                e.Handled = true;
                int prev = NewTabSuggestionsList.SelectedIndex <= 0 ? _currentSuggestions.Count - 1 : NewTabSuggestionsList.SelectedIndex - 1;
                NewTabSuggestionsList.SelectedIndex = prev;
                ApplySuggestionToBox(_currentSuggestions[prev]);
            }
            else if (e.Key == VirtualKey.Escape)
            {
                if (NewTabSuggestionsBorder.Visibility == Visibility.Visible || _activeInlineSuggestion != null)
                {
                    e.Handled = true;
                    ClearAutocompleteVisuals();
                }
            }
            else if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                AutocompleteSuggestion chosen = (NewTabSuggestionsList.SelectedItem as AutocompleteSuggestion) ?? _activeInlineSuggestion;
                if (chosen != null)
                {
                    string targetNav = chosen.NavigationInput ?? chosen.CompletionText;
                    _suppressAutocomplete = true;
                    NewTabSearchBox.Text = string.Empty;
                    _suppressAutocomplete = false;
                    ClearAutocompleteVisuals();
                    NavigateRequested?.Invoke(this, targetNav);
                }
                else
                {
                    SubmitSearch();
                }
            }
        }

        private void NewTabSuggestionsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is AutocompleteSuggestion s)
            {
                string nav = s.NavigationInput ?? s.CompletionText;
                _suppressAutocomplete = true;
                NewTabSearchBox.Text = string.Empty;
                _suppressAutocomplete = false;
                ClearAutocompleteVisuals();
                NavigateRequested?.Invoke(this, nav);
            }
        }

        private void SubmitSearch()
        {
            string query = NewTabSearchBox.Text?.Trim();
            if (!string.IsNullOrEmpty(query))
            {
                _suppressAutocomplete = true;
                NewTabSearchBox.Text = string.Empty;
                _suppressAutocomplete = false;
                ClearAutocompleteVisuals();
                NavigateRequested?.Invoke(this, query);
            }
        }

        private void SearchSubmitButton_Click(object sender, RoutedEventArgs e)
        {
            SubmitSearch();
        }

        private void NewTabSearchBox_GotFocus(object sender, RoutedEventArgs e)
        {
            SearchBoxBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
        }

        private void NewTabSearchBox_LostFocus(object sender, RoutedEventArgs e)
        {
            bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
            SearchBoxBorder.BorderBrush = new SolidColorBrush(
                isDark ? Color.FromArgb(255, 86, 86, 86) : Color.FromArgb(255, 179, 179, 179));

            // Clear inline ghost text when losing focus
            SearchGhostPrefixRun.Text = string.Empty;
            SearchGhostSuffixRun.Text = string.Empty;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (_, __) =>
            {
                timer.Stop();
                if (FocusManager.GetFocusedElement() != NewTabSearchBox)
                {
                    NewTabSuggestionsBorder.Visibility = Visibility.Collapsed;
                }
            };
            timer.Start();
        }

        private void TopSitesGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is TopSiteItem site && !string.IsNullOrWhiteSpace(site.Url))
            {
                NavigateRequested?.Invoke(this, site.Url);
            }
        }

        private async void PinTopSite_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is TopSiteItem item)
            {
                item.IsPinned = !item.IsPinned;
                await BrowserDataService.Instance.SaveTopSitesAsync();
            }
        }

        private void EditTopSite_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is TopSiteItem item)
            {
                _editingItem = item;
                ModalTitleText.Text = L.T("Ntp_EditSite");
                SiteTitleInput.Text = item.Title ?? string.Empty;
                SiteUrlInput.Text = item.Url ?? string.Empty;
                SitePinCheckBox.IsChecked = item.IsPinned;
                EditSiteModal.Visibility = Visibility.Visible;
            }
        }

        private async void RemoveTopSite_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is TopSiteItem item)
            {
                await BrowserDataService.Instance.RemoveTopSiteAsync(item);
            }
        }

        private void AddTopSiteButton_Click(object sender, RoutedEventArgs e)
        {
            CustomizeButton.Flyout?.Hide();
            _editingItem = null;
            ModalTitleText.Text = L.T("Ntp_AddSiteLink");
            SiteTitleInput.Text = string.Empty;
            SiteUrlInput.Text = string.Empty;
            SitePinCheckBox.IsChecked = true;
            EditSiteModal.Visibility = Visibility.Visible;
            SiteTitleInput.Focus(FocusState.Programmatic);
        }

        private async void SaveTopSiteModal_Click(object sender, RoutedEventArgs e)
        {
            string url = SiteUrlInput.Text?.Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                SiteUrlInput.Focus(FocusState.Programmatic);
                return;
            }

            await BrowserDataService.Instance.AddOrUpdateTopSiteAsync(
                _editingItem,
                SiteTitleInput.Text?.Trim(),
                url,
                SitePinCheckBox.IsChecked == true);

            EditSiteModal.Visibility = Visibility.Collapsed;
            _editingItem = null;
        }

        private void CancelTopSiteModal_Click(object sender, RoutedEventArgs e)
        {
            EditSiteModal.Visibility = Visibility.Collapsed;
            _editingItem = null;
        }

        private async void ShowTopSitesToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressToggleEvent) return;
            BrowserDataService.Instance.Settings.ShowTopSitesOnNewTab = ShowTopSitesToggle.IsOn;
            TopSitesSection.Visibility = ShowTopSitesToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private async void ResetTopSitesButton_Click(object sender, RoutedEventArgs e)
        {
            CustomizeButton.Flyout?.Hide();
            await BrowserDataService.Instance.ResetDefaultTopSitesAsync();
        }
    }
}
