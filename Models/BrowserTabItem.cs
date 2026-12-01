using System;
using System.Collections.Generic;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Models
{
    public sealed class BrowserTabItem : ObservableObject
    {
        private string _title = L.T("Tab_NewTab");
        private string _url = "about:tabs";
        private ImageSource _faviconSource;
        private bool _isLoading;
        private bool _isSelected;
        private bool _isPinned;
        private bool _isNewTab = true;
        private bool _isInReadingView;
        private int _zoomPercent = 100;
        private double _tabWidth = 220;
        private bool _showRightDivider = true;

        public string Id { get; } = Guid.NewGuid().ToString("N");

        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, string.IsNullOrWhiteSpace(value) ? L.T("Tab_NewTab") : value);
        }

        public string Url
        {
            get => _url;
            set
            {
                if (SetProperty(ref _url, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(IsHttps));
                    OnPropertyChanged(nameof(SecurityGlyph));
                    OnPropertyChanged(nameof(SecurityDescription));
                }
            }
        }

        public ImageSource FaviconSource
        {
            get => _faviconSource;
            set
            {
                if (SetProperty(ref _faviconSource, value))
                {
                    OnPropertyChanged(nameof(HasCustomFavicon));
                }
            }
        }

        public bool HasCustomFavicon => FaviconSource != null;
        public string FaviconUrl { get; set; }

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value))
                {
                    OnPropertyChanged(nameof(ShowCloseButton));
                    OnPropertyChanged(nameof(ShowTabTitle));
                }
            }
        }

        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (SetProperty(ref _isPinned, value))
                {
                    OnPropertyChanged(nameof(ShowCloseButton));
                    OnPropertyChanged(nameof(ShowTabTitle));
                }
            }
        }

        public bool ShowCloseButton => _isSelected && !_isPinned;
        public string CloseTabTooltip => L.T("Tab_CloseTooltip");
        public bool ShowTabTitle => !_isPinned && (_isSelected || _tabWidth >= 62.0);

        public bool IsNewTab
        {
            get => _isNewTab;
            set
            {
                if (SetProperty(ref _isNewTab, value))
                {
                    OnPropertyChanged(nameof(SecurityGlyph));
                    OnPropertyChanged(nameof(SecurityDescription));
                    OnPropertyChanged(nameof(DefaultTabGlyph));
                }
            }
        }

        public string DefaultTabGlyph => _isNewTab ? "\uE7C3" : "\uE774";

        public bool IsInReadingView
        {
            get => _isInReadingView;
            set => SetProperty(ref _isInReadingView, value);
        }

        public string OriginalUrlBeforeReadingView { get; set; }
        public string LastCommittedUrl { get; set; }
        public string LastAttemptedUrl { get; set; }
        public string StatusBarText { get; set; }
        public Dictionary<ulong, string> PendingNavigations { get; } = new Dictionary<ulong, string>();
        public ulong LatestMainFrameNavigationId { get; set; }
        public DateTime LastDownloadStartedUtc { get; set; } = DateTime.MinValue;
        public string LastDownloadHost { get; set; }
        public DownloadRecord ActiveTabDownload { get; set; }
        public bool HasErrorOverlayVisible { get; set; }
        public bool IsPopupCandidateForDownload { get; set; }
        public bool IsClosingAnimated { get; set; }
        public bool AnimateEntrancePending { get; set; }

        public int ZoomPercent
        {
            get => _zoomPercent;
            set => SetProperty(ref _zoomPercent, Math.Max(25, Math.Min(500, value)));
        }

        public double TabWidth
        {
            get => _tabWidth;
            set
            {
                if (Math.Abs(_tabWidth - value) > 0.4)
                {
                    _tabWidth = value;
                    OnPropertyChanged(nameof(TabWidth));
                    OnPropertyChanged(nameof(ShowTabTitle));
                }
            }
        }

        public bool ShowRightDivider
        {
            get => _showRightDivider;
            set => SetProperty(ref _showRightDivider, value);
        }

        public bool IsHttps => !IsNewTab && Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        public string SecurityGlyph
        {
            get
            {
                if (IsNewTab) return "\uE721";
                if (IsInReadingView) return "\uE736";
                if (Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "\uE72E";
                if (Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return "\uE785";
                return "\uE946";
            }
        }

        public string SecurityDescription
        {
            get
            {
                if (IsNewTab) return L.T("Ssl_SearchOrAddress");
                if (IsInReadingView) return L.T("Ssl_ReadingActive");
                if (Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return L.F("Ssl_HttpsSecure", UrlHelper.ExtractDomain(Url));
                if (Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    return L.T("Ssl_HttpUnencrypted");
                return L.T("Ssl_InternalPage");
            }
        }

        public void RefreshLocalizedLabels(bool isInPrivate)
        {
            if (IsNewTab && !isInPrivate && LocalizationService.Instance.IsDefaultNewTabTitle(_title))
            {
                Title = L.T("Tab_NewTab");
            }
            OnPropertyChanged(nameof(SecurityDescription));
            OnPropertyChanged(nameof(CloseTabTooltip));
        }

        public WebView2 WebView { get; set; }
        public FrameworkElement HostContainer { get; set; }
        public UIElement NewTabElement { get; set; }
        public UIElement ErrorOverlayElement { get; set; }
        public bool IsWebViewInitialized { get; set; }
        public string PendingNavigationUrl { get; set; }
    }
}

