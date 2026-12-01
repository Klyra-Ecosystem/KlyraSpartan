using System;
using System.Linq;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public sealed partial class SetAsidePanel : UserControl
    {
        public event EventHandler CloseRequested;
        public event EventHandler<SetAsideGroup> RestoreGroupRequested;
        public event EventHandler<SetAsideTabEntry> RestoreSingleTabRequested;
        public event EventHandler<string> StatusNotificationRequested;

        public SetAsidePanel()
        {
            this.InitializeComponent();
            GroupsItemsControl.ItemsSource = BrowserDataService.Instance.SetAsideGroups;
            BrowserDataService.Instance.SetAsideChanged += OnSetAsideChanged;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Unloaded += SetAsidePanel_Unloaded;
            ApplyLocalization();
            RefreshEmptyState();
        }

        private void SetAsidePanel_Unloaded(object sender, RoutedEventArgs e)
        {
            BrowserDataService.Instance.SetAsideChanged -= OnSetAsideChanged;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                ApplyLocalization();
                RefreshTimestampsAndState();
            });
        }

        public void ApplyLocalization()
        {
            SetAsideHeaderText.Text = L.T("SetAside_Header");
            ToolTipService.SetToolTip(CloseSetAsideButton, L.T("Common_Close"));
            SetAsideEmptyTitleText.Text = L.T("SetAside_EmptyTitle");
            SetAsideEmptyDescText.Text = L.T("SetAside_EmptyDesc");
        }

        public void RefreshTimestampsAndState()
        {
            foreach (var group in BrowserDataService.Instance.SetAsideGroups)
            {
                group.NotifyHeaderChanged();
            }
            RefreshEmptyState();
        }

        private void OnSetAsideChanged(object sender, EventArgs e)
        {
            RefreshEmptyState();
        }

        private void RefreshEmptyState()
        {
            bool empty = BrowserDataService.Instance.SetAsideGroups.Count == 0;
            EmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            GroupsScrollViewer.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Backdrop_Tapped(object sender, TappedRoutedEventArgs e)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private void ClosePanel_Click(object sender, RoutedEventArgs e)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private void RestoreGroup_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is SetAsideGroup group)
            {
                RestoreGroupRequested?.Invoke(this, group);
            }
        }

        private async void FavoriteGroup_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is SetAsideGroup group)
            {
                string folder = L.F("SetAside_FolderPrefix", group.CreatedAtUtc.LocalDateTime.ToString("dd/MM HH:mm"));
                foreach (var tab in group.Tabs.ToList())
                {
                    await BrowserDataService.Instance.AddOrUpdateFavoriteAsync(tab.Title, tab.Url, folder, false);
                }
                StatusNotificationRequested?.Invoke(this, L.F("SetAside_FavoritedToast", folder));
            }
        }

        private async void DeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is SetAsideGroup group)
            {
                await BrowserDataService.Instance.RemoveSetAsideGroupAsync(group);
            }
        }

        private void RestoreSingleTab_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is SetAsideTabEntry entry)
            {
                RestoreSingleTabRequested?.Invoke(this, entry);
            }
        }

        private async void RemoveSingleTab_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is SetAsideTabEntry entry)
            {
                var parent = BrowserDataService.Instance.SetAsideGroups.FirstOrDefault(g => g.Id == entry.GroupId);
                if (parent != null)
                {
                    await BrowserDataService.Instance.RemoveSingleSetAsideTabAsync(parent, entry);
                }
            }
        }
    }
}

