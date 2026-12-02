using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Data.Json;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.System.Diagnostics;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Core;
using Windows.UI.StartScreen;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;
using Klyra_Remastered.Views;

namespace Klyra_Remastered
{
    public sealed partial class MainPage : Page
    {
        public ObservableCollection<BrowserTabItem> Tabs { get; } = new ObservableCollection<BrowserTabItem>();

        private readonly Dictionary<BrowserTabItem, FrameworkElement> _tabAnimElements = new Dictionary<BrowserTabItem, FrameworkElement>();
        private readonly Dictionary<BrowserTabItem, FrameworkElement> _tabOuterContainers = new Dictionary<BrowserTabItem, FrameworkElement>();
        private readonly Dictionary<BrowserTabItem, Task> _tabWebViewInitTasks = new Dictionary<BrowserTabItem, Task>();
        private readonly List<BrowserPopupWindow> _openPopupWindows = new List<BrowserPopupWindow>();
        private int _popupZCounter = 1;

        private bool _isInitialTabLayoutComplete;
        private bool _stripSlideImplicitArmed;
        private DateTimeOffset _keepStripSlideImplicitUntilUtc = DateTimeOffset.MinValue;
        private PendingSitePermissionRequest _activePermissionRequest;

        private static readonly HashSet<string> _potentiallyDangerousExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".msp", ".cmd", ".bat", ".ps1", ".scr", ".vbs", ".vbe",
            ".js", ".jse", ".wsf", ".wsh", ".reg", ".dll", ".com", ".jar", ".hta",
            ".cpl", ".msc", ".apk", ".iso", ".img"
        };

        private static readonly HashSet<string> _downloadFileExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle",
            ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz",
            ".iso", ".img", ".dmg", ".pkg", ".deb", ".rpm", ".apk", ".cab", ".bin", ".jar"
        };

        private static readonly string[] _knownDownloadCdnHostFragments = new[]
        {
            "dl.google.com",
            "release-assets.githubusercontent.com",
            "objects.githubusercontent.com",
            "codeload.github.com",
            "github-production-release-asset"
        };

        private DateTime _lastAnyDownloadStartedUtc = DateTime.MinValue;
        private string _lastAnyDownloadHost;

        private BrowserTabItem _activeTab;
        private DownloadRecord _activeBarDownload;

        private bool _isInPrivate;
        private bool _isHubPinned;

        // Address bar inline autocomplete state
        private bool _suppressAddressAutocomplete;
        private bool _lastAddressKeyWasBackOrDelete;
        private AutocompleteSuggestion _activeAddressSuggestion;
        private List<AutocompleteSuggestion> _addressSuggestions = new List<AutocompleteSuggestion>();

        private ReadingViewThemeKind _readingTheme = ReadingViewThemeKind.Paper;
        private int _readingFontSize = 19;
        private string _lastCachedArticleJson;
        private DispatcherTimer _toastTimer;
        private DispatcherTimer _tabHoverTimer;
        private DispatcherTimer _startupUpdateTimer;
        private DispatcherTimer _hourlyUpdateTimer;
        private DispatcherTimer _remindLaterUpdateTimer;
        private AppReleaseInfo _snoozedReleaseInfo;
        private bool _isUpdateDialogOpen;
        private static bool _initialStartupUpdateChecked;
        private BrowserTabItem _hoveredTab;
        private FrameworkElement _hoveredTabElement;
        private Point _hoverAnchorPoint;
        private int _hoverCardRequestVersion;
        private bool _isAccountDialogOpen;
        private string _lastToolbarAvatarData;
        private AutofillEntry _pendingCapturedAutofill;

        public MainPage()
        {
            this.InitializeComponent();

            TabsItemsControl.ItemsSource = Tabs;

            // Wire title bar drag region & inset updates
            Window.Current.SetTitleBar(TitleBarDragRegion);
            var coreTitleBar = CoreApplication.GetCurrentView().TitleBar;
            coreTitleBar.LayoutMetricsChanged += CoreTitleBar_LayoutMetricsChanged;
            UpdateTitleBarInsets(coreTitleBar);

            // Wire Hub, Settings, SetAside, and WebNotes events
            BrowserHubPane.CloseRequested += (_, __) => CloseRightDrawer();
            BrowserHubPane.PinStateChanged += BrowserHubPane_PinStateChanged;
            BrowserHubPane.NavigateRequested += (_, url) =>
            {
                if (!_isHubPinned) CloseRightDrawer();
                NavigateActiveTab(url);
            };
            BrowserHubPane.StatusMessageRequested += (_, msg) => ShowToast(msg);
            BrowserHubPane.AcceptDownloadRequested += async (_, rec) => await AcceptDownloadAsync(rec, autoRun: false);
            BrowserHubPane.SaveAsDownloadRequested += async (_, rec) => await PromptSaveAsForDownloadAsync(rec);
            BrowserHubPane.CancelDownloadRequested += async (_, rec) => await CancelDownloadRecordAsync(rec);
            BrowserHubPane.LaunchDownloadRequested += async (_, rec) => await TryLaunchDownloadedFileAsync(rec);

            RecentlyClosedListView.ItemsSource = BrowserDataService.Instance.RecentlyClosedTabs;
            BrowserDataService.Instance.RecentlyClosedChanged += (_, __) =>
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, RefreshRecentlyClosedFlyoutState);
            };

            BrowserSettingsPane.CloseRequested += (_, __) => CloseRightDrawer();
            BrowserSettingsPane.ClearDataRequested += BrowserSettingsPane_ClearDataRequested;
            BrowserSettingsPane.OpenAccountDialogRequested += async (_, mode) => await OpenKlyraAccountDialogAsync(mode);
            BrowserSettingsPane.Security2FaVerificationRequested += async (_, secRes) => await OpenSecurity2FaDialogAsync(secRes);
            BrowserSettingsPane.NavigateUrlRequested += (_, portalUrl) =>
            {
                CloseRightDrawer();
                OpenUrlInNewTab(portalUrl, selectImmediately: true);
            };

            BrowserSetAsidePanel.CloseRequested += (_, __) => SetSetAsideOverlayVisible(false);
            BrowserSetAsidePanel.RestoreGroupRequested += BrowserSetAsidePanel_RestoreGroupRequested;
            BrowserSetAsidePanel.RestoreSingleTabRequested += BrowserSetAsidePanel_RestoreSingleTabRequested;
            BrowserSetAsidePanel.StatusNotificationRequested += (_, msg) => ShowToast(msg);

            BrowserWebNotesOverlay.ExitRequested += (_, __) => EndWebNotesSession();
            BrowserWebNotesOverlay.StatusMessageRequested += (_, msg) => ShowToast(msg);

            // Subscribe to global service changes
            BrowserDataService.Instance.SettingsChanged += OnGlobalSettingsChanged;
            BrowserDataService.Instance.FavoritesChanged += OnGlobalFavoritesChanged;
            BrowserDataService.Instance.SetAsideChanged += OnGlobalSetAsideChanged;
            KlyraAccountService.Instance.AuthStateChanged += OnAccountOrSyncChanged;
            KlyraAccountService.Instance.SessionExpired += OnAccountSessionExpired;
            KlyraSyncService.Instance.SyncStatusChanged += OnAccountOrSyncChanged;
            AutofillService.Instance.AutofillChanged += OnAutofillProfilesChanged;
            LocalizationService.Instance.LanguageChanged += OnGlobalLanguageChanged;

            ApplyLocalization();
            RefreshAccountToolbarVisuals();

            // Wire Windows 10 Share UI
            DataTransferManager dataTransferManager = DataTransferManager.GetForCurrentView();
            dataTransferManager.DataRequested += DataTransferManager_DataRequested;

            // Global keyboard shortcuts
            Window.Current.CoreWindow.Dispatcher.AcceleratorKeyActivated += CoreDispatcher_AcceleratorKeyActivated;

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _toastTimer.Tick += (_, __) =>
            {
                _toastTimer.Stop();
                BottomToastBanner.Visibility = Visibility.Collapsed;
            };

            _tabHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.0) };
            _tabHoverTimer.Tick += TabHoverTimer_Tick;

            // Automatic silent update check: 8 seconds after opening, then every 60 minutes in background
            _startupUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _startupUpdateTimer.Tick += async (_, __) =>
            {
                _startupUpdateTimer.Stop();
                if (!_initialStartupUpdateChecked)
                {
                    _initialStartupUpdateChecked = true;
                    await CheckAndHandleAppUpdateAsync(isManualTrigger: false);
                }
            };

            _hourlyUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(60) };
            _hourlyUpdateTimer.Tick += async (_, __) =>
            {
                if (_remindLaterUpdateTimer != null && _remindLaterUpdateTimer.IsEnabled) return;
                await CheckAndHandleAppUpdateAsync(isManualTrigger: false);
            };

            // Exact 15-minute snooze timer when user selects "Lembrar-me mais tarde"
            _remindLaterUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
            _remindLaterUpdateTimer.Tick += async (_, __) =>
            {
                _remindLaterUpdateTimer.Stop();
                if (_snoozedReleaseInfo != null)
                {
                    await PresentUpdateDialogAsync(
                        AppUpdateService.GetCurrentInstalledVersionString(),
                        _snoozedReleaseInfo);
                }
                else
                {
                    await CheckAndHandleAppUpdateAsync(isManualTrigger: false);
                }
            };

            this.Loaded += (_, __) =>
            {
                _isInitialTabLayoutComplete = true;
                if (!_isInPrivate)
                {
                    if (!_initialStartupUpdateChecked)
                    {
                        _startupUpdateTimer.Start();
                    }
                    _hourlyUpdateTimer.Start();
                }
            };
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            string initialUrl = null;
            if (e.Parameter is BrowserLaunchParams launchParams)
            {
                _isInPrivate = launchParams.IsInPrivate;
                initialUrl = launchParams.InitialUrl;
            }
            else if (e.Parameter is string rawArg && !string.IsNullOrWhiteSpace(rawArg))
            {
                initialUrl = rawArg;
            }

            if (_isInPrivate)
            {
                InPrivateTitleBadge.Visibility = Visibility.Visible;
                SweepCurrentTabsButton.IsEnabled = false;
                ApplicationView.GetForCurrentView().Title = "InPrivate";
            }

            ApplyCurrentSettingsToWindow();
            RefreshFavoritesBarItems();
            RefreshSetAsideBadge();

            if (Tabs.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(initialUrl))
                {
                    OpenUrlInNewTab(initialUrl, selectImmediately: true);
                }
                else if (!_isInPrivate && BrowserDataService.Instance.Settings.OpenWith == StartupOpenMode.HomePage)
                {
                    OpenUrlInNewTab(BrowserDataService.Instance.Settings.HomePageUrl, selectImmediately: true);
                }
                else
                {
                    CreateNewTab(initialUrl: null, selectImmediately: true);
                }
            }
        }

        // =====================================================================
        // EDGE LEGACY TAB SLIDE-UP/DOWN & COMPOSITION '+' SMOOTH GLIDE
        // =====================================================================
        private void TabOuterItemGrid_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is BrowserTabItem tab)
            {
                _tabOuterContainers[tab] = fe;
            }
        }

        private void ArmTabStripSlideImplicitAnimations(int durationMs)
        {
            if (!_isInitialTabLayoutComplete || NewTabPlusButton == null) return;

            try
            {
                Visual plusVisual = ElementCompositionPreview.GetElementVisual(NewTabPlusButton);
                Compositor comp = plusVisual.Compositor;

                CubicBezierEasingFunction easeOut = comp.CreateCubicBezierEasingFunction(
                    new Vector2(0.16f, 1.0f),
                    new Vector2(0.30f, 1.0f));

                Vector3KeyFrameAnimation offsetAnim = comp.CreateVector3KeyFrameAnimation();
                offsetAnim.Target = "Offset";
                offsetAnim.InsertExpressionKeyFrame(1.0f, "this.FinalValue", easeOut);
                offsetAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

                ImplicitAnimationCollection implicitMap = comp.CreateImplicitAnimationCollection();
                implicitMap["Offset"] = offsetAnim;

                plusVisual.ImplicitAnimations = implicitMap;

                if (_tabOuterContainers.Count <= 45)
                {
                    foreach (FrameworkElement container in _tabOuterContainers.Values)
                    {
                        if (container != null)
                        {
                            ElementCompositionPreview.GetElementVisual(container).ImplicitAnimations = implicitMap;
                        }
                    }
                }

                _stripSlideImplicitArmed = true;
                _keepStripSlideImplicitUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(durationMs + 75);
            }
            catch { }
        }

        private void DisarmTabStripSlideImplicitAnimationsIfIdle()
        {
            if (!_stripSlideImplicitArmed) return;
            if (DateTimeOffset.UtcNow <= _keepStripSlideImplicitUntilUtc) return;

            _stripSlideImplicitArmed = false;
            try
            {
                if (NewTabPlusButton != null)
                {
                    ElementCompositionPreview.GetElementVisual(NewTabPlusButton).ImplicitAnimations = null;
                }
                foreach (FrameworkElement container in _tabOuterContainers.Values)
                {
                    if (container != null)
                    {
                        ElementCompositionPreview.GetElementVisual(container).ImplicitAnimations = null;
                    }
                }
            }
            catch { }
        }

        private void TabAnimatableContent_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is BrowserTabItem tab)
            {
                _tabAnimElements[tab] = fe;
                if (tab.AnimateEntrancePending)
                {
                    tab.AnimateEntrancePending = false;
                    RunTabVerticalAnimation(fe, fromY: 32.0, toY: 0.0, fromOpacity: 0.25, toOpacity: 1.0, durationMs: 210, easeOut: true, onCompleted: null);
                }
            }
        }

        private static void RunTabVerticalAnimation(
            FrameworkElement target,
            double fromY,
            double toY,
            double fromOpacity,
            double toOpacity,
            int durationMs,
            bool easeOut,
            Action onCompleted)
        {
            if (target == null)
            {
                onCompleted?.Invoke();
                return;
            }

            TranslateTransform tt = target.RenderTransform as TranslateTransform;
            if (tt == null)
            {
                tt = new TranslateTransform();
                target.RenderTransform = tt;
            }

            var sb = new Storyboard();
            var dur = new Duration(TimeSpan.FromMilliseconds(durationMs));
            var easing = new CubicEase
            {
                EasingMode = easeOut ? EasingMode.EaseOut : EasingMode.EaseIn
            };

            var slideAnim = new DoubleAnimation
            {
                From = fromY,
                To = toY,
                Duration = dur,
                EasingFunction = easing
            };
            Storyboard.SetTarget(slideAnim, tt);
            Storyboard.SetTargetProperty(slideAnim, "Y");
            sb.Children.Add(slideAnim);

            var fadeAnim = new DoubleAnimation
            {
                From = fromOpacity,
                To = toOpacity,
                Duration = dur,
                EasingFunction = easing
            };
            Storyboard.SetTarget(fadeAnim, target);
            Storyboard.SetTargetProperty(fadeAnim, "Opacity");
            sb.Children.Add(fadeAnim);

            if (onCompleted != null)
            {
                sb.Completed += (_, __) => onCompleted();
            }

            sb.Begin();
        }

        // =====================================================================
        // TITLE BAR & DYNAMIC PROPORTIONAL TAB WIDTHS
        // =====================================================================
        private void CoreTitleBar_LayoutMetricsChanged(CoreApplicationViewTitleBar sender, object args)
        {
            UpdateTitleBarInsets(sender);
        }

        private void UpdateTitleBarInsets(CoreApplicationViewTitleBar coreTitleBar)
        {
            DisarmTabStripSlideImplicitAnimationsIfIdle();
            double rightInset = coreTitleBar.SystemOverlayRightInset;
            CaptionButtonsReservedColumn.Width = new GridLength(rightInset > 0 ? rightInset : 138);
            RecalculateTabWidths();
        }

        private void TopTitleBarGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            DisarmTabStripSlideImplicitAnimationsIfIdle();
            RecalculateTabWidths();
            PositionAddressSuggestionsOverlay();
        }

        private void TabsAndDragHostGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            DisarmTabStripSlideImplicitAnimationsIfIdle();
            RecalculateTabWidths();
        }

        private void AddressBarOuterBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            PositionAddressSuggestionsOverlay();
        }

        private void PositionAddressSuggestionsOverlay()
        {
            try
            {
                if (AddressBarOuterBorder.ActualWidth > 0)
                {
                    GeneralTransform gt = AddressBarOuterBorder.TransformToVisual(RootBrowserGrid);
                    Point pt = gt.TransformPoint(new Point(0, 0));
                    AddressSuggestionsBorder.Margin = new Thickness(pt.X, 0, 0, 0);
                    AddressSuggestionsBorder.Width = AddressBarOuterBorder.ActualWidth;
                }
            }
            catch
            {
                // Ignore if visual tree not yet ready
            }
        }

        private void RecalculateTabWidths()
        {
            int totalOpen = 0;
            int pinnedCount = 0;
            bool hasNonBlankTab = false;
            bool activeIsUnpinned = false;

            for (int i = 0; i < Tabs.Count; i++)
            {
                BrowserTabItem t = Tabs[i];
                if (t.IsClosingAnimated) continue;
                totalOpen++;
                if (t.IsPinned) pinnedCount++;
                if (!t.IsNewTab) hasNonBlankTab = true;
                if (t == _activeTab && !t.IsPinned) activeIsUnpinned = true;
            }

            if (totalOpen == 0) return;

            double totalHostWidth = TabsAndDragHostGrid.ActualWidth;
            if (totalHostWidth <= 0)
            {
                totalHostWidth = Math.Max(320.0, Window.Current.Bounds.Width - 300.0);
            }

            const double plusButtonWidth = 34.0;
            const double minDragWidth = 48.0;
            const double scrollButtonsTotalWidth = 52.0; // 26px '<' + 26px '>'
            const double minCompactWidth = 40.0;
            const double minActiveUnpinnedWidth = 98.0;
            const double maxNormalWidth = 216.0;

            double maxNoScrollStripWidth = Math.Max(96.0, totalHostWidth - plusButtonWidth - minDragWidth);
            int normalCount = totalOpen - pinnedCount;
            double pinnedTotal = pinnedCount * minCompactWidth;

            double minRequiredWidth = pinnedTotal +
                (activeIsUnpinned
                    ? (Math.Max(0, normalCount - 1) * minCompactWidth + minActiveUnpinnedWidth)
                    : (normalCount * minCompactWidth));

            bool isOverflowing = minRequiredWidth > maxNoScrollStripWidth + 0.5;

            double inactiveNormalWidth = maxNormalWidth;
            double activeNormalWidth = maxNormalWidth;

            if (!isOverflowing)
            {
                if (TabScrollLeftButton.Visibility != Visibility.Collapsed)
                    TabScrollLeftButton.Visibility = Visibility.Collapsed;
                if (TabScrollRightButton.Visibility != Visibility.Collapsed)
                    TabScrollRightButton.Visibility = Visibility.Collapsed;

                TabsScrollViewer.MaxWidth = maxNoScrollStripWidth;

                if (normalCount > 0)
                {
                    double rem = Math.Max(0.0, maxNoScrollStripWidth - pinnedTotal);
                    double evenWidth = Math.Min(maxNormalWidth, rem / normalCount);
                    if (evenWidth >= minActiveUnpinnedWidth || !activeIsUnpinned)
                    {
                        inactiveNormalWidth = Math.Max(minCompactWidth, evenWidth);
                        activeNormalWidth = inactiveNormalWidth;
                    }
                    else
                    {
                        activeNormalWidth = minActiveUnpinnedWidth;
                        int inactiveCount = Math.Max(1, normalCount - 1);
                        inactiveNormalWidth = Math.Max(minCompactWidth, (rem - activeNormalWidth) / inactiveCount);
                    }
                }
            }
            else
            {
                if (TabScrollLeftButton.Visibility != Visibility.Visible)
                    TabScrollLeftButton.Visibility = Visibility.Visible;
                if (TabScrollRightButton.Visibility != Visibility.Visible)
                    TabScrollRightButton.Visibility = Visibility.Visible;

                double maxScrollStripWidth = Math.Max(76.0, totalHostWidth - plusButtonWidth - minDragWidth - scrollButtonsTotalWidth);
                TabsScrollViewer.MaxWidth = maxScrollStripWidth;

                inactiveNormalWidth = minCompactWidth;
                activeNormalWidth = Math.Min(104.0, maxScrollStripWidth);
            }

            int count = Tabs.Count;
            for (int i = 0; i < count; i++)
            {
                BrowserTabItem tab = Tabs[i];
                if (!tab.IsClosingAnimated)
                {
                    if (tab.IsPinned)
                    {
                        tab.TabWidth = minCompactWidth;
                    }
                    else
                    {
                        tab.TabWidth = tab.IsSelected ? activeNormalWidth : inactiveNormalWidth;
                    }
                }
                bool nextIsSelected = (i + 1 < count) && Tabs[i + 1].IsSelected;
                tab.ShowRightDivider = !tab.IsSelected && !nextIsSelected;
            }

            SweepCurrentTabsButton.IsEnabled = !_isInPrivate && hasNonBlankTab;
            UpdateTabScrollButtonsState();
        }

        private void UpdateTabScrollButtonsState()
        {
            if (TabScrollLeftButton.Visibility != Visibility.Visible) return;
            double offset = TabsScrollViewer.HorizontalOffset;
            double scrollable = TabsScrollViewer.ScrollableWidth;
            TabScrollLeftButton.IsEnabled = offset > 1.0;
            TabScrollRightButton.IsEnabled = scrollable <= 0.0 || offset < scrollable - 1.0;
        }

        private void TabsScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            HideTabHoverMemoryCard();
            UpdateTabScrollButtonsState();
        }

        private void TabScrollLeftButton_Click(object sender, RoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
            double target = Math.Max(0.0, TabsScrollViewer.HorizontalOffset - 220.0);
            TabsScrollViewer.ChangeView(target, null, null, disableAnimation: false);
        }

        private void TabScrollRightButton_Click(object sender, RoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
            double target = TabsScrollViewer.HorizontalOffset + 220.0;
            TabsScrollViewer.ChangeView(target, null, null, disableAnimation: false);
        }

        private void TabsScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
            if (TabsScrollViewer.ScrollableWidth <= 0) return;
            int delta = e.GetCurrentPoint(TabsScrollViewer).Properties.MouseWheelDelta;
            if (delta != 0)
            {
                e.Handled = true;
                double nextOffset = Math.Max(0.0, TabsScrollViewer.HorizontalOffset - (delta * 1.15));
                TabsScrollViewer.ChangeView(nextOffset, null, null, disableAnimation: true);
            }
        }

        private void ScrollTabIntoView(BrowserTabItem targetTab)
        {
            if (targetTab == null) return;
            double left = 0.0;
            bool found = false;
            for (int i = 0; i < Tabs.Count; i++)
            {
                BrowserTabItem t = Tabs[i];
                if (t == targetTab)
                {
                    found = true;
                    break;
                }
                if (!t.IsClosingAnimated)
                {
                    left += t.TabWidth;
                }
            }
            if (!found) return;

            double right = left + targetTab.TabWidth;
            double viewportWidth = TabsScrollViewer.MaxWidth;
            if (TabsScrollViewer.ViewportWidth > 0 && TabsScrollViewer.ViewportWidth < viewportWidth)
            {
                viewportWidth = TabsScrollViewer.ViewportWidth;
            }
            if (double.IsInfinity(viewportWidth) || viewportWidth <= 0) return;

            double currentOffset = TabsScrollViewer.HorizontalOffset;
            if (left < currentOffset)
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    TabsScrollViewer.ChangeView(Math.Max(0.0, left - 8.0), null, null, disableAnimation: false);
                });
            }
            else if (right > currentOffset + viewportWidth)
            {
                double desired = right - viewportWidth + 8.0;
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    TabsScrollViewer.ChangeView(Math.Max(0.0, desired), null, null, disableAnimation: false);
                });
            }
        }

        // =====================================================================
        // THEME & SETTINGS SYNCHRONIZATION
        // =====================================================================
        private void OnGlobalSettingsChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                ApplyCurrentSettingsToWindow();
            });
        }

        private void ApplyCurrentSettingsToWindow()
        {
            BrowserSettings s = BrowserDataService.Instance.Settings;
            bool isDark = _isInPrivate || s.Theme == AppThemeMode.Dark;

            RootBrowserGrid.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
            App.ConfigureTitleBarForCurrentView(isDark);

            HomeButton.Visibility = s.ShowHomeButton ? Visibility.Visible : Visibility.Collapsed;
            FavoritesBarBorder.Visibility = s.ShowFavoritesBar ? Visibility.Visible : Visibility.Collapsed;

            if (FocusManager.GetFocusedElement() != AddressTextBox)
            {
                AddressBarOuterBorder.BorderBrush = new SolidColorBrush(
                    isDark ? Color.FromArgb(255, 86, 86, 86) : Color.FromArgb(255, 179, 179, 179));
            }

            foreach (var tab in Tabs)
            {
                WebView2NativeUiHandler.ApplyThemeSurface(tab.WebView, tab.WebView?.CoreWebView2, isDark);
            }

            foreach (var popup in _openPopupWindows)
            {
                popup.ApplyTheme(isDark);
            }

            SyncToolbarFromActiveTab();
        }

        private void OnGlobalFavoritesChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                RefreshFavoritesBarItems();
                UpdateStarIconForActiveTab();
            });
        }

        private void OnGlobalSetAsideChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, RefreshSetAsideBadge);
        }

        private void RefreshFavoritesBarItems()
        {
            var barItems = BrowserDataService.Instance.Favorites.Where(f => f.IsOnFavoritesBar).ToList();
            if (barItems.Count == 0 && BrowserDataService.Instance.Favorites.Count > 0)
            {
                barItems = BrowserDataService.Instance.Favorites.Take(8).ToList();
            }
            FavoritesBarItemsControl.ItemsSource = barItems;
            FavoritesBarEmptyHint.Visibility = barItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshSetAsideBadge()
        {
            bool hasGroups = BrowserDataService.Instance.SetAsideGroups.Count > 0;
            SetAsideActiveBadgeDot.Visibility = hasGroups ? Visibility.Visible : Visibility.Collapsed;
        }

        // =====================================================================
        // TAB LIFECYCLE, LAZY WEBVIEW2 ENGINE & REAL OAUTH POPUP WINDOWS
        // =====================================================================
        public BrowserTabItem CreateNewTab(
            string initialUrl = null,
            bool selectImmediately = true,
            bool isPopupCandidate = false,
            bool forceInitWebView = false,
            bool skipInitialNavigate = false)
        {
            bool isBlankNtp = !forceInitWebView &&
                (string.IsNullOrWhiteSpace(initialUrl) || initialUrl.Equals("about:tabs", StringComparison.OrdinalIgnoreCase));

            var tab = new BrowserTabItem
            {
                Title = _isInPrivate ? "InPrivate" : (!isBlankNtp && !string.IsNullOrWhiteSpace(initialUrl) ? UrlHelper.ExtractDomain(initialUrl) : L.T("Tab_NewTab")),
                Url = (!isBlankNtp && !string.IsNullOrWhiteSpace(initialUrl) && !isPopupCandidate) ? initialUrl : "about:tabs",
                IsNewTab = isBlankNtp,
                IsPopupCandidateForDownload = isPopupCandidate,
                AnimateEntrancePending = selectImmediately || Tabs.Count < 45,
                PendingNavigationUrl = (!isBlankNtp && !skipInitialNavigate) ? initialUrl : null
            };

            if (!isBlankNtp && !string.IsNullOrWhiteSpace(initialUrl) && !isPopupCandidate)
            {
                FaviconService.Instance.ApplyImmediateCacheOrReset(tab, initialUrl);
            }

            // Smoothly glide '+' button to the right (~148ms CubicBezier EaseOut) accompanying the new tab
            ArmTabStripSlideImplicitAnimations(durationMs: 148);

            Tabs.Add(tab);

            if (selectImmediately || forceInitWebView)
            {
                EnsureTabViewportCreated(tab);
                // Always pre-warm CoreWebView2 immediately in background even on blank New Tab so Enter navigates in 0ms!
                _ = EnsureTabWebViewInitializedAsync(tab);
            }

            if (selectImmediately)
            {
                SelectTab(tab);
            }
            else
            {
                RecalculateTabWidths();
            }

            return tab;
        }

        public void OpenUrlInNewTab(string rawUrl, bool selectImmediately = true)
        {
            string resolved = UrlHelper.ResolveInputToUrl(rawUrl, BrowserDataService.Instance.Settings.SearchEngine);
            CreateNewTab(resolved, selectImmediately);
        }

        private void EnsureTabViewportCreated(BrowserTabItem tab)
        {
            if (tab == null || tab.HostContainer != null) return;

            var tabHostGrid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Visibility = (tab == _activeTab) ? Visibility.Visible : Visibility.Collapsed
            };

            var errorOverlay = new ErrorPageOverlay
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Visibility = Visibility.Collapsed
            };
            errorOverlay.RetryRequested += (_, retryUrl) =>
            {
                NavigateTab(tab, retryUrl);
            };
            errorOverlay.SearchWebRequested += (_, query) =>
            {
                string searchUrl = UrlHelper.BuildSearchUrl(query, BrowserDataService.Instance.Settings.SearchEngine);
                NavigateTab(tab, searchUrl);
            };

            var ntp = new NewTabView
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Visibility = tab.IsNewTab ? Visibility.Visible : Visibility.Collapsed
            };
            ntp.SetInPrivateMode(_isInPrivate);
            ntp.NavigateRequested += (_, rawQuery) =>
            {
                // 0ms immediate navigation first; disk persistence runs asynchronously after Navigate()
                SelectTab(tab);
                string resolved = UrlHelper.ResolveInputToUrl(rawQuery, BrowserDataService.Instance.Settings.SearchEngine);
                NavigateTab(tab, resolved, updateAddressImmediately: true, originalRawInput: rawQuery);
                _ = BrowserDataService.Instance.RecordTypedInputAsync(rawQuery, resolved, _isInPrivate);
            };

            tabHostGrid.Children.Add(errorOverlay);
            tabHostGrid.Children.Add(ntp);
            tab.HostContainer = tabHostGrid;
            tab.ErrorOverlayElement = errorOverlay;
            tab.NewTabElement = ntp;

            TabsViewportHostGrid.Children.Add(tabHostGrid);
        }

        private Task EnsureTabWebViewInitializedAsync(BrowserTabItem tab)
        {
            if (tab == null || tab.IsClosingAnimated) return Task.CompletedTask;
            if (tab.IsWebViewInitialized && tab.WebView?.CoreWebView2 != null) return Task.CompletedTask;

            if (_tabWebViewInitTasks.TryGetValue(tab, out Task runningTask))
            {
                return runningTask;
            }

            EnsureTabViewportCreated(tab);

            if (tab.WebView == null)
            {
                bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
                bool showLiveWeb = !tab.IsNewTab && !tab.HasErrorOverlayVisible;

                // Keep Visibility.Visible at index 0 behind opaque NewTabView so WinUI 2 initializes CoreWebView2 eagerly in background
                var webView = new WebView2
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Visibility = Visibility.Visible,
                    Opacity = showLiveWeb ? 1.0 : 0.0,
                    IsHitTestVisible = showLiveWeb,
                    AllowDrop = true,
                    Background = new SolidColorBrush(isDark ? Color.FromArgb(255, 31, 31, 31) : Color.FromArgb(255, 255, 255, 255))
                };
                if (tab.HostContainer is Grid hostGrid)
                {
                    hostGrid.Children.Insert(0, webView);
                }
                tab.WebView = webView;
            }

            Task initTask = InitializeTabWebViewCoreAsync(tab);
            _tabWebViewInitTasks[tab] = initTask;
            return initTask;
        }

        private async Task InitializeTabWebViewCoreAsync(BrowserTabItem tab)
        {
            try
            {
                WebView2 wv = tab.WebView;
                if (wv == null || tab.IsClosingAnimated) return;

                await wv.EnsureCoreWebView2Async();

                if (tab.IsClosingAnimated || wv.CoreWebView2 == null) return;

                tab.IsWebViewInitialized = true;

                // RULE 1: Subscribe strictly to CoreWebView2.NavigationStarting / NavigationCompleted (MAIN FRAME ONLY).
                // Never subscribe to muxc:WebView2 wrapper events or FrameNavigationCompleted, which also fire on hidden <iframe> downloads!
                wv.CoreWebView2.NavigationStarting += (s, e) => OnTabNavigationStarting(tab, e);
                wv.CoreWebView2.NavigationCompleted += (s, e) => OnTabNavigationCompleted(tab, e);

                bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
                WebView2NativeUiHandler.ConfigureWebView2Engine(wv, wv.CoreWebView2, isDark);

                WebView2NativeUiHandler.AttachShieldHandlers(
                    wv,
                    wv.CoreWebView2,
                    () => RootBrowserGrid.RequestedTheme,
                    url => OpenUrlInNewTab(url, selectImmediately: true),
                    url => { _ = SpawnBrowserWindowAsync(_isInPrivate, url); },
                    ShowSitePermissionPrompt,
                    statusText => UpdateTabLinkStatusBar(tab, statusText));

                // Inject Klyra Autofill script for name/email/tel/address/postal_code fields
                await wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                    AutofillService.Instance.BuildDocumentCreatedScript());

                // Inject Explorer File & Folder Drag-and-Drop bridge for UWP AppContainer
                await wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                    WebViewFileDropService.BuildDocumentCreatedScript());
                WebViewFileDropService.Attach(wv, wv.CoreWebView2, ShowToast);

                wv.WebMessageReceived += (s, msgArgs) =>
                {
                    HandleWebViewAutofillMessage(msgArgs);
                };

                wv.CoreWebView2.DocumentTitleChanged += (sender, evt) =>
                {
                    var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (!tab.IsNewTab && !tab.HasErrorOverlayVisible && !string.IsNullOrWhiteSpace(sender.DocumentTitle))
                        {
                            tab.Title = sender.DocumentTitle;
                            if (tab == _activeTab) UpdateWindowCaption();
                        }
                    });
                };

                // SourceChanged ONLY fires when a real page navigation commits (never on direct file downloads!)
                wv.CoreWebView2.SourceChanged += (sender, evt) =>
                {
                    var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        string src = sender.Source;
                        if (!string.IsNullOrWhiteSpace(src) &&
                            !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                            !src.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
                            !src.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase) &&
                            !tab.IsInReadingView)
                        {
                            tab.IsNewTab = false;
                            tab.IsPopupCandidateForDownload = false;
                            tab.Url = src;
                            tab.LastCommittedUrl = src;
                            FaviconService.Instance.ApplyImmediateCacheOrReset(tab, src);
                            SetTabSurfaceMode(tab, showNewTab: false, showError: false);
                            if (tab == _activeTab) SyncToolbarFromActiveTab();
                        }
                    });
                };

                wv.CoreWebView2.HistoryChanged += (sender, evt) =>
                {
                    var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (tab == _activeTab) UpdateBackForwardButtons();
                    });
                };

                wv.CoreWebView2.FaviconChanged += (sender, evt) =>
                {
                    var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        _ = FaviconService.Instance.ResolveAndApplyFaviconAsync(tab, allowDomAndNetworkFallbacks: true);
                    });
                };

                wv.CoreWebView2.WindowCloseRequested += (sender, evt) =>
                {
                    var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (Tabs.Count(t => !t.IsClosingAnimated) > 1)
                        {
                            CloseTab(tab);
                        }
                    });
                };

                AttachCoreWebView2SharedHandlers(wv.CoreWebView2, tab);

                string target = tab.PendingNavigationUrl;
                tab.PendingNavigationUrl = null;
                if (!string.IsNullOrWhiteSpace(target) && !target.Equals("about:tabs", StringComparison.OrdinalIgnoreCase))
                {
                    NavigateTab(tab, target, updateAddressImmediately: !tab.IsPopupCandidateForDownload);
                }
            }
            catch (Exception ex)
            {
                ShowToast(L.F("Toast_WebViewInitWarn", ex.Message));
            }
            finally
            {
                _tabWebViewInitTasks.Remove(tab);
            }
        }

        private void AttachCoreWebView2SharedHandlers(CoreWebView2 coreWv, BrowserTabItem ownerTab)
        {
            if (coreWv == null) return;

            coreWv.NewWindowRequested += (sender, args) =>
            {
                Deferral deferral = args.GetDeferral();
                args.Handled = true;
                CoreWebView2WindowFeatures wf = args.WindowFeatures;
                string targetUri = args.Uri;
                bool isPopup = IsPopupWindowRequest(wf);

                _ = HandleNewWindowRequestedAsync(args, deferral, isPopup, wf, targetUri);
            };

            coreWv.DownloadStarting += (sender, args) =>
            {
                HandleWebViewDownloadStarting(ownerTab, args);
            };
        }

        private static bool IsPopupWindowRequest(CoreWebView2WindowFeatures wf)
        {
            if (wf == null) return false;
            return wf.HasSize || wf.HasPosition || !wf.ShouldDisplayToolbar || !wf.ShouldDisplayMenuBar;
        }

        private async Task HandleNewWindowRequestedAsync(
            CoreWebView2NewWindowRequestedEventArgs args,
            Deferral deferral,
            bool isPopup,
            CoreWebView2WindowFeatures wf,
            string targetUri)
        {
            try
            {
                if (isPopup)
                {
                    CoreWebView2 popupCore = await CreateAndShowPopupWindowAsync(wf, targetUri);
                    if (popupCore != null)
                    {
                        args.NewWindow = popupCore;
                    }
                }
                else
                {
                    // Normal target="_blank" link -> create tab sharing CoreWebView2Environment and assign args.NewWindow
                    BrowserTabItem newTab = CreateNewTab(
                        initialUrl: targetUri,
                        selectImmediately: true,
                        isPopupCandidate: true,
                        forceInitWebView: true,
                        skipInitialNavigate: true);

                    await EnsureTabWebViewInitializedAsync(newTab);

                    if (newTab.WebView?.CoreWebView2 != null)
                    {
                        args.NewWindow = newTab.WebView.CoreWebView2;
                    }
                }
            }
            catch
            {
                if (!string.IsNullOrWhiteSpace(targetUri))
                {
                    OpenUrlInNewTab(targetUri, selectImmediately: true);
                }
            }
            finally
            {
                try { deferral.Complete(); } catch { }
            }
        }

        private async Task<CoreWebView2> CreateAndShowPopupWindowAsync(CoreWebView2WindowFeatures wf, string initialUriHint)
        {
            double hostW = PopupWindowsHostCanvas.ActualWidth > 0
                ? PopupWindowsHostCanvas.ActualWidth
                : Math.Max(600, Window.Current.Bounds.Width);
            double hostH = PopupWindowsHostCanvas.ActualHeight > 0
                ? PopupWindowsHostCanvas.ActualHeight
                : Math.Max(480, Window.Current.Bounds.Height - 40);

            double requestedW = (wf != null && wf.HasSize && wf.Width > 0) ? wf.Width : 520.0;
            double requestedH = (wf != null && wf.HasSize && wf.Height > 0) ? (wf.Height + 60.0) : 640.0;

            double popupW = Math.Max(340.0, Math.Min(hostW - 24.0, requestedW));
            double popupH = Math.Max(280.0, Math.Min(hostH - 24.0, requestedH));

            int cascade = _openPopupWindows.Count % 6;
            double left = Math.Max(12.0, ((hostW - popupW) / 2.0) + (cascade * 22.0));
            double top = Math.Max(12.0, ((hostH - popupH) / 2.0) + (cascade * 22.0));

            if (wf != null && wf.HasPosition)
            {
                left = Math.Max(8.0, Math.Min(hostW - popupW - 8.0, wf.Left));
                top = Math.Max(8.0, Math.Min(hostH - popupH - 8.0, wf.Top));
            }

            var popup = new BrowserPopupWindow
            {
                Width = popupW,
                Height = popupH
            };

            Canvas.SetLeft(popup, left);
            Canvas.SetTop(popup, top);
            Canvas.SetZIndex(popup, ++_popupZCounter);

            popup.BringToFrontRequested += (s, e) =>
            {
                Canvas.SetZIndex(popup, ++_popupZCounter);
            };

            popup.PromoteToTabRequested += (s, url) =>
            {
                OpenUrlInNewTab(url, selectImmediately: true);
            };

            popup.CloseRequested += (s, e) =>
            {
                ClosePopupWindow(popup);
            };

            _openPopupWindows.Add(popup);
            PopupWindowsHostCanvas.Visibility = Visibility.Visible;
            PopupWindowsHostCanvas.Children.Add(popup);

            bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
            CoreWebView2 popupCore = await popup.InitializePopupCoreWebView2Async(
                isDark,
                initialUriHint,
                HandleWebViewAutofillMessage,
                url => OpenUrlInNewTab(url, selectImmediately: true),
                url => { _ = SpawnBrowserWindowAsync(_isInPrivate, url); },
                ShowSitePermissionPrompt);

            if (popupCore != null)
            {
                AttachCoreWebView2SharedHandlers(popupCore, ownerTab: null);
            }

            return popupCore;
        }

        private void ClosePopupWindow(BrowserPopupWindow popup)
        {
            if (popup == null) return;
            _openPopupWindows.Remove(popup);
            PopupWindowsHostCanvas.Children.Remove(popup);
            if (_openPopupWindows.Count == 0)
            {
                PopupWindowsHostCanvas.Visibility = Visibility.Collapsed;
            }
            popup.DestroyPopup();
        }

        // =====================================================================
        // EDGE LEGACY DOWNLOAD FLOW (e.Handled = true + Bottom Bar + Keep URL)
        // =====================================================================
        private static bool IsPotentiallyDangerousFile(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            try
            {
                string ext = Path.GetExtension(fileName);
                return !string.IsNullOrEmpty(ext) && _potentiallyDangerousExtensions.Contains(ext);
            }
            catch
            {
                return false;
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "download.bin";
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            return string.IsNullOrWhiteSpace(name) ? "download.bin" : name.Trim();
        }

        private static string FormatDownloadInterruptReason(CoreWebView2DownloadInterruptReason reason)
        {
            switch (reason)
            {
                case CoreWebView2DownloadInterruptReason.FileAccessDenied:
                    return L.T("Dl_Err_AccessDenied");
                case CoreWebView2DownloadInterruptReason.FileNoSpace:
                    return L.T("Dl_Err_NoSpace");
                case CoreWebView2DownloadInterruptReason.FileNameTooLong:
                    return L.T("Dl_Err_NameTooLong");
                case CoreWebView2DownloadInterruptReason.FileTooLarge:
                    return L.T("Dl_Err_TooLarge");
                case CoreWebView2DownloadInterruptReason.FileMalicious:
                case CoreWebView2DownloadInterruptReason.FileBlockedByPolicy:
                case CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed:
                    return L.T("Dl_Err_Blocked");
                case CoreWebView2DownloadInterruptReason.NetworkFailed:
                    return L.T("Dl_Err_NetFailed");
                case CoreWebView2DownloadInterruptReason.NetworkTimeout:
                    return L.T("Dl_Err_NetTimeout");
                case CoreWebView2DownloadInterruptReason.NetworkDisconnected:
                    return L.T("Dl_Err_NetDisconnected");
                case CoreWebView2DownloadInterruptReason.NetworkServerDown:
                    return L.T("Dl_Err_ServerDown");
                case CoreWebView2DownloadInterruptReason.ServerNoRange:
                case CoreWebView2DownloadInterruptReason.ServerBadContent:
                case CoreWebView2DownloadInterruptReason.ServerFailed:
                    return L.T("Dl_Err_ServerError");
                case CoreWebView2DownloadInterruptReason.ServerUnauthorized:
                case CoreWebView2DownloadInterruptReason.ServerForbidden:
                    return L.T("Dl_Err_ServerForbidden");
                default:
                    return reason.ToString();
            }
        }

        private void HandleWebViewDownloadStarting(BrowserTabItem sourceTab, CoreWebView2DownloadStartingEventArgs args)
        {
            // 1. Capture deferral & suppress WebView2's intrusive Chromium top-right download popup
            Deferral deferral = args.GetDeferral();
            args.Handled = true;

            CoreWebView2DownloadOperation op = args.DownloadOperation;
            DateTime nowUtc = DateTime.UtcNow;
            string dlHost = Uri.TryCreate(op.Uri, UriKind.Absolute, out Uri parsedDlUri) ? parsedDlUri.Host : null;

            _lastAnyDownloadStartedUtc = nowUtc;
            if (!string.IsNullOrWhiteSpace(dlHost))
            {
                _lastAnyDownloadHost = dlHost;
            }

            BrowserTabItem effectiveTab = sourceTab ?? _activeTab;
            if (effectiveTab != null)
            {
                effectiveTab.LastDownloadStartedUtc = nowUtc;
                if (!string.IsNullOrWhiteSpace(dlHost))
                {
                    effectiveTab.LastDownloadHost = dlHost;
                }
            }

            string rawInitialPath = args.ResultFilePath;
            string extractedName = !string.IsNullOrWhiteSpace(rawInitialPath)
                ? Path.GetFileName(rawInitialPath)
                : (Uri.TryCreate(op.Uri, UriKind.Absolute, out Uri dlUri) ? Path.GetFileName(dlUri.LocalPath) : "download.bin");
            string fileName = DownloadsStorageHelper.SanitizeDownloadFileName(extractedName);

            // Stage download stream inside sandbox-owned TempState using an exclusive .tmp filename
            string tempFileName = $"{Guid.NewGuid():N}.tmp";
            string initialStagingPath = Path.Combine(
                ApplicationData.Current.TemporaryFolder.Path,
                tempFileName);
            try
            {
                args.ResultFilePath = initialStagingPath;
            }
            catch
            {
                initialStagingPath = rawInitialPath;
                tempFileName = !string.IsNullOrWhiteSpace(rawInitialPath) ? Path.GetFileName(rawInitialPath) : tempFileName;
            }

            string displayDownloadsPath = Path.Combine(
                DownloadsStorageHelper.GetSystemDownloadsPath() ?? ApplicationData.Current.TemporaryFolder.Path,
                fileName);

            ulong total = op.TotalBytesToReceive > 0 ? (ulong)op.TotalBytesToReceive : 0UL;

            var record = new DownloadRecord
            {
                FileName = fileName,
                Url = op.Uri,
                FilePath = displayDownloadsPath,
                TempStagingPath = initialStagingPath,
                TempStagingFileName = tempFileName,
                IsPotentiallyDangerous = IsPotentiallyDangerousFile(fileName),
                BytesReceived = (ulong)Math.Max(0, op.BytesReceived),
                TotalBytes = total,
                State = DownloadStateKind.AwaitingDecision,
                IsUserAccepted = false,
                CoreDownloadCompleted = (op.State == CoreWebView2DownloadState.Completed),
                LiveOperation = op,
                StartDeferral = deferral,
                StartedAtUtc = DateTimeOffset.UtcNow
            };

            if (effectiveTab != null)
            {
                effectiveTab.ActiveTabDownload = record;
            }

            bool deferralCompleted = false;
            void CompleteDeferralSafe(bool cancel)
            {
                if (deferralCompleted) return;
                deferralCompleted = true;
                try
                {
                    if (!cancel && !string.IsNullOrWhiteSpace(record.TempStagingPath))
                    {
                        try { args.ResultFilePath = record.TempStagingPath; } catch { }
                    }
                    args.Cancel = cancel;
                    deferral.Complete();
                }
                catch { }
            }

            // Subscribe to BytesReceivedChanged & StateChanged BEFORE deferral can ever be completed!
            op.BytesReceivedChanged += (s, evt) =>
            {
                long recvSnap = 0;
                long totalSnap = 0;
                bool completedSnap = false;
                try
                {
                    recvSnap = s.BytesReceived;
                    totalSnap = s.TotalBytesToReceive;
                    completedSnap = (s.State == CoreWebView2DownloadState.Completed);
                }
                catch { }

                var ignoredProgress = Dispatcher.RunAsync(CoreDispatcherPriority.Low, async () =>
                {
                    if (record.State == DownloadStateKind.Cancelled || record.State == DownloadStateKind.Completed)
                    {
                        return;
                    }

                    record.BytesReceived = (ulong)Math.Max(0, recvSnap);
                    if (totalSnap > 0)
                    {
                        record.TotalBytes = (ulong)totalSnap;
                    }

                    if (completedSnap)
                    {
                        record.CoreDownloadCompleted = true;
                    }

                    if (_activeBarDownload == record)
                    {
                        RefreshBottomDownloadBarVisuals();
                    }

                    if (record.IsUserAccepted && completedSnap)
                    {
                        await FinalizeDownloadRecordAsync(record);
                    }
                });
            };

            op.StateChanged += (s, evt) =>
            {
                CoreWebView2DownloadState stateSnap = CoreWebView2DownloadState.InProgress;
                CoreWebView2DownloadInterruptReason reasonSnap = CoreWebView2DownloadInterruptReason.None;
                bool canResumeSnap = false;
                long recvSnap = 0;
                long totalSnap = 0;
                string resultPathSnap = null;

                try
                {
                    stateSnap = s.State;
                    recvSnap = s.BytesReceived;
                    totalSnap = s.TotalBytesToReceive;
                    resultPathSnap = s.ResultFilePath;
                    if (stateSnap == CoreWebView2DownloadState.Interrupted)
                    {
                        reasonSnap = s.InterruptReason;
                        canResumeSnap = s.CanResume;
                    }
                }
                catch { }

                var ignoredState = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    switch (stateSnap)
                    {
                        case CoreWebView2DownloadState.Completed:
                            record.CoreDownloadCompleted = true;
                            if (totalSnap > 0)
                            {
                                record.TotalBytes = (ulong)totalSnap;
                            }
                            if (recvSnap > 0)
                            {
                                record.BytesReceived = (ulong)recvSnap;
                            }
                            else if (record.TotalBytes > 0)
                            {
                                record.BytesReceived = record.TotalBytes;
                            }

                            if (!string.IsNullOrWhiteSpace(resultPathSnap))
                            {
                                record.TempStagingPath = resultPathSnap;
                                record.TempStagingFileName = Path.GetFileName(resultPathSnap);
                            }

                            if (record.State == DownloadStateKind.Cancelled)
                            {
                                await DownloadsStorageHelper.DeleteTempStagingQuietlyAsync(
                                    record.TempStagingPath,
                                    record.TempStagingFileName);
                                return;
                            }

                            // Only move from TempState to Downloads once the user has clicked Salvar / Executar / Salvar como!
                            // If still awaiting decision, CoreDownloadCompleted=true ensures instant completion the moment they click.
                            if (record.IsUserAccepted)
                            {
                                await FinalizeDownloadRecordAsync(record);
                            }
                            return;

                        case CoreWebView2DownloadState.Interrupted:
                            if (reasonSnap == CoreWebView2DownloadInterruptReason.UserCanceled ||
                                record.State == DownloadStateKind.Cancelled)
                            {
                                record.State = DownloadStateKind.Cancelled;
                                record.LiveOperation = null;
                                record.CanResume = false;
                                await DownloadsStorageHelper.DeleteTempStagingQuietlyAsync(
                                    record.TempStagingPath,
                                    record.TempStagingFileName);
                            }
                            else
                            {
                                record.InterruptReasonText = FormatDownloadInterruptReason(reasonSnap);
                                record.CanResume = canResumeSnap;
                                record.LiveOperation = canResumeSnap ? s : null;
                                record.State = DownloadStateKind.Interrupted;
                            }

                            if (_activeBarDownload == record)
                            {
                                RefreshBottomDownloadBarVisuals();
                            }

                            if (!_isInPrivate)
                            {
                                await BrowserDataService.Instance.SaveDownloadsAsync();
                            }
                            break;
                    }
                });
            };

            record.AcceptDeferredAction = () => CompleteDeferralSafe(cancel: false);
            record.SaveAsDeferredAction = (_) => CompleteDeferralSafe(cancel: false);
            record.CancelDeferredAction = () => CompleteDeferralSafe(cancel: true);

            var ignoredUi = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                // 2. Restore previous committed page & URL on the tab (never show download URL or error overlay!)
                if (sourceTab != null)
                {
                    sourceTab.IsLoading = false;

                    if (sourceTab.IsPopupCandidateForDownload &&
                        string.IsNullOrWhiteSpace(sourceTab.LastCommittedUrl) &&
                        Tabs.Count(t => !t.IsClosingAnimated) > 1)
                    {
                        // Popup tab was spawned solely to trigger a file download -> close it silently
                        CloseTabImmediate(sourceTab);
                    }
                    else if (!string.IsNullOrWhiteSpace(sourceTab.LastCommittedUrl))
                    {
                        sourceTab.Url = sourceTab.LastCommittedUrl;
                        string liveTitle = sourceTab.WebView?.CoreWebView2?.DocumentTitle;
                        if (!string.IsNullOrWhiteSpace(liveTitle))
                        {
                            sourceTab.Title = liveTitle;
                        }
                        if (!sourceTab.IsInReadingView)
                        {
                            SetTabSurfaceMode(sourceTab, showNewTab: false, showError: false);
                        }
                        if (sourceTab == _activeTab)
                        {
                            SyncToolbarFromActiveTab();
                            UpdateWindowCaption();
                        }
                    }
                    else
                    {
                        // Download URL was entered directly into a blank New Tab -> keep New Tab surface clean
                        sourceTab.Url = "about:tabs";
                        sourceTab.Title = _isInPrivate ? "InPrivate" : L.T("Tab_NewTab");
                        SetTabSurfaceMode(sourceTab, showNewTab: true, showError: false);
                        if (sourceTab == _activeTab)
                        {
                            SyncToolbarFromActiveTab();
                            UpdateWindowCaption();
                        }
                    }
                }

                ShowDownloadInBottomBar(record);
                await BrowserDataService.Instance.AddDownloadRecordAsync(record, _isInPrivate);
            });
        }

        private static bool IsOperationAlreadyCompleted(DownloadRecord record)
        {
            if (record == null) return false;
            if (record.CoreDownloadCompleted) return true;

            try
            {
                CoreWebView2DownloadOperation op = record.LiveOperation;
                if (op != null && op.State == CoreWebView2DownloadState.Completed)
                {
                    record.CoreDownloadCompleted = true;
                    if (!string.IsNullOrWhiteSpace(op.ResultFilePath))
                    {
                        record.TempStagingPath = op.ResultFilePath;
                        record.TempStagingFileName = Path.GetFileName(op.ResultFilePath);
                    }
                    if (op.TotalBytesToReceive > 0)
                    {
                        record.TotalBytes = (ulong)op.TotalBytesToReceive;
                    }
                    if (op.BytesReceived > 0)
                    {
                        record.BytesReceived = (ulong)op.BytesReceived;
                    }
                    return true;
                }
            }
            catch { }

            return false;
        }

        private async Task FinalizeDownloadRecordAsync(DownloadRecord record)
        {
            if (record == null || record.State == DownloadStateKind.Cancelled) return;
            if (!record.TryBeginFinalization()) return;

            try
            {
                StorageFile finalFile = await DownloadsStorageHelper.FinalizeTempDownloadAsync(
                    record.Id,
                    record.FileName,
                    record.TempStagingPath,
                    record.TempStagingFileName,
                    record.PickedStorageFile);

                if (finalFile != null)
                {
                    record.PickedStorageFile = finalFile;
                    record.FileName = finalFile.Name;
                    if (!string.IsNullOrWhiteSpace(finalFile.Path))
                    {
                        record.FilePath = finalFile.Path;
                    }
                }

                if (record.TotalBytes > 0 && record.BytesReceived < record.TotalBytes)
                {
                    record.BytesReceived = record.TotalBytes;
                }

                record.TempStagingPath = null;
                record.TempStagingFileName = null;
                record.InterruptReasonText = null;
                record.CanResume = false;
                record.LiveOperation = null;
                record.State = DownloadStateKind.Completed;

                if (_activeBarDownload == record)
                {
                    RefreshBottomDownloadBarVisuals();
                }

                if (!_isInPrivate)
                {
                    await BrowserDataService.Instance.SaveDownloadsAsync();
                }

                if (record.AutoRunWhenCompleted)
                {
                    await TryLaunchDownloadedFileAsync(record);
                }
            }
            catch (Exception ex)
            {
                // Never swallow finalization errors silently at 100%: surface status clearly in UI & Hub
                record.ResetFinalizationFlag();
                record.InterruptReasonText = ex.Message;
                record.CanResume = false;
                record.State = DownloadStateKind.Interrupted;

                if (_activeBarDownload == record)
                {
                    RefreshBottomDownloadBarVisuals();
                }

                if (!_isInPrivate)
                {
                    try { await BrowserDataService.Instance.SaveDownloadsAsync(); } catch { }
                }
            }
        }

        private void ShowDownloadInBottomBar(DownloadRecord record)
        {
            _activeBarDownload = record;
            EdgeDownloadBarBorder.Visibility = Visibility.Visible;
            RefreshBottomDownloadBarVisuals();
        }

        private void RefreshBottomDownloadBarVisuals()
        {
            if (_activeBarDownload == null)
            {
                EdgeDownloadBarBorder.Visibility = Visibility.Collapsed;
                return;
            }

            DownloadRecord d = _activeBarDownload;

            if (d.State == DownloadStateKind.AwaitingDecision)
            {
                if (d.IsPotentiallyDangerous)
                {
                    DownloadBarLeadIcon.Glyph = "\uE7BA";
                    DownloadBarLeadIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 216, 59, 1));
                    DownloadBarPromptText.Text = L.F("Dl_AskDangerous", d.FileName);
                }
                else
                {
                    DownloadBarLeadIcon.Glyph = "\uE896";
                    DownloadBarLeadIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
                    string sizePart = d.TotalBytes > 0 ? $" ({UrlHelper.FormatBytes(d.TotalBytes)})" : string.Empty;
                    DownloadBarPromptText.Text = L.F("Dl_AskNormal", d.FileName, sizePart, d.Domain);
                }

                DownloadBarProgress.Visibility = Visibility.Collapsed;
                DownloadDecisionButtonsPanel.Visibility = Visibility.Visible;
                DownloadProgressButtonsPanel.Visibility = Visibility.Collapsed;
            }
            else if (d.State == DownloadStateKind.InProgress)
            {
                DownloadBarLeadIcon.Glyph = "\uE896";
                DownloadBarLeadIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));

                DownloadBarPromptText.Text = d.TotalBytes > 0
                    ? L.F("Dl_ProgressKnown", d.FileName, d.ProgressValue, UrlHelper.FormatBytes(d.BytesReceived), UrlHelper.FormatBytes(d.TotalBytes))
                    : L.F("Dl_ProgressUnknown", d.FileName, UrlHelper.FormatBytes(d.BytesReceived));

                DownloadBarProgress.Visibility = Visibility.Visible;
                DownloadBarProgress.IsIndeterminate = d.IsIndeterminate;
                DownloadBarProgress.Value = d.ProgressValue;

                DownloadDecisionButtonsPanel.Visibility = Visibility.Collapsed;
                DownloadProgressButtonsPanel.Visibility = Visibility.Visible;
                DownloadRetryButton.Visibility = Visibility.Collapsed;
                DownloadOpenFileButton.Visibility = Visibility.Collapsed;
                DownloadOpenFolderButton.Visibility = Visibility.Collapsed;
                DownloadAbortActiveButton.Visibility = Visibility.Visible;
            }
            else if (d.State == DownloadStateKind.Completed)
            {
                DownloadBarLeadIcon.Glyph = "\uE73E";
                DownloadBarLeadIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 16, 124, 16));
                DownloadBarPromptText.Text = L.F("Dl_Completed", d.FileName);
                DownloadBarProgress.Visibility = Visibility.Collapsed;
                DownloadDecisionButtonsPanel.Visibility = Visibility.Collapsed;
                DownloadProgressButtonsPanel.Visibility = Visibility.Visible;
                DownloadRetryButton.Visibility = Visibility.Collapsed;
                DownloadOpenFileButton.Visibility = Visibility.Visible;
                DownloadOpenFolderButton.Visibility = Visibility.Visible;
                DownloadAbortActiveButton.Visibility = Visibility.Collapsed;
            }
            else if (d.State == DownloadStateKind.Cancelled)
            {
                EdgeDownloadBarBorder.Visibility = Visibility.Collapsed;
                _activeBarDownload = null;
            }
            else
            {
                DownloadBarLeadIcon.Glyph = "\uE7BA";
                DownloadBarLeadIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 216, 59, 1));
                string reasonSuffix = !string.IsNullOrWhiteSpace(d.InterruptReasonText)
                    ? $": {d.InterruptReasonText}."
                    : ".";
                DownloadBarPromptText.Text = L.F("Dl_Interrupted", d.FileName, reasonSuffix);
                DownloadBarProgress.Visibility = Visibility.Collapsed;
                DownloadDecisionButtonsPanel.Visibility = Visibility.Collapsed;
                DownloadProgressButtonsPanel.Visibility = Visibility.Visible;
                DownloadRetryButton.Content = d.CanResume ? L.T("Dl_Resume") : L.T("Dl_Retry");
                DownloadRetryButton.Visibility = Visibility.Visible;
                DownloadOpenFileButton.Visibility = Visibility.Collapsed;
                DownloadOpenFolderButton.Visibility = Visibility.Collapsed;
                DownloadAbortActiveButton.Visibility = Visibility.Visible;
            }
        }

        private async Task AcceptDownloadAsync(DownloadRecord record, bool autoRun)
        {
            if (record == null || !record.IsAwaitingDecision) return;

            try
            {
                record.ConfirmStart(autoRun);
                if (_activeBarDownload == record)
                {
                    RefreshBottomDownloadBarVisuals();
                }

                // Scenario B (CRITICAL): small/fast files may already be Completed in TempState before user clicked Salvar/Executar!
                if (IsOperationAlreadyCompleted(record))
                {
                    await FinalizeDownloadRecordAsync(record);
                    return;
                }

                // Re-check 60ms after completing deferral in case Chromium transitioned state on the next message-pump tick
                await Task.Delay(60);
                if (IsOperationAlreadyCompleted(record))
                {
                    await FinalizeDownloadRecordAsync(record);
                }
            }
            catch (Exception ex)
            {
                record.InterruptReasonText = ex.Message;
                record.State = DownloadStateKind.Interrupted;
                if (_activeBarDownload == record)
                {
                    RefreshBottomDownloadBarVisuals();
                }
            }
        }

        private async void DownloadRunButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBarDownload != null && _activeBarDownload.IsAwaitingDecision)
            {
                await AcceptDownloadAsync(_activeBarDownload, autoRun: true);
            }
        }

        private async void DownloadSaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBarDownload != null && _activeBarDownload.IsAwaitingDecision)
            {
                await AcceptDownloadAsync(_activeBarDownload, autoRun: false);
            }
        }

        private async void DownloadSaveAsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBarDownload != null && _activeBarDownload.IsAwaitingDecision)
            {
                await PromptSaveAsForDownloadAsync(_activeBarDownload);
            }
        }

        private void DownloadRetryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBarDownload == null) return;
            _activeBarDownload.ResetFinalizationFlag();
            if (_activeBarDownload.TryResume())
            {
                RefreshBottomDownloadBarVisuals();
            }
            else if (!string.IsNullOrWhiteSpace(_activeBarDownload.Url))
            {
                string retryUrl = _activeBarDownload.Url;
                EdgeDownloadBarBorder.Visibility = Visibility.Collapsed;
                _activeBarDownload = null;
                NavigateActiveTab(retryUrl);
            }
        }

        private async Task PromptSaveAsForDownloadAsync(DownloadRecord record)
        {
            if (record == null || !record.IsAwaitingDecision) return;

            try
            {
                string safeName = DownloadsStorageHelper.SanitizeDownloadFileName(record.FileName);
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = Path.GetFileNameWithoutExtension(safeName)
                };

                string ext = Path.GetExtension(safeName);
                if (string.IsNullOrWhiteSpace(ext) || !ext.StartsWith("."))
                {
                    ext = ".bin";
                }

                picker.FileTypeChoices.Add(L.F("Dl_FileTypeChoice", ext), new List<string> { ext });

                StorageFile pickedFile = await picker.PickSaveFileAsync();
                if (pickedFile == null) return;

                string targetPath = !string.IsNullOrWhiteSpace(pickedFile.Path) ? pickedFile.Path : pickedFile.Name;
                record.ConfirmSaveAs(targetPath, pickedFile);

                if (_activeBarDownload == record)
                {
                    RefreshBottomDownloadBarVisuals();
                }

                // Scenario B (CRITICAL): if download finished in TempState while FileSavePicker was open, finalize immediately!
                if (IsOperationAlreadyCompleted(record))
                {
                    await FinalizeDownloadRecordAsync(record);
                    return;
                }

                await Task.Delay(60);
                if (IsOperationAlreadyCompleted(record))
                {
                    await FinalizeDownloadRecordAsync(record);
                }
            }
            catch (Exception ex)
            {
                ShowToast(L.F("Toast_CannotpickDest", ex.Message));
            }
        }

        private async Task CancelDownloadRecordAsync(DownloadRecord record)
        {
            if (record == null) return;
            string stagedPath = record.TempStagingPath;
            string stagedName = record.TempStagingFileName;
            record.CancelDownload();
            if (_activeBarDownload == record)
            {
                RefreshBottomDownloadBarVisuals();
            }
            await DownloadsStorageHelper.DeleteTempStagingQuietlyAsync(stagedPath, stagedName);
            if (!_isInPrivate)
            {
                try { await BrowserDataService.Instance.SaveDownloadsAsync(); } catch { }
            }
        }

        private async void DownloadCancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBarDownload != null)
            {
                await CancelDownloadRecordAsync(_activeBarDownload);
            }
        }

        private async void DownloadOpenFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeBarDownload != null)
            {
                await TryLaunchDownloadedFileAsync(_activeBarDownload);
            }
        }

        private async void DownloadOpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            await OpenContainingDownloadsFolderAsync(_activeBarDownload);
        }

        private async Task OpenContainingDownloadsFolderAsync(DownloadRecord record)
        {
            bool opened = await DownloadsStorageHelper.OpenDownloadsFolderInExplorerAsync(record);
            if (!opened)
            {
                OpenHubSection(HubSectionKind.Downloads);
                ShowToast(L.T("Toast_SelectDownloadsFolder"));
            }
        }

        private void DownloadViewAllButton_Click(object sender, RoutedEventArgs e)
        {
            OpenHubSection(HubSectionKind.Downloads);
        }

        private void DismissDownloadBar_Click(object sender, RoutedEventArgs e)
        {
            EdgeDownloadBarBorder.Visibility = Visibility.Collapsed;
        }

        private async Task TryLaunchDownloadedFileAsync(DownloadRecord record)
        {
            if (record == null) return;

            try
            {
                StorageFile file = await DownloadsStorageHelper.TryResolveDownloadedFileAsync(record);
                if (file != null)
                {
                    bool launched = await Launcher.LaunchFileAsync(file);
                    if (launched) return;
                }
            }
            catch { }

            // UWP blocks direct launching of Win32 executables (.exe/.msi) -> open Downloads folder directly with file selected
            await OpenContainingDownloadsFolderAsync(record);
            ShowToast(L.F("Toast_SavedInDownloadsRun", record.FileName));
        }

        // =====================================================================
        // SITE PERMISSION BAR & LINK HOVER STATUS BAR
        // =====================================================================
        private void ShowSitePermissionPrompt(PendingSitePermissionRequest req)
        {
            if (req == null) return;

            // Safely deny any previous unanswered permission prompt so Deferral never leaks
            _activePermissionRequest?.DenyAction?.Invoke();

            _activePermissionRequest = req;
            PermissionPromptIcon.Glyph = string.IsNullOrWhiteSpace(req.IconGlyph) ? "\uE72E" : req.IconGlyph;
            PermissionPromptText.Text = req.PromptMessage;
            EdgePermissionPromptBorder.Visibility = Visibility.Visible;
        }

        private void AllowSitePermission_Click(object sender, RoutedEventArgs e)
        {
            EdgePermissionPromptBorder.Visibility = Visibility.Collapsed;
            var req = _activePermissionRequest;
            _activePermissionRequest = null;
            req?.AllowAction?.Invoke();
        }

        private void DenySitePermission_Click(object sender, RoutedEventArgs e)
        {
            EdgePermissionPromptBorder.Visibility = Visibility.Collapsed;
            var req = _activePermissionRequest;
            _activePermissionRequest = null;
            req?.DenyAction?.Invoke();
        }

        private void UpdateTabLinkStatusBar(BrowserTabItem tab, string statusText)
        {
            if (tab == null) return;
            tab.StatusBarText = statusText ?? string.Empty;
            if (tab == _activeTab)
            {
                SyncLinkStatusBarFromActiveTab();
            }
        }

        private void SyncLinkStatusBarFromActiveTab()
        {
            string text = (_activeTab != null && !_activeTab.IsNewTab && !_activeTab.HasErrorOverlayVisible)
                ? _activeTab.StatusBarText
                : null;

            if (string.IsNullOrWhiteSpace(text))
            {
                EdgeLinkStatusBarBorder.Visibility = Visibility.Collapsed;
                EdgeLinkStatusBarText.Text = string.Empty;
            }
            else
            {
                EdgeLinkStatusBarText.Text = text;
                EdgeLinkStatusBarBorder.Visibility = Visibility.Visible;
            }
        }

        private static void SetTabSurfaceMode(BrowserTabItem tab, bool showNewTab, bool showError)
        {
            if (tab == null) return;
            tab.IsNewTab = showNewTab;
            tab.HasErrorOverlayVisible = showError;

            if (tab.NewTabElement != null)
            {
                tab.NewTabElement.Visibility = showNewTab ? Visibility.Visible : Visibility.Collapsed;
                tab.NewTabElement.IsHitTestVisible = showNewTab;
            }
            if (tab.ErrorOverlayElement != null)
            {
                tab.ErrorOverlayElement.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
                tab.ErrorOverlayElement.IsHitTestVisible = showError;
            }
            if (tab.WebView != null)
            {
                bool showLiveWeb = !showNewTab && !showError;
                tab.WebView.Visibility = Visibility.Visible;
                tab.WebView.Opacity = showLiveWeb ? 1.0 : 0.0;
                tab.WebView.IsHitTestVisible = showLiveWeb;
                tab.WebView.AllowDrop = showLiveWeb;
            }
        }

        // =====================================================================
        // NAVIGATION STARTING & COMPLETED (MAIN-FRAME ONLY + 3-LAYER DOWNLOAD GUARD)
        // =====================================================================
        private static bool HasValidLoadedWebPage(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            return (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
                   !url.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDifferentUrlFromLoadedSource(string liveSourceUrl, string failedUri)
        {
            if (string.IsNullOrWhiteSpace(liveSourceUrl) || string.IsNullOrWhiteSpace(failedUri)) return false;
            return !string.Equals(liveSourceUrl.TrimEnd('/'), failedUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDownloadHostOrBinaryExtension(string candidateUri, string recentDownloadHost)
        {
            if (string.IsNullOrWhiteSpace(candidateUri)) return false;

            if (Uri.TryCreate(candidateUri, UriKind.Absolute, out Uri parsed))
            {
                string host = parsed.Host ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(recentDownloadHost) &&
                    string.Equals(host, recentDownloadHost, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                for (int i = 0; i < _knownDownloadCdnHostFragments.Length; i++)
                {
                    if (host.IndexOf(_knownDownloadCdnHostFragments[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }

                try
                {
                    string ext = Path.GetExtension(parsed.LocalPath);
                    if (!string.IsNullOrEmpty(ext) && _downloadFileExtensions.Contains(ext))
                    {
                        return true;
                    }
                }
                catch { }
            }

            return false;
        }

        private bool ShouldIgnoreFailedNavigation(
            BrowserTabItem tab,
            string failedUri,
            CoreWebView2WebErrorStatus status)
        {
            // Condition 1: Non-error / browser-initiated abort status codes
            if (status == CoreWebView2WebErrorStatus.ConnectionAborted ||
                status == CoreWebView2WebErrorStatus.OperationCanceled ||
                status == CoreWebView2WebErrorStatus.Unknown ||
                status == CoreWebView2WebErrorStatus.ValidAuthenticationCredentialsRequired)
            {
                return true;
            }

            DateTime nowUtc = DateTime.UtcNow;

            // Condition 2: A download started on this tab (or globally) within the last 5 seconds
            if ((nowUtc - tab.LastDownloadStartedUtc) < TimeSpan.FromSeconds(5.0) ||
                (nowUtc - _lastAnyDownloadStartedUtc) < TimeSpan.FromSeconds(5.0))
            {
                return true;
            }

            // Condition 3: Pending or recently-initiated download operation in the bottom bar / tab
            if (tab.ActiveTabDownload != null &&
                (tab.ActiveTabDownload.IsAwaitingDecision ||
                 (DateTimeOffset.UtcNow - tab.ActiveTabDownload.StartedAtUtc).TotalSeconds < 6.0))
            {
                return true;
            }

            if (_activeBarDownload != null &&
                (_activeBarDownload.IsAwaitingDecision ||
                 (DateTimeOffset.UtcNow - _activeBarDownload.StartedAtUtc).TotalSeconds < 6.0))
            {
                return true;
            }

            // Condition 4: Failed URI is a download CDN/host or binary file extension while CoreWebView2.Source is already a valid loaded page
            string liveSource = null;
            try { liveSource = tab.WebView?.CoreWebView2?.Source; } catch { }
            if (string.IsNullOrWhiteSpace(liveSource))
            {
                liveSource = tab.LastCommittedUrl;
            }

            if (HasValidLoadedWebPage(liveSource) &&
                IsDifferentUrlFromLoadedSource(liveSource, failedUri) &&
                IsDownloadHostOrBinaryExtension(failedUri, tab.LastDownloadHost ?? _lastAnyDownloadHost))
            {
                return true;
            }

            return false;
        }

        private void RestoreTabLiveLoadedPage(BrowserTabItem tab)
        {
            if (tab == null || tab.IsInReadingView) return;

            string liveSource = null;
            try { liveSource = tab.WebView?.CoreWebView2?.Source; } catch { }

            string restoredUrl = HasValidLoadedWebPage(liveSource) ? liveSource : tab.LastCommittedUrl;
            if (HasValidLoadedWebPage(restoredUrl))
            {
                tab.Url = restoredUrl;
                tab.LastCommittedUrl = restoredUrl;
                string liveDocTitle = null;
                try { liveDocTitle = tab.WebView?.CoreWebView2?.DocumentTitle; } catch { }
                if (!string.IsNullOrWhiteSpace(liveDocTitle))
                {
                    tab.Title = liveDocTitle;
                }
                SetTabSurfaceMode(tab, showNewTab: false, showError: false);
            }
        }

        private void OnTabNavigationStarting(BrowserTabItem tab, CoreWebView2NavigationStartingEventArgs e)
        {
            ulong navId = e.NavigationId;
            string navUri = e.Uri;

            if (!string.IsNullOrEmpty(navUri) &&
                (navUri.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                 navUri.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase)))
            {
                e.Cancel = true;
                var ignoredBlock = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    NavigateTab(tab, navUri, updateAddressImmediately: true, originalRawInput: navUri);
                });
                return;
            }

            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (string.IsNullOrEmpty(navUri) || navUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    return;

                tab.LatestMainFrameNavigationId = navId;
                if (tab.PendingNavigations.Count > 64)
                {
                    tab.PendingNavigations.Clear();
                }
                tab.PendingNavigations[navId] = navUri;

                tab.IsLoading = true;
                if (e.IsUserInitiated || string.IsNullOrWhiteSpace(tab.LastAttemptedUrl) || !tab.IsPopupCandidateForDownload)
                {
                    tab.LastAttemptedUrl = navUri;
                }

                if (tab.HasErrorOverlayVisible && !tab.IsNewTab)
                {
                    SetTabSurfaceMode(tab, showNewTab: false, showError: false);
                }

                if (tab == _activeTab)
                {
                    SyncToolbarFromActiveTab();
                }
                RecalculateTabWidths();
            });
        }

        private void OnTabNavigationCompleted(BrowserTabItem tab, CoreWebView2NavigationCompletedEventArgs e)
        {
            ulong navId = e.NavigationId;
            bool isSuccess = e.IsSuccess;
            CoreWebView2WebErrorStatus webErrorStatus = e.WebErrorStatus;

            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                string navUriFromMap = null;
                if (tab.PendingNavigations.TryGetValue(navId, out string trackedUri))
                {
                    navUriFromMap = trackedUri;
                    tab.PendingNavigations.Remove(navId);
                }

                tab.IsLoading = false;

                if (tab.WebView?.CoreWebView2 != null && !tab.IsNewTab)
                {
                    if (isSuccess)
                    {
                        SetTabSurfaceMode(tab, showNewTab: false, showError: false);

                        string currentSrc = tab.WebView.CoreWebView2.Source;
                        if (!string.IsNullOrWhiteSpace(currentSrc) &&
                            !currentSrc.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                            !currentSrc.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
                            !currentSrc.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase) &&
                            !tab.IsInReadingView)
                        {
                            tab.Url = currentSrc;
                            tab.LastCommittedUrl = currentSrc;
                        }

                        string docTitle = tab.WebView.CoreWebView2.DocumentTitle;
                        if (!string.IsNullOrWhiteSpace(docTitle))
                        {
                            tab.Title = docTitle;
                        }

                        if (tab.ZoomPercent != 100)
                        {
                            await ApplyTabZoomScriptAsync(tab);
                        }

                        if (!tab.IsInReadingView)
                        {
                            _ = FaviconService.Instance.ResolveAndApplyFaviconAsync(tab, allowDomAndNetworkFallbacks: true);
                            _ = ScheduleDelayedSpaFaviconCheckAsync(tab);

                            _ = BrowserDataService.Instance.RecordHistoryVisitAsync(tab.Title, tab.Url, _isInPrivate);
                            try
                            {
                                await tab.WebView.ExecuteScriptAsync(AutofillService.Instance.BuildPushProfilesScript());
                            }
                            catch { }
                        }
                    }
                    else if (!tab.IsInReadingView)
                    {
                        string failedUrl = !string.IsNullOrWhiteSpace(navUriFromMap)
                            ? navUriFromMap
                            : (!string.IsNullOrWhiteSpace(tab.LastAttemptedUrl) ? tab.LastAttemptedUrl : tab.Url);

                        // RULE 2: Immediate suppression check (post-download 5s window, pending download bar, CDN/binary URI vs live Source, or abort codes)
                        if (ShouldIgnoreFailedNavigation(tab, failedUrl, webErrorStatus))
                        {
                            RestoreTabLiveLoadedPage(tab);
                        }
                        else
                        {
                            // RULE 3: 250ms safety window (when not offline Disconnected) in case DownloadStarting arrives right after NavigationCompleted
                            if (webErrorStatus != CoreWebView2WebErrorStatus.Disconnected)
                            {
                                if (tab == _activeTab)
                                {
                                    SyncToolbarFromActiveTab();
                                }

                                await Task.Delay(250);

                                if (tab.IsClosingAnimated || tab.IsNewTab || tab.IsInReadingView)
                                {
                                    return;
                                }

                                // If a newer navigation began or DownloadStarting fired within 250ms, abort showing ErrorPageOverlay!
                                if ((tab.LatestMainFrameNavigationId != navId && tab.IsLoading) ||
                                    ShouldIgnoreFailedNavigation(tab, failedUrl, webErrorStatus))
                                {
                                    RestoreTabLiveLoadedPage(tab);
                                    if (tab == _activeTab)
                                    {
                                        SyncToolbarFromActiveTab();
                                        UpdateWindowCaption();
                                    }
                                    return;
                                }
                            }

                            if (!string.IsNullOrWhiteSpace(failedUrl) && !failedUrl.Equals("about:tabs", StringComparison.OrdinalIgnoreCase))
                            {
                                tab.Url = failedUrl;
                            }

                            tab.Title = webErrorStatus == CoreWebView2WebErrorStatus.Disconnected
                                ? L.T("Err_OfflineTitle")
                                : L.T("Err_ReachTabTitle");

                            if (tab.ErrorOverlayElement is ErrorPageOverlay errOverlay)
                            {
                                errOverlay.ShowNavigationError(failedUrl, webErrorStatus);
                            }
                            SetTabSurfaceMode(tab, showNewTab: false, showError: true);
                        }
                    }
                }

                if (tab == _activeTab)
                {
                    SyncToolbarFromActiveTab();
                    UpdateWindowCaption();
                }
            });
        }

        public void SelectTab(BrowserTabItem tab)
        {
            if (tab == null || tab.IsClosingAnimated || !Tabs.Contains(tab)) return;

            BrowserTabItem previousTab = _activeTab;
            _activeTab = tab;

            if (previousTab != null && previousTab != tab)
            {
                previousTab.IsSelected = false;
                if (previousTab.HostContainer != null)
                {
                    previousTab.HostContainer.Visibility = Visibility.Collapsed;
                }
            }

            EnsureTabViewportCreated(tab);
            tab.IsSelected = true;
            if (tab.HostContainer != null)
            {
                tab.HostContainer.Visibility = Visibility.Visible;
            }

            // Always ensure the active tab's WebView2 is pre-warmed in background (0ms ready for Enter!)
            _ = EnsureTabWebViewInitializedAsync(tab);

            // NOTE: Tab switching is strictly instantaneous & dry (no entrance/rise animation).
            ClearAddressAutocompleteVisuals();
            RecalculateTabWidths();
            ScrollTabIntoView(tab);
            SyncToolbarFromActiveTab();
            SyncLinkStatusBarFromActiveTab();
            UpdateWindowCaption();

            if (tab.IsNewTab && tab.NewTabElement is NewTabView ntp)
            {
                ntp.FocusSearchBox();
            }
        }

        public void NavigateActiveTab(string rawInput)
        {
            if (_activeTab == null)
            {
                OpenUrlInNewTab(rawInput, selectImmediately: true);
                return;
            }
            NavigateTab(_activeTab, rawInput);
        }

        private void NavigateTab(
            BrowserTabItem tab,
            string rawInput,
            bool updateAddressImmediately = true,
            string originalRawInput = null)
        {
            if (tab == null) return;

            string resolvedUrl = UrlHelper.ResolveInputToUrl(rawInput, BrowserDataService.Instance.Settings.SearchEngine);

            // Route internal klyra:// / redirected edge:// commands natively
            if (resolvedUrl.StartsWith("klyra://", StringComparison.OrdinalIgnoreCase))
            {
                if (resolvedUrl.Equals("klyra://downloads", StringComparison.OrdinalIgnoreCase))
                {
                    OpenHubSection(HubSectionKind.Downloads);
                    return;
                }
                if (resolvedUrl.Equals("klyra://history", StringComparison.OrdinalIgnoreCase))
                {
                    OpenHubSection(HubSectionKind.History);
                    return;
                }
                if (resolvedUrl.Equals("klyra://favorites", StringComparison.OrdinalIgnoreCase))
                {
                    OpenHubSection(HubSectionKind.Favorites);
                    return;
                }
                if (resolvedUrl.Equals("klyra://settings", StringComparison.OrdinalIgnoreCase))
                {
                    OpenSettingsDrawer();
                    return;
                }

                EnsureTabViewportCreated(tab);
                string shownInput = !string.IsNullOrWhiteSpace(originalRawInput) ? originalRawInput : rawInput;
                tab.Url = shownInput ?? "about:blocked";
                tab.Title = L.T("Err_BlockedTabTitle");
                tab.IsLoading = false;
                if (tab.ErrorOverlayElement is ErrorPageOverlay blockedOverlay)
                {
                    blockedOverlay.ShowBlockedInternalAddress(shownInput);
                }
                SetTabSurfaceMode(tab, showNewTab: false, showError: true);
                if (tab == _activeTab)
                {
                    SyncToolbarFromActiveTab();
                    UpdateWindowCaption();
                }
                return;
            }

            EnsureTabViewportCreated(tab);

            if (resolvedUrl.Equals("about:tabs", StringComparison.OrdinalIgnoreCase))
            {
                tab.IsInReadingView = false;
                tab.IsLoading = false;
                tab.Url = "about:tabs";
                tab.LastCommittedUrl = null;
                tab.LastAttemptedUrl = null;
                tab.StatusBarText = string.Empty;
                tab.Title = _isInPrivate ? "InPrivate" : L.T("Tab_NewTab");
                tab.FaviconSource = null;
                tab.FaviconUrl = null;
                SetTabSurfaceMode(tab, showNewTab: true, showError: false);
                if (tab == _activeTab)
                {
                    SyncToolbarFromActiveTab();
                    SyncLinkStatusBarFromActiveTab();
                }
                RecalculateTabWidths();
                return;
            }

            tab.LastAttemptedUrl = resolvedUrl;

            if (updateAddressImmediately)
            {
                // Instantaneous 0ms visual feedback on Enter!
                tab.IsInReadingView = false;
                tab.IsLoading = true;
                tab.StatusBarText = string.Empty;
                tab.Url = resolvedUrl;
                tab.Title = UrlHelper.ExtractDomain(resolvedUrl);
                FaviconService.Instance.ApplyImmediateCacheOrReset(tab, resolvedUrl);
                SetTabSurfaceMode(tab, showNewTab: false, showError: false);

                if (tab == _activeTab)
                {
                    _suppressAddressAutocomplete = true;
                    AddressTextBox.Text = resolvedUrl;
                    _suppressAddressAutocomplete = false;
                    SyncToolbarFromActiveTab();
                    SyncLinkStatusBarFromActiveTab();
                }
            }

            if (tab.IsWebViewInitialized && tab.WebView?.CoreWebView2 != null)
            {
                try
                {
                    tab.WebView.CoreWebView2.Navigate(resolvedUrl);
                }
                catch
                {
                    if (Uri.TryCreate(resolvedUrl, UriKind.Absolute, out Uri uri))
                    {
                        tab.WebView.Source = uri;
                    }
                }
            }
            else
            {
                tab.PendingNavigationUrl = resolvedUrl;
                _ = EnsureTabWebViewInitializedAsync(tab);
            }

            RecalculateTabWidths();
        }

        public void CloseTab(BrowserTabItem tab, bool recordRecentlyClosed = true)
        {
            if (tab == null || tab.IsClosingAnimated || !Tabs.Contains(tab)) return;
            HideTabHoverMemoryCard();
            tab.IsClosingAnimated = true;

            if (recordRecentlyClosed && !_isInPrivate && !tab.IsNewTab)
            {
                string closedUrl = tab.IsInReadingView ? (tab.OriginalUrlBeforeReadingView ?? tab.Url) : tab.Url;
                if (!string.IsNullOrWhiteSpace(closedUrl) && !closedUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                {
                    _ = BrowserDataService.Instance.RecordRecentlyClosedTabAsync(tab.Title, closedUrl, tab.FaviconUrl, _isInPrivate);
                }
            }

            var remainingOpenTabs = Tabs.Where(t => !t.IsClosingAnimated).ToList();
            if (remainingOpenTabs.Count == 0)
            {
                CreateNewTab(initialUrl: null, selectImmediately: true);
            }
            else if (tab == _activeTab)
            {
                int currentIdx = Tabs.IndexOf(tab);
                BrowserTabItem nextSelection = null;
                for (int i = currentIdx + 1; i < Tabs.Count; i++)
                {
                    if (!Tabs[i].IsClosingAnimated) { nextSelection = Tabs[i]; break; }
                }
                if (nextSelection == null)
                {
                    for (int i = currentIdx - 1; i >= 0; i--)
                    {
                        if (!Tabs[i].IsClosingAnimated) { nextSelection = Tabs[i]; break; }
                    }
                }
                if (nextSelection != null)
                {
                    SelectTab(nextSelection);
                }
            }

            if (_tabAnimElements.TryGetValue(tab, out FrameworkElement animEl))
            {
                RunTabVerticalAnimation(
                    animEl,
                    fromY: 0.0,
                    toY: 34.0,
                    fromOpacity: 1.0,
                    toOpacity: 0.0,
                    durationMs: 165,
                    easeOut: false,
                    onCompleted: () => FinalizeTabRemoval(tab));
            }
            else
            {
                FinalizeTabRemoval(tab);
            }
        }

        private void CloseTabImmediate(BrowserTabItem tab)
        {
            if (tab == null || !Tabs.Contains(tab)) return;
            tab.IsClosingAnimated = true;
            FinalizeTabRemoval(tab);
            if (_activeTab == tab || _activeTab == null)
            {
                var fallback = Tabs.FirstOrDefault(t => !t.IsClosingAnimated);
                if (fallback != null) SelectTab(fallback);
                else CreateNewTab(null, true);
            }
        }

        private void FinalizeTabRemoval(BrowserTabItem tab)
        {
            // Arm smooth leftward glide (~170ms) on '+' and sibling tabs ONLY now that the closing tab's slide-down finished
            ArmTabStripSlideImplicitAnimations(durationMs: 170);

            if (_hoveredTab == tab)
            {
                HideTabHoverMemoryCard();
            }
            FaviconService.Instance.CancelTabPendingResolutions(tab);

            _tabAnimElements.Remove(tab);
            _tabOuterContainers.Remove(tab);
            _tabWebViewInitTasks.Remove(tab);
            tab.PendingNavigations.Clear();
            tab.ActiveTabDownload = null;
            Tabs.Remove(tab);

            if (tab.HostContainer != null)
            {
                TabsViewportHostGrid.Children.Remove(tab.HostContainer);
            }

            try
            {
                tab.WebView?.Close();
            }
            catch { }

            RecalculateTabWidths();
            UpdateWindowCaption();
        }

        private void SyncToolbarFromActiveTab()
        {
            if (_activeTab == null) return;

            bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
            Color primaryFg = isDark ? Colors.White : Color.FromArgb(255, 31, 31, 31);
            Color secondaryFg = isDark ? Color.FromArgb(255, 166, 166, 166) : Color.FromArgb(255, 102, 102, 102);

            if (FocusManager.GetFocusedElement() != AddressTextBox)
            {
                _suppressAddressAutocomplete = true;
                AddressTextBox.Text = _activeTab.IsNewTab ? string.Empty : _activeTab.Url;
                _suppressAddressAutocomplete = false;
                ClearAddressAutocompleteVisuals();
            }

            SslBadgeIcon.Glyph = _activeTab.SecurityGlyph;
            SslBadgeIcon.Foreground = _activeTab.IsHttps
                ? new SolidColorBrush(Color.FromArgb(255, 16, 124, 16))
                : new SolidColorBrush(secondaryFg);
            SslFlyoutHostText.Text = _activeTab.IsNewTab ? L.T("Tab_NewTab") : UrlHelper.ExtractDomain(_activeTab.Url);
            SslFlyoutDetailText.Text = _activeTab.SecurityDescription;

            RefreshStopIcon.Glyph = _activeTab.IsLoading ? "\uE711" : "\uE72C";
            ToolTipService.SetToolTip(RefreshStopButton, _activeTab.IsLoading ? L.T("Nav_StopTooltip") : L.T("Nav_RefreshTooltip"));
            ToolbarProgressBar.Visibility = _activeTab.IsLoading ? Visibility.Visible : Visibility.Collapsed;

            ReadingViewButton.IsEnabled = !_activeTab.IsNewTab;
            ReadingViewToolbarBorder.Visibility = _activeTab.IsInReadingView ? Visibility.Visible : Visibility.Collapsed;
            ReadingViewButton.Background = _activeTab.IsInReadingView
                ? new SolidColorBrush(Color.FromArgb(255, 0, 120, 215))
                : new SolidColorBrush(Colors.Transparent);
            ReadingViewIcon.Foreground = _activeTab.IsInReadingView
                ? new SolidColorBrush(Colors.White)
                : new SolidColorBrush(primaryFg);

            AddFavoriteStarButton.IsEnabled = !_activeTab.IsNewTab;
            UpdateStarIconForActiveTab();

            ZoomResetButton.Content = $"{_activeTab.ZoomPercent}%";

            UpdateBackForwardButtons();
        }

        private void UpdateBackForwardButtons()
        {
            if (_activeTab == null)
            {
                BackButton.IsEnabled = false;
                ForwardButton.IsEnabled = false;
                return;
            }

            bool wvBack = !_activeTab.IsNewTab && (_activeTab.WebView?.CanGoBack == true);
            bool wvForward = !_activeTab.IsNewTab && (_activeTab.WebView?.CanGoForward == true);

            BackButton.IsEnabled = wvBack || _activeTab.IsInReadingView;
            ForwardButton.IsEnabled = wvForward;
        }

        private void UpdateStarIconForActiveTab()
        {
            bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
            Color primaryFg = isDark ? Colors.White : Color.FromArgb(255, 31, 31, 31);

            if (_activeTab == null || _activeTab.IsNewTab)
            {
                AddFavoriteStarIcon.Glyph = "\uE734";
                AddFavoriteStarIcon.Foreground = new SolidColorBrush(primaryFg);
                return;
            }

            string targetUrl = _activeTab.IsInReadingView
                ? (_activeTab.OriginalUrlBeforeReadingView ?? _activeTab.Url)
                : _activeTab.Url;

            bool isFav = BrowserDataService.Instance.IsUrlFavorited(targetUrl);
            AddFavoriteStarIcon.Glyph = isFav ? "\uE735" : "\uE734";
            AddFavoriteStarIcon.Foreground = isFav
                ? new SolidColorBrush(Color.FromArgb(255, 0, 120, 215))
                : new SolidColorBrush(primaryFg);
        }

        private void UpdateWindowCaption()
        {
            if (_activeTab == null) return;
            int openCount = Tabs.Count(t => !t.IsClosingAnimated);
            string prefix = _activeTab.Title;
            if (openCount > 1)
            {
                int extra = openCount - 1;
                prefix = extra == 1
                    ? L.F("Window_CaptionOneMore", _activeTab.Title)
                    : L.F("Window_CaptionManyMore", _activeTab.Title, extra);
            }
            if (_isInPrivate)
            {
                prefix += " - [InPrivate]";
            }
            ApplicationView.GetForCurrentView().Title = prefix;
        }

        // =====================================================================
        // ADDRESS BAR INLINE AUTOCOMPLETE (TAB & ENTER)
        // =====================================================================
        private void ClearAddressAutocompleteVisuals()
        {
            _activeAddressSuggestion = null;
            _addressSuggestions.Clear();
            AddressGhostPrefixRun.Text = string.Empty;
            AddressGhostSuffixRun.Text = string.Empty;
            AddressSuggestionsBorder.Visibility = Visibility.Collapsed;
            AddressSuggestionsListView.ItemsSource = null;
        }

        private void AddressTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressAddressAutocomplete) return;
            if (FocusManager.GetFocusedElement() != AddressTextBox) return;

            string text = AddressTextBox.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                ClearAddressAutocompleteVisuals();
                return;
            }

            _addressSuggestions = BrowserDataService.Instance.GetAutocompleteSuggestions(text, 6);
            if (_addressSuggestions.Count == 0)
            {
                ClearAddressAutocompleteVisuals();
                return;
            }

            PositionAddressSuggestionsOverlay();
            AddressSuggestionsListView.ItemsSource = _addressSuggestions;
            AddressSuggestionsListView.SelectedIndex = _lastAddressKeyWasBackOrDelete ? -1 : 0;
            AddressSuggestionsBorder.Visibility = Visibility.Visible;

            if (!_lastAddressKeyWasBackOrDelete)
            {
                AutocompleteSuggestion top = _addressSuggestions[0];
                if (top.CompletionText != null &&
                    top.CompletionText.Length > text.Length &&
                    top.CompletionText.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                {
                    _activeAddressSuggestion = top;
                    AddressGhostPrefixRun.Text = text;
                    AddressGhostSuffixRun.Text = top.CompletionText.Substring(text.Length);
                    return;
                }
            }

            _activeAddressSuggestion = null;
            AddressGhostPrefixRun.Text = string.Empty;
            AddressGhostSuffixRun.Text = string.Empty;
        }

        private void ApplySuggestionToAddressBar(AutocompleteSuggestion suggestion)
        {
            if (suggestion == null) return;
            _suppressAddressAutocomplete = true;
            AddressTextBox.Text = suggestion.CompletionText ?? suggestion.DisplayPrimary ?? string.Empty;
            AddressTextBox.SelectionStart = AddressTextBox.Text.Length;
            AddressTextBox.SelectionLength = 0;
            _suppressAddressAutocomplete = false;

            _activeAddressSuggestion = suggestion;
            AddressGhostPrefixRun.Text = string.Empty;
            AddressGhostSuffixRun.Text = string.Empty;
        }

        private void AddressTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            _lastAddressKeyWasBackOrDelete = (e.Key == VirtualKey.Back || e.Key == VirtualKey.Delete);

            if (e.Key == VirtualKey.Tab)
            {
                AutocompleteSuggestion target = (AddressSuggestionsListView.SelectedItem as AutocompleteSuggestion) ?? _activeAddressSuggestion;
                if (target != null && (AddressSuggestionsBorder.Visibility == Visibility.Visible || _activeAddressSuggestion != null))
                {
                    e.Handled = true;
                    ApplySuggestionToAddressBar(target);
                    AddressSuggestionsBorder.Visibility = Visibility.Collapsed;
                }
            }
            else if (e.Key == VirtualKey.Down && AddressSuggestionsBorder.Visibility == Visibility.Visible && _addressSuggestions.Count > 0)
            {
                e.Handled = true;
                int next = (AddressSuggestionsListView.SelectedIndex + 1) % _addressSuggestions.Count;
                AddressSuggestionsListView.SelectedIndex = next;
                ApplySuggestionToAddressBar(_addressSuggestions[next]);
            }
            else if (e.Key == VirtualKey.Up && AddressSuggestionsBorder.Visibility == Visibility.Visible && _addressSuggestions.Count > 0)
            {
                e.Handled = true;
                int prev = AddressSuggestionsListView.SelectedIndex <= 0 ? _addressSuggestions.Count - 1 : AddressSuggestionsListView.SelectedIndex - 1;
                AddressSuggestionsListView.SelectedIndex = prev;
                ApplySuggestionToAddressBar(_addressSuggestions[prev]);
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                if (AddressSuggestionsBorder.Visibility == Visibility.Visible || _activeAddressSuggestion != null)
                {
                    ClearAddressAutocompleteVisuals();
                }
                else
                {
                    _suppressAddressAutocomplete = true;
                    AddressTextBox.Text = (_activeTab == null || _activeTab.IsNewTab) ? string.Empty : _activeTab.Url;
                    _suppressAddressAutocomplete = false;
                    _activeTab?.WebView?.Focus(FocusState.Programmatic);
                }
            }
            else if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                AutocompleteSuggestion chosen = (AddressSuggestionsListView.SelectedItem as AutocompleteSuggestion) ?? _activeAddressSuggestion;
                string rawToSubmit = chosen != null
                    ? (chosen.NavigationInput ?? chosen.CompletionText)
                    : AddressTextBox.Text?.Trim();

                ClearAddressAutocompleteVisuals();

                if (!string.IsNullOrEmpty(rawToSubmit))
                {
                    // 0ms immediate navigation first; disk persistence runs asynchronously after Navigate()
                    string resolved = UrlHelper.ResolveInputToUrl(rawToSubmit, BrowserDataService.Instance.Settings.SearchEngine);
                    if (_activeTab != null)
                    {
                        NavigateTab(_activeTab, resolved, updateAddressImmediately: true, originalRawInput: rawToSubmit);
                    }
                    else
                    {
                        OpenUrlInNewTab(resolved, selectImmediately: true);
                    }
                    _activeTab?.WebView?.Focus(FocusState.Programmatic);

                    _ = BrowserDataService.Instance.RecordTypedInputAsync(
                        chosen != null ? (chosen.CompletionText ?? rawToSubmit) : rawToSubmit,
                        resolved,
                        _isInPrivate);
                }
            }
        }

        private void AddressSuggestionsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is AutocompleteSuggestion s)
            {
                string raw = s.NavigationInput ?? s.CompletionText;
                ClearAddressAutocompleteVisuals();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    string resolved = UrlHelper.ResolveInputToUrl(raw, BrowserDataService.Instance.Settings.SearchEngine);
                    if (_activeTab != null)
                    {
                        NavigateTab(_activeTab, resolved, updateAddressImmediately: true, originalRawInput: raw);
                    }
                    else
                    {
                        OpenUrlInNewTab(resolved, selectImmediately: true);
                    }
                    _activeTab?.WebView?.Focus(FocusState.Programmatic);

                    _ = BrowserDataService.Instance.RecordTypedInputAsync(s.CompletionText ?? raw, resolved, _isInPrivate);
                }
            }
        }

        private void AddressTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            AddressBarOuterBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
            AddressGhostPrefixRun.Text = string.Empty;
            AddressGhostSuffixRun.Text = string.Empty;
            AddressTextBox.SelectAll();
        }

        private void AddressTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
            AddressBarOuterBorder.BorderBrush = new SolidColorBrush(
                isDark ? Color.FromArgb(255, 86, 86, 86) : Color.FromArgb(255, 179, 179, 179));

            AddressGhostPrefixRun.Text = string.Empty;
            AddressGhostSuffixRun.Text = string.Empty;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (_, __) =>
            {
                timer.Stop();
                if (FocusManager.GetFocusedElement() != AddressTextBox)
                {
                    AddressSuggestionsBorder.Visibility = Visibility.Collapsed;
                }
            };
            timer.Start();
        }

        // =====================================================================
        // TAB STRIP EVENTS, 2-SECOND HOVER MEMORY CARD & SET TABS ASIDE
        // =====================================================================
        private async Task ScheduleDelayedSpaFaviconCheckAsync(BrowserTabItem tab)
        {
            if (tab == null) return;
            await Task.Delay(850);
            if (tab.IsClosingAnimated || tab.IsNewTab || tab.IsInReadingView) return;
            if (tab.FaviconSource == null)
            {
                await FaviconService.Instance.ResolveAndApplyFaviconAsync(tab, allowDomAndNetworkFallbacks: true);
            }
        }

        private void TabItem_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var tab = fe?.Tag as BrowserTabItem;
            if (tab == null || tab.IsClosingAnimated)
            {
                HideTabHoverMemoryCard();
                return;
            }

            if (_hoveredTab != tab)
            {
                TabHoverMemoryCard.Visibility = Visibility.Collapsed;
                _hoveredTab = tab;
                _hoveredTabElement = fe;
            }

            _hoverAnchorPoint = e.GetCurrentPoint(fe).Position;
            _tabHoverTimer.Stop();
            _tabHoverTimer.Start();
        }

        private void TabItem_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (_hoveredTab == null || _hoveredTabElement == null) return;
            if (TabHoverMemoryCard.Visibility == Visibility.Visible) return;

            Point currentPos = e.GetCurrentPoint(_hoveredTabElement).Position;
            double dx = currentPos.X - _hoverAnchorPoint.X;
            double dy = currentPos.Y - _hoverAnchorPoint.Y;

            // Ignore optical mouse micro-jitter (< 12px); reset 2s stationary timer on deliberate movement
            if ((dx * dx) + (dy * dy) > 144.0)
            {
                _hoverAnchorPoint = currentPos;
                _tabHoverTimer.Stop();
                _tabHoverTimer.Start();
            }
        }

        private void TabItem_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
        }

        private void HideTabHoverMemoryCard()
        {
            _tabHoverTimer?.Stop();
            _hoveredTab = null;
            _hoveredTabElement = null;
            _hoverCardRequestVersion++;
            if (TabHoverMemoryCard != null && TabHoverMemoryCard.Visibility != Visibility.Collapsed)
            {
                TabHoverMemoryCard.Visibility = Visibility.Collapsed;
            }
        }

        private void TabHoverTimer_Tick(object sender, object e)
        {
            _tabHoverTimer.Stop();
            if (_hoveredTab != null && _hoveredTabElement != null && !_hoveredTab.IsClosingAnimated)
            {
                _ = ShowTabHoverMemoryCardAsync(_hoveredTab, _hoveredTabElement);
            }
        }

        private async Task ShowTabHoverMemoryCardAsync(BrowserTabItem tab, FrameworkElement anchorEl)
        {
            if (tab == null || anchorEl == null || tab.IsClosingAnimated || !Tabs.Contains(tab))
            {
                return;
            }

            int reqId = ++_hoverCardRequestVersion;
            double memoryMb = await CalculateTabMemoryMbAsync(tab);

            if (reqId != _hoverCardRequestVersion || _hoveredTab != tab || tab.IsClosingAnimated || anchorEl == null)
            {
                return;
            }

            HoverCardTitleText.Text = string.IsNullOrWhiteSpace(tab.Title) ? L.T("Tab_NewTab") : tab.Title;

            if (tab.IsNewTab)
            {
                HoverCardDomainText.Text = _isInPrivate ? L.T("Tab_Hover_InPrivateNewTabSub") : L.T("Tab_Hover_NewTabSub");
            }
            else if (tab.IsInReadingView)
            {
                string origDomain = UrlHelper.ExtractDomain(tab.OriginalUrlBeforeReadingView ?? tab.Url);
                HoverCardDomainText.Text = string.IsNullOrWhiteSpace(origDomain)
                    ? L.T("Tab_Hover_ReadingMode")
                    : L.F("Tab_Hover_ReadingModeDomain", origDomain);
            }
            else if (tab.HasErrorOverlayVisible)
            {
                string errDomain = UrlHelper.ExtractDomain(tab.Url);
                HoverCardDomainText.Text = string.IsNullOrWhiteSpace(errDomain) ? tab.Url : errDomain;
            }
            else
            {
                string domain = UrlHelper.ExtractDomain(tab.Url);
                HoverCardDomainText.Text = string.IsNullOrWhiteSpace(domain) ? tab.Url : domain;
            }

            string formattedMb = memoryMb.ToString("F1", LocalizationService.Instance.CurrentCulture);
            HoverCardMemoryText.Text = L.F("Tab_Hover_MemoryUsage", formattedMb);

            try
            {
                GeneralTransform gt = anchorEl.TransformToVisual(RootBrowserGrid);
                Point tabOrigin = gt.TransformPoint(new Point(0, 0));
                double maxLeft = Math.Max(4.0, RootBrowserGrid.ActualWidth - TabHoverMemoryCard.Width - 6.0);
                double clampedX = Math.Max(4.0, Math.Min(maxLeft, tabOrigin.X));
                TabHoverMemoryCard.Margin = new Thickness(clampedX, 0, 0, 0);
                TabHoverMemoryCard.Visibility = Visibility.Visible;
            }
            catch
            {
                // Ignore if element detached during layout transition
            }
        }

        private async Task<double> CalculateTabMemoryMbAsync(BrowserTabItem tab)
        {
            const double BytesPerMb = 1024.0 * 1024.0;

            double hostWorkingSetMb = 96.0;
            try
            {
                var selfReport = ProcessDiagnosticInfo.GetForCurrentProcess()?.MemoryUsage?.GetReport();
                if (selfReport != null && selfReport.WorkingSetSizeInBytes > 0)
                {
                    hostWorkingSetMb = selfReport.WorkingSetSizeInBytes / BytesPerMb;
                }
            }
            catch { }

            int openTabsCount = Math.Max(1, Tabs.Count(t => !t.IsClosingAnimated));

            // Lightweight native XAML New Tab or internal/error surface
            if (tab == null || tab.IsNewTab || tab.HasErrorOverlayVisible || tab.WebView?.CoreWebView2 == null)
            {
                double ntpFootprint = 14.4 + Math.Min(11.2, (hostWorkingSetMb / openTabsCount) * 0.14);
                return Math.Max(12.0, Math.Round(ntpFootprint, 1));
            }

            // Active WebView2 page: combine OS process working-set diagnostics + live Chromium V8 JS heap & Blink DOM/resource surfaces
            double baseRendererMb = 38.6;
            try
            {
                uint browserPid = tab.WebView.CoreWebView2.BrowserProcessId;
                if (browserPid != 0)
                {
                    ProcessDiagnosticInfo procInfo = ProcessDiagnosticInfo.TryGetForProcessId(browserPid);
                    var memReport = procInfo?.MemoryUsage?.GetReport();
                    if (memReport != null && memReport.WorkingSetSizeInBytes > 0)
                    {
                        int activeWebTabCount = Math.Max(1, Tabs.Count(t => !t.IsClosingAnimated && !t.IsNewTab && t.IsWebViewInitialized));
                        double perTabBrowserShare = (memReport.WorkingSetSizeInBytes / BytesPerMb) / activeWebTabCount;
                        baseRendererMb = Math.Max(32.0, Math.Min(72.0, perTabBrowserShare));
                    }
                }
            }
            catch
            {
                // AppContainer cross-process restriction fallback
            }

            double jsHeapMb = 0.0;
            double decodedResourcesMb = 0.0;
            double domAndMediaSurfaceMb = 4.2;

            try
            {
                const string memProbeScript =
                    "(() => {" +
                    "  try {" +
                    "    const pm = (window.performance && performance.memory) ? performance.memory : null;" +
                    "    const used = pm && pm.usedJSHeapSize ? pm.usedJSHeapSize : 0;" +
                    "    const total = pm && pm.totalJSHeapSize ? pm.totalJSHeapSize : 0;" +
                    "    const dom = document.getElementsByTagName('*').length;" +
                    "    const imgs = document.images ? document.images.length : 0;" +
                    "    const media = document.querySelectorAll('video, canvas, iframe').length;" +
                    "    let res = 0;" +
                    "    if (window.performance && performance.getEntriesByType) {" +
                    "      const list = performance.getEntriesByType('resource');" +
                    "      for (let i = 0; i < list.length; i++) {" +
                    "        res += (list[i].decodedBodySize || list[i].transferSize || 0);" +
                    "      }" +
                    "    }" +
                    "    return JSON.stringify({ used, total, dom, imgs, media, res });" +
                    "  } catch (e) { return '{}'; }" +
                    "})();";

                Task<string> scriptTask = tab.WebView.ExecuteScriptAsync(memProbeScript).AsTask();
                Task completed = await Task.WhenAny(scriptTask, Task.Delay(320));
                if (completed == scriptTask)
                {
                    string rawJson = await scriptTask;
                    if (!string.IsNullOrWhiteSpace(rawJson) &&
                        JsonValue.TryParse(rawJson, out JsonValue outerVal) &&
                        outerVal.ValueType == JsonValueType.String &&
                        JsonObject.TryParse(outerVal.GetString(), out JsonObject metrics))
                    {
                        double usedBytes = GetJsonNumber(metrics, "used");
                        double totalBytes = GetJsonNumber(metrics, "total");
                        double domNodes = GetJsonNumber(metrics, "dom");
                        double imgCount = GetJsonNumber(metrics, "imgs");
                        double mediaCount = GetJsonNumber(metrics, "media");
                        double resBytes = GetJsonNumber(metrics, "res");

                        jsHeapMb = Math.Max(usedBytes, totalBytes * 0.85) / BytesPerMb;
                        decodedResourcesMb = Math.Min(190.0, (resBytes / BytesPerMb) * 0.40);
                        domAndMediaSurfaceMb = (domNodes * 0.0065) + (imgCount * 0.32) + (mediaCount * 9.0);
                    }
                }
            }
            catch { }

            double totalTabMb = baseRendererMb + jsHeapMb + decodedResourcesMb + domAndMediaSurfaceMb;
            return Math.Max(24.0, Math.Round(totalTabMb, 1));
        }

        private static double GetJsonNumber(JsonObject obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out IJsonValue val) && val.ValueType == JsonValueType.Number)
            {
                return val.GetNumber();
            }
            return 0.0;
        }

        private void TabItem_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
            if ((sender as FrameworkElement)?.Tag is BrowserTabItem tab)
            {
                var props = e.GetCurrentPoint(sender as UIElement).Properties;
                if (props.IsMiddleButtonPressed)
                {
                    e.Handled = true;
                    CloseTab(tab);
                }
                else if (props.IsLeftButtonPressed)
                {
                    SelectTab(tab);
                }
            }
        }

        private void TabItem_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
            // ContextFlyout opens automatically
        }

        private void TabContextMenu_Opening(object sender, object e)
        {
            if (sender is MenuFlyout flyout && flyout.Items != null)
            {
                int textIdx = 0;
                string[] keys =
                {
                    "Tab_Ctx_NewTab",
                    "Tab_Ctx_ReopenClosed",
                    "Tab_Ctx_Duplicate",
                    "Tab_Ctx_PinUnpin",
                    "Tab_Ctx_RefreshAll",
                    "Tab_Ctx_FavoriteAll",
                    "Tab_Ctx_CloseTab",
                    "Tab_Ctx_CloseOthers",
                    "Tab_Ctx_CloseRight"
                };

                foreach (MenuFlyoutItemBase baseItem in flyout.Items)
                {
                    if (baseItem is MenuFlyoutItem item && textIdx < keys.Length)
                    {
                        item.Text = L.T(keys[textIdx]);
                        textIdx++;
                    }
                }
            }
        }

        private void CloseTabButton_Click(object sender, RoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
            if ((sender as FrameworkElement)?.Tag is BrowserTabItem tab)
            {
                CloseTab(tab);
            }
        }

        private void NewTabPlusButton_Click(object sender, RoutedEventArgs e)
        {
            HideTabHoverMemoryCard();
            CreateNewTab(initialUrl: null, selectImmediately: true);
        }

        private void ContextNewTab_Click(object sender, RoutedEventArgs e)
        {
            CreateNewTab(initialUrl: null, selectImmediately: true);
        }

        private async void ContextReopenClosedTab_Click(object sender, RoutedEventArgs e)
        {
            await ReopenMostRecentClosedTabAsync();
        }

        private void RecentlyClosedFlyout_Opening(object sender, object e)
        {
            foreach (var item in BrowserDataService.Instance.RecentlyClosedTabs)
            {
                item.RefreshRelativeTime();
            }
            RefreshRecentlyClosedFlyoutState();
        }

        private void RefreshRecentlyClosedFlyoutState()
        {
            bool hasItems = BrowserDataService.Instance.RecentlyClosedTabs.Count > 0;
            RecentlyClosedEmptyPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
            RecentlyClosedListView.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            RecentlyClosedFooterPanel.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void RecentlyClosedListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is RecentlyClosedTabItem item)
            {
                RecentlyClosedFlyout.Hide();
                await BrowserDataService.Instance.RemoveRecentlyClosedTabAsync(item);
                if (!string.IsNullOrWhiteSpace(item.Url))
                {
                    OpenUrlInNewTab(item.Url, selectImmediately: true);
                }
            }
        }

        private async void ClearRecentlyClosedButton_Click(object sender, RoutedEventArgs e)
        {
            await BrowserDataService.Instance.ClearRecentlyClosedTabsAsync();
            RefreshRecentlyClosedFlyoutState();
        }

        private async Task ReopenMostRecentClosedTabAsync()
        {
            RecentlyClosedTabItem latest = await BrowserDataService.Instance.PopMostRecentClosedTabAsync();
            if (latest != null && !string.IsNullOrWhiteSpace(latest.Url))
            {
                OpenUrlInNewTab(latest.Url, selectImmediately: true);
            }
            else
            {
                ShowToast(L.T("Toast_NoClosedTabs"));
            }
        }

        private void ContextDuplicateTab_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BrowserTabItem tab)
            {
                CreateNewTab(tab.IsNewTab ? null : tab.Url, selectImmediately: true);
            }
        }

        private void ContextPinTab_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BrowserTabItem tab)
            {
                ArmTabStripSlideImplicitAnimations(durationMs: 155);
                tab.IsPinned = !tab.IsPinned;
                RecalculateTabWidths();
            }
        }

        private void ContextRefreshAllTabs_Click(object sender, RoutedEventArgs e)
        {
            foreach (var tab in Tabs)
            {
                if (!tab.IsNewTab && !tab.IsClosingAnimated && tab.WebView?.CoreWebView2 != null)
                {
                    tab.WebView.Reload();
                }
            }
        }

        private async void ContextFavoriteAllTabs_Click(object sender, RoutedEventArgs e)
        {
            string folder = L.F("SetAside_FolderPrefix", DateTime.Now.ToString("dd/MM HH:mm"));
            int count = 0;
            foreach (var tab in Tabs.Where(t => !t.IsNewTab && !t.IsClosingAnimated))
            {
                await BrowserDataService.Instance.AddOrUpdateFavoriteAsync(tab.Title, tab.Url, folder, false);
                count++;
            }
            if (count > 0) ShowToast(L.F("Toast_TabsFavorited", count));
        }

        private void ContextCloseTab_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BrowserTabItem tab)
            {
                CloseTab(tab);
            }
        }

        private void ContextCloseOtherTabs_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BrowserTabItem keepTab)
            {
                foreach (var t in Tabs.Where(x => x != keepTab && !x.IsPinned && !x.IsClosingAnimated).ToList())
                {
                    CloseTab(t);
                }
                SelectTab(keepTab);
            }
        }

        private void ContextCloseTabsToRight_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is BrowserTabItem refTab)
            {
                int idx = Tabs.IndexOf(refTab);
                if (idx >= 0)
                {
                    for (int i = Tabs.Count - 1; i > idx; i--)
                    {
                        if (!Tabs[i].IsPinned && !Tabs[i].IsClosingAnimated)
                            CloseTab(Tabs[i]);
                    }
                }
            }
        }

        private void ShowSetAsideButton_Click(object sender, RoutedEventArgs e)
        {
            bool nowVisible = BrowserSetAsidePanel.Visibility != Visibility.Visible;
            SetSetAsideOverlayVisible(nowVisible);
        }

        private void SetSetAsideOverlayVisible(bool visible)
        {
            if (visible)
            {
                CloseRightDrawer();
                BrowserSetAsidePanel.RefreshTimestampsAndState();
                BrowserSetAsidePanel.Visibility = Visibility.Visible;
            }
            else
            {
                BrowserSetAsidePanel.Visibility = Visibility.Collapsed;
            }
        }

        private async void SweepCurrentTabsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isInPrivate) return;

            var webTabs = Tabs.Where(t => !t.IsNewTab && !t.IsClosingAnimated && !string.IsNullOrWhiteSpace(t.Url)).ToList();
            if (webTabs.Count == 0)
            {
                ShowToast(L.T("Toast_OpenSiteBeforeSetAside"));
                return;
            }

            var group = new SetAsideGroup
            {
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            foreach (var tab in webTabs)
            {
                string url = tab.IsInReadingView ? (tab.OriginalUrlBeforeReadingView ?? tab.Url) : tab.Url;
                var entry = new SetAsideTabEntry
                {
                    GroupId = group.Id,
                    Title = tab.Title,
                    Url = url,
                    AccentHex = UrlHelper.PickAccentHex(url)
                };

                if (tab.IsWebViewInitialized && tab.WebView?.CoreWebView2 != null && tab.HostContainer?.Visibility == Visibility.Visible)
                {
                    try
                    {
                        string previewFile = $"preview_{entry.Id}.png";
                        StorageFile file = await StorageService.CreatePreviewFileAsync(previewFile);
                        using (IRandomAccessStream fileStream = await file.OpenAsync(FileAccessMode.ReadWrite))
                        {
                            await tab.WebView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fileStream);
                        }
                        entry.ThumbnailFileName = previewFile;
                        entry.ThumbnailImage = await StorageService.LoadPreviewBitmapAsync(previewFile);
                    }
                    catch { }
                }

                group.Tabs.Add(entry);
            }

            await BrowserDataService.Instance.AddSetAsideGroupAsync(group);

            var tabsToClose = Tabs.Where(t => !t.IsClosingAnimated).ToList();
            CreateNewTab(initialUrl: null, selectImmediately: true);
            foreach (var oldTab in tabsToClose)
            {
                CloseTab(oldTab, recordRecentlyClosed: false);
            }

            ShowToast(L.F("Toast_TabsSetAside", group.Tabs.Count));
        }

        private async void BrowserSetAsidePanel_RestoreGroupRequested(object sender, SetAsideGroup group)
        {
            if (group == null || group.Tabs.Count == 0) return;

            SetSetAsideOverlayVisible(false);
            var openTabs = Tabs.Where(t => !t.IsClosingAnimated).ToList();
            bool replaceBlank = openTabs.Count == 1 && openTabs[0].IsNewTab;
            BrowserTabItem blankToClose = replaceBlank ? openTabs[0] : null;

            bool first = true;
            foreach (var entry in group.Tabs.ToList())
            {
                OpenUrlInNewTab(entry.Url, selectImmediately: first);
                first = false;
            }

            if (blankToClose != null)
            {
                CloseTabImmediate(blankToClose);
            }

            await BrowserDataService.Instance.RemoveSetAsideGroupAsync(group);
        }

        private async void BrowserSetAsidePanel_RestoreSingleTabRequested(object sender, SetAsideTabEntry entry)
        {
            if (entry == null) return;
            SetSetAsideOverlayVisible(false);

            var openTabs = Tabs.Where(t => !t.IsClosingAnimated).ToList();
            if (openTabs.Count == 1 && openTabs[0].IsNewTab)
            {
                NavigateTab(openTabs[0], entry.Url);
            }
            else
            {
                OpenUrlInNewTab(entry.Url, selectImmediately: true);
            }

            var parent = BrowserDataService.Instance.SetAsideGroups.FirstOrDefault(g => g.Id == entry.GroupId);
            if (parent != null)
            {
                await BrowserDataService.Instance.RemoveSingleSetAsideTabAsync(parent, entry);
            }
        }

        // =====================================================================
        // TOOLBAR NAVIGATION
        // =====================================================================
        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            if (_activeTab.IsInReadingView)
            {
                ExitReadingView(_activeTab);
                return;
            }
            if (_activeTab.WebView?.CanGoBack == true)
            {
                _activeTab.WebView.GoBack();
            }
        }

        private void ForwardButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab?.WebView?.CanGoForward == true)
            {
                _activeTab.WebView.GoForward();
            }
        }

        private void RefreshStopButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsNewTab) return;
            if (_activeTab.IsLoading)
            {
                _activeTab.WebView?.CoreWebView2?.Stop();
                _activeTab.IsLoading = false;
                SyncToolbarFromActiveTab();
            }
            else
            {
                if (_activeTab.IsInReadingView && !string.IsNullOrEmpty(_activeTab.OriginalUrlBeforeReadingView))
                {
                    NavigateTab(_activeTab, _activeTab.OriginalUrlBeforeReadingView);
                }
                else
                {
                    _activeTab.WebView?.Reload();
                }
            }
        }

        private void HomeButton_Click(object sender, RoutedEventArgs e)
        {
            string homeUrl = BrowserDataService.Instance.Settings.HomePageUrl;
            if (string.IsNullOrWhiteSpace(homeUrl)) homeUrl = "https://www.bing.com";
            NavigateActiveTab(homeUrl);
        }

        private void FavoritesBarItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is FavoriteItem fav && !string.IsNullOrWhiteSpace(fav.Url))
            {
                NavigateActiveTab(fav.Url);
            }
        }

        // =====================================================================
        // READING VIEW (MODO DE LEITURA)
        // =====================================================================
        private async void ReadingViewButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsNewTab || _activeTab.WebView?.CoreWebView2 == null)
                return;

            if (_activeTab.IsInReadingView)
            {
                ExitReadingView(_activeTab);
                return;
            }

            try
            {
                string rawJson = await _activeTab.WebView.ExecuteScriptAsync(ReadingViewHelper.GetArticleExtractionScript());
                _lastCachedArticleJson = rawJson;
                _activeTab.OriginalUrlBeforeReadingView = _activeTab.Url;
                _activeTab.IsInReadingView = true;

                RenderReadingViewHtml(_activeTab);
                SyncToolbarFromActiveTab();
            }
            catch
            {
                ShowToast(L.T("Toast_ReadingViewFailed"));
            }
        }

        private void RenderReadingViewHtml(BrowserTabItem tab)
        {
            if (tab?.WebView == null || string.IsNullOrEmpty(_lastCachedArticleJson)) return;
            string html = ReadingViewHelper.BuildReadingViewHtml(_lastCachedArticleJson, _readingTheme, _readingFontSize);
            tab.WebView.NavigateToString(html);
        }

        private void ExitReadingView(BrowserTabItem tab)
        {
            if (tab == null) return;
            string original = tab.OriginalUrlBeforeReadingView ?? tab.Url;
            tab.IsInReadingView = false;
            tab.OriginalUrlBeforeReadingView = null;
            SyncToolbarFromActiveTab();
            if (!string.IsNullOrWhiteSpace(original))
            {
                NavigateTab(tab, original);
            }
        }

        private void ReadingStyleLight_Click(object sender, RoutedEventArgs e)
        {
            _readingTheme = ReadingViewThemeKind.Light;
            if (_activeTab != null && _activeTab.IsInReadingView) RenderReadingViewHtml(_activeTab);
        }

        private void ReadingStylePaper_Click(object sender, RoutedEventArgs e)
        {
            _readingTheme = ReadingViewThemeKind.Paper;
            if (_activeTab != null && _activeTab.IsInReadingView) RenderReadingViewHtml(_activeTab);
        }

        private void ReadingStyleDark_Click(object sender, RoutedEventArgs e)
        {
            _readingTheme = ReadingViewThemeKind.Dark;
            if (_activeTab != null && _activeTab.IsInReadingView) RenderReadingViewHtml(_activeTab);
        }

        private void ReadingFontSmaller_Click(object sender, RoutedEventArgs e)
        {
            _readingFontSize = Math.Max(14, _readingFontSize - 2);
            if (_activeTab != null && _activeTab.IsInReadingView) RenderReadingViewHtml(_activeTab);
        }

        private void ReadingFontLarger_Click(object sender, RoutedEventArgs e)
        {
            _readingFontSize = Math.Min(30, _readingFontSize + 2);
            if (_activeTab != null && _activeTab.IsInReadingView) RenderReadingViewHtml(_activeTab);
        }

        // =====================================================================
        // FAVORITES & READING LIST FLYOUT (STAR BUTTON)
        // =====================================================================
        private void AddFavoriteStarButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsNewTab) return;
            FavNameInput.Text = _activeTab.Title;
            SaveAsFavoriteRadio.IsChecked = true;
            FavShowOnBarCheck.IsChecked = BrowserDataService.Instance.Settings.ShowFavoritesBar;
        }

        private void SaveTargetRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (FavoriteFolderOptionsPanel == null) return;
            FavoriteFolderOptionsPanel.Visibility = (SaveAsFavoriteRadio?.IsChecked == true)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private async void CommitAddFavoriteOrReadingList_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsNewTab) return;

            string title = FavNameInput.Text?.Trim();
            string url = _activeTab.IsInReadingView
                ? (_activeTab.OriginalUrlBeforeReadingView ?? _activeTab.Url)
                : _activeTab.Url;

            if (SaveAsReadingListRadio.IsChecked == true)
            {
                await BrowserDataService.Instance.AddReadingListItemAsync(title, url);
                AddFavoriteFlyout.Hide();
                ShowToast(L.T("Toast_AddedReadingList"));
            }
            else
            {
                string folder = (FavFolderCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? L.T("FavFlyout_FolderFavorites");
                bool onBar = FavShowOnBarCheck.IsChecked == true || FavFolderCombo.SelectedIndex == 1;
                await BrowserDataService.Instance.AddOrUpdateFavoriteAsync(title, url, folder, onBar);
                AddFavoriteFlyout.Hide();
                UpdateStarIconForActiveTab();
                ShowToast(L.T("Toast_AddedFavorites"));
            }
        }

        private void CancelAddFavoriteFlyout_Click(object sender, RoutedEventArgs e)
        {
            AddFavoriteFlyout.Hide();
        }

        // =====================================================================
        // HUB, WEB NOTES, SHARE, AND '...' MENU ACTIONS
        // =====================================================================
        private void HubToolbarButton_Click(object sender, RoutedEventArgs e)
        {
            if (RightDrawerSplitView.IsPaneOpen && BrowserHubPane.Visibility == Visibility.Visible)
            {
                CloseRightDrawer();
            }
            else
            {
                OpenHubSection(HubSectionKind.Favorites);
            }
        }

        private void OpenHubSection(HubSectionKind section)
        {
            SetSetAsideOverlayVisible(false);
            BrowserSettingsPane.Visibility = Visibility.Collapsed;
            BrowserHubPane.Visibility = Visibility.Visible;
            BrowserHubPane.ShowSection(section);
            RightDrawerSplitView.OpenPaneLength = 380;
            RightDrawerSplitView.IsPaneOpen = true;
        }

        private void OpenSettingsDrawer()
        {
            SetSetAsideOverlayVisible(false);
            _isHubPinned = false;
            RightDrawerSplitView.DisplayMode = SplitViewDisplayMode.Overlay;
            BrowserHubPane.Visibility = Visibility.Collapsed;
            BrowserSettingsPane.LoadCurrentSettingsToControls();
            BrowserSettingsPane.Visibility = Visibility.Visible;
            RightDrawerSplitView.OpenPaneLength = 360;
            RightDrawerSplitView.IsPaneOpen = true;
        }

        private void BrowserHubPane_PinStateChanged(object sender, bool pinned)
        {
            _isHubPinned = pinned;
            RightDrawerSplitView.DisplayMode = pinned ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay;
            RightDrawerSplitView.IsPaneOpen = true;
        }

        private void CloseRightDrawer()
        {
            _isHubPinned = false;
            RightDrawerSplitView.DisplayMode = SplitViewDisplayMode.Overlay;
            RightDrawerSplitView.IsPaneOpen = false;
        }

        private void RightDrawerSplitView_PaneClosing(SplitView sender, SplitViewPaneClosingEventArgs args)
        {
            if (_isHubPinned)
            {
                args.Cancel = true;
            }
        }

        private async void WebNotesToolbarButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsNewTab || _activeTab.WebView?.CoreWebView2 == null)
            {
                ShowToast(L.T("Toast_OpenWebForNotes"));
                return;
            }

            try
            {
                using (var memStream = new InMemoryRandomAccessStream())
                {
                    await _activeTab.WebView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, memStream);
                    memStream.Seek(0);
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(memStream);

                    _activeTab.HostContainer.Visibility = Visibility.Collapsed;
                    BrowserWebNotesOverlay.BeginSession(bmp);
                    BrowserWebNotesOverlay.Visibility = Visibility.Visible;
                }
            }
            catch
            {
                ShowToast(L.T("Toast_NotesCaptureFailed"));
            }
        }

        private void EndWebNotesSession()
        {
            BrowserWebNotesOverlay.Visibility = Visibility.Collapsed;
            if (_activeTab?.HostContainer != null)
            {
                _activeTab.HostContainer.Visibility = Visibility.Visible;
            }
        }

        private void ShareToolbarButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsNewTab)
            {
                ShowToast(L.T("Toast_OpenWebForShare"));
                return;
            }
            DataTransferManager.ShowShareUI();
        }

        private void DataTransferManager_DataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            if (_activeTab != null && !_activeTab.IsNewTab && Uri.TryCreate(_activeTab.Url, UriKind.Absolute, out Uri uri))
            {
                DataPackage requestData = args.Request.Data;
                requestData.Properties.Title = _activeTab.Title;
                requestData.Properties.Description = L.T("Share_Description");
                requestData.SetWebLink(uri);
            }
        }

        private void MenuNewTab_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            CreateNewTab(initialUrl: null, selectImmediately: true);
        }

        private async void MenuNewWindow_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            await SpawnBrowserWindowAsync(inPrivate: false);
        }

        private async void MenuNewInPrivateWindow_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            await SpawnBrowserWindowAsync(inPrivate: true);
        }

        private async Task SpawnBrowserWindowAsync(bool inPrivate, string initialUrl = null)
        {
            CoreApplicationView newView = CoreApplication.CreateNewView();
            int newViewId = 0;

            await newView.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                bool isDark = inPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
                App.ConfigureTitleBarForCurrentView(isDark);

                var frame = new Frame();
                frame.Navigate(typeof(MainPage), new BrowserLaunchParams
                {
                    IsInPrivate = inPrivate,
                    InitialUrl = initialUrl
                });
                Window.Current.Content = frame;
                Window.Current.Activate();
                newViewId = ApplicationView.GetForCurrentView().Id;
            });

            if (newViewId != 0)
            {
                await ApplicationViewSwitcher.TryShowAsStandaloneAsync(newViewId);
            }
        }

        // =====================================================================
        // ZOOM (- 100% +) & FULL SCREEN
        // =====================================================================
        private async void ZoomOutButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            _activeTab.ZoomPercent = Math.Max(25, _activeTab.ZoomPercent - 10);
            ZoomResetButton.Content = $"{_activeTab.ZoomPercent}%";
            await ApplyTabZoomScriptAsync(_activeTab);
        }

        private async void ZoomInButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            _activeTab.ZoomPercent = Math.Min(500, _activeTab.ZoomPercent + 10);
            ZoomResetButton.Content = $"{_activeTab.ZoomPercent}%";
            await ApplyTabZoomScriptAsync(_activeTab);
        }

        private async void ZoomResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            _activeTab.ZoomPercent = 100;
            ZoomResetButton.Content = "100%";
            await ApplyTabZoomScriptAsync(_activeTab);
        }

        private async Task ApplyTabZoomScriptAsync(BrowserTabItem tab)
        {
            if (tab?.WebView?.CoreWebView2 == null || tab.IsNewTab) return;
            try
            {
                string pct = $"{tab.ZoomPercent}%";
                await tab.WebView.ExecuteScriptAsync($"if(document && document.documentElement) document.documentElement.style.zoom = '{pct}';");
            }
            catch { }
        }

        private void ToggleFullScreenButton_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            var view = ApplicationView.GetForCurrentView();
            if (view.IsFullScreenMode)
            {
                view.ExitFullScreenMode();
            }
            else
            {
                view.TryEnterFullScreenMode();
            }
        }

        // =====================================================================
        // FAVORITES, HISTORY, FIND ON PAGE, PRINT, PIN TO START, SETTINGS
        // =====================================================================
        private void MenuOpenFavorites_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            OpenHubSection(HubSectionKind.Favorites);
        }

        private void MenuOpenHistory_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            OpenHubSection(HubSectionKind.History);
        }

        private void MenuFindOnPage_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            ShowFindOnPageBar();
        }

        private void ShowFindOnPageBar()
        {
            FindOnPageBarBorder.Visibility = Visibility.Visible;
            FindQueryTextBox.Focus(FocusState.Programmatic);
            FindQueryTextBox.SelectAll();
        }

        private async void FindQueryTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            await ExecuteFindInPageAsync(backwards: false, resetSelection: true);
        }

        private async void FindQueryTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                bool shift = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
                await ExecuteFindInPageAsync(backwards: shift, resetSelection: false);
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CloseFindBar_Click(sender, e);
            }
        }

        private async void FindPrevious_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteFindInPageAsync(backwards: true, resetSelection: false);
        }

        private async void FindNext_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteFindInPageAsync(backwards: false, resetSelection: false);
        }

        private async Task ExecuteFindInPageAsync(bool backwards, bool resetSelection)
        {
            string term = FindQueryTextBox.Text;
            if (_activeTab == null || _activeTab.IsNewTab || _activeTab.WebView?.CoreWebView2 == null || string.IsNullOrEmpty(term))
            {
                FindStatusText.Text = string.Empty;
                return;
            }

            try
            {
                string escaped = term.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "").Replace("\n", "");
                string backBool = backwards ? "true" : "false";
                string resetCode = resetSelection ? "if(window.getSelection) window.getSelection().removeAllRanges();" : string.Empty;
                string js = $@"(function() {{
                    {resetCode}
                    var found = window.find('{escaped}', false, {backBool}, true, false, true, false);
                    return found ? 'FOUND' : 'NONE';
                }})();";
                string res = await _activeTab.WebView.ExecuteScriptAsync(js);
                FindStatusText.Text = (res != null && res.Contains("FOUND")) ? L.T("FindBar_MatchFound") : L.T("FindBar_NoMatches");
            }
            catch
            {
                FindStatusText.Text = string.Empty;
            }
        }

        private async void CloseFindBar_Click(object sender, RoutedEventArgs e)
        {
            FindOnPageBarBorder.Visibility = Visibility.Collapsed;
            FindStatusText.Text = string.Empty;
            if (_activeTab?.WebView?.CoreWebView2 != null && !_activeTab.IsNewTab)
            {
                try
                {
                    await _activeTab.WebView.ExecuteScriptAsync("if(window.getSelection) window.getSelection().removeAllRanges();");
                }
                catch { }
            }
        }

        private async void MenuPrint_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            if (_activeTab == null || _activeTab.IsNewTab || _activeTab.WebView?.CoreWebView2 == null)
            {
                ShowToast(L.T("Toast_OpenWebForPrint"));
                return;
            }

            try
            {
                _activeTab.WebView.CoreWebView2.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
            }
            catch
            {
                await _activeTab.WebView.ExecuteScriptAsync("window.print();");
            }
        }

        private async void MenuPinToStart_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            if (_activeTab == null || _activeTab.IsNewTab)
            {
                ShowToast(L.T("Toast_OpenWebForPin"));
                return;
            }

            try
            {
                string tileId = "KlyraTile_" + Math.Abs(_activeTab.Url.GetHashCode());
                string displayName = string.IsNullOrWhiteSpace(_activeTab.Title) ? "Klyra Spartan" : _activeTab.Title;
                var logoUri = new Uri("ms-appx:///Assets/Square150x150Logo.png");

                var tile = new SecondaryTile(
                    tileId,
                    displayName,
                    _activeTab.Url,
                    logoUri,
                    TileSize.Default);

                tile.VisualElements.ShowNameOnSquare150x150Logo = true;
                tile.VisualElements.BackgroundColor = Color.FromArgb(255, 0, 120, 215);

                bool pinned = await tile.RequestCreateAsync();
                if (pinned)
                {
                    ShowToast(L.T("Toast_PinnedToStart"));
                }
            }
            catch
            {
                ShowToast(L.T("Toast_PinToStartFailed"));
            }
        }

        private void MenuOpenDownloads_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            OpenHubSection(HubSectionKind.Downloads);
        }

        private void MenuOpenSettings_Click(object sender, RoutedEventArgs e)
        {
            MoreActionsFlyout.Hide();
            OpenSettingsDrawer();
        }

        private async void BrowserSettingsPane_ClearDataRequested(object sender, ClearBrowsingDataOptions opts)
        {
            if (opts == null) return;

            if (opts.ClearHistory)
            {
                await BrowserDataService.Instance.ClearHistoryAsync();
            }

            if (opts.ClearDownloads)
            {
                await BrowserDataService.Instance.ClearDownloadsAsync();
            }

            if (opts.ClearSetAside)
            {
                await BrowserDataService.Instance.ClearAllSetAsideGroupsAsync();
            }

            if (opts.ClearAutofill)
            {
                await AutofillService.Instance.ClearAllAsync();
            }

            var firstInitialized = Tabs.FirstOrDefault(t => t.WebView?.CoreWebView2?.Profile != null);
            if (firstInitialized != null && (opts.ClearCookies || opts.ClearCache))
            {
                try
                {
                    CoreWebView2BrowsingDataKinds kinds = 0;
                    if (opts.ClearCache)
                    {
                        kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
                    }
                    if (opts.ClearCookies)
                    {
                        kinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage;
                    }
                    if (kinds != 0)
                    {
                        await firstInitialized.WebView.CoreWebView2.Profile.ClearBrowsingDataAsync(kinds);
                    }
                }
                catch { }
            }

            ShowToast(L.T("Toast_BrowsingDataCleared"));
        }

        // =====================================================================
        // TOAST NOTIFICATIONS & GLOBAL KEYBOARD SHORTCUTS
        // =====================================================================
        private void ShowToast(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            BottomToastMessageText.Text = message;
            BottomToastBanner.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void DismissBottomToast_Click(object sender, RoutedEventArgs e)
        {
            _toastTimer.Stop();
            BottomToastBanner.Visibility = Visibility.Collapsed;
        }

        private async void CoreDispatcher_AcceleratorKeyActivated(CoreDispatcher sender, AcceleratorKeyEventArgs args)
        {
            if (args.EventType != CoreAcceleratorKeyEventType.KeyDown &&
                args.EventType != CoreAcceleratorKeyEventType.SystemKeyDown)
            {
                return;
            }

            bool ctrl = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            bool shift = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
            bool alt = (Window.Current.CoreWindow.GetKeyState(VirtualKey.Menu) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

            if (ctrl && !shift && !alt)
            {
                switch (args.VirtualKey)
                {
                    case VirtualKey.T:
                        args.Handled = true;
                        CreateNewTab(null, true);
                        break;
                    case VirtualKey.W:
                        args.Handled = true;
                        if (_activeTab != null) CloseTab(_activeTab);
                        break;
                    case VirtualKey.L:
                        args.Handled = true;
                        AddressTextBox.Focus(FocusState.Programmatic);
                        AddressTextBox.SelectAll();
                        break;
                    case VirtualKey.F:
                        args.Handled = true;
                        ShowFindOnPageBar();
                        break;
                    case VirtualKey.I:
                        args.Handled = true;
                        OpenHubSection(HubSectionKind.Favorites);
                        break;
                    case VirtualKey.H:
                        args.Handled = true;
                        OpenHubSection(HubSectionKind.History);
                        break;
                    case VirtualKey.J:
                        args.Handled = true;
                        OpenHubSection(HubSectionKind.Downloads);
                        break;
                    case VirtualKey.R:
                        args.Handled = true;
                        RefreshStopButton_Click(this, null);
                        break;
                    case VirtualKey.N:
                        args.Handled = true;
                        await SpawnBrowserWindowAsync(inPrivate: false);
                        break;
                }
            }
            else if (ctrl && shift && !alt && args.VirtualKey == VirtualKey.P)
            {
                args.Handled = true;
                await SpawnBrowserWindowAsync(inPrivate: true);
            }
            else if (ctrl && shift && !alt && args.VirtualKey == VirtualKey.T)
            {
                args.Handled = true;
                await ReopenMostRecentClosedTabAsync();
            }
            else if (ctrl && shift && !alt && args.VirtualKey == VirtualKey.R)
            {
                args.Handled = true;
                ReadingViewButton_Click(this, null);
            }
            else if (!ctrl && !shift && alt)
            {
                if (args.VirtualKey == VirtualKey.Left)
                {
                    args.Handled = true;
                    BackButton_Click(this, null);
                }
                else if (args.VirtualKey == VirtualKey.Right)
                {
                    args.Handled = true;
                    ForwardButton_Click(this, null);
                }
            }
            else if (!ctrl && !shift && !alt)
            {
                if (args.VirtualKey == VirtualKey.F5)
                {
                    args.Handled = true;
                    RefreshStopButton_Click(this, null);
                }
                else if (args.VirtualKey == VirtualKey.F11)
                {
                    args.Handled = true;
                    ToggleFullScreenButton_Click(this, null);
                }
            }
        }

        // =====================================================================
        // KLYRA ACCOUNT, AVATAR & AUTOFILL ORCHESTRATION
        // =====================================================================
        private void OnAutofillProfilesChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                string script = AutofillService.Instance.BuildPushProfilesScript();
                foreach (var tab in Tabs)
                {
                    if (!tab.IsNewTab && !tab.IsClosingAnimated && tab.WebView?.CoreWebView2 != null)
                    {
                        try { await tab.WebView.ExecuteScriptAsync(script); } catch { }
                    }
                }
                foreach (var popup in _openPopupWindows)
                {
                    if (popup.CoreWebView != null)
                    {
                        try { await popup.CoreWebView.ExecuteScriptAsync(script); } catch { }
                    }
                }
            });
        }

        private void HandleWebViewAutofillMessage(CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (_isInPrivate || !BrowserDataService.Instance.Settings.EnableFormAutofill) return;

            string raw = null;
            try
            {
                raw = args.TryGetWebMessageAsString();
            }
            catch { return; }

            if (string.IsNullOrWhiteSpace(raw) || !Windows.Data.Json.JsonObject.TryParse(raw, out var obj))
                return;

            string msgType = KlyraAccountService.GetOptionalString(obj, "type");
            if (msgType != "klyra_autofill_captured") return;

            var entryObj = KlyraAccountService.GetOptionalObject(obj, "entry");
            if (entryObj == null) return;

            var candidate = AutofillEntry.FromJson(entryObj);
            if (!candidate.HasAnyValue) return;

            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (AutofillService.Instance.ContainsEquivalent(candidate)) return;
                _pendingCapturedAutofill = candidate;
                AutofillPromptSummaryText.Text = L.F("Autofill_PromptFormat", candidate.PrimaryLabel);
                EdgeAutofillPromptBorder.Visibility = Visibility.Visible;
            });
        }

        private async void AcceptSaveAutofill_Click(object sender, RoutedEventArgs e)
        {
            EdgeAutofillPromptBorder.Visibility = Visibility.Collapsed;
            var toSave = _pendingCapturedAutofill;
            _pendingCapturedAutofill = null;
            if (toSave != null)
            {
                await AutofillService.Instance.AddOrMergeEntryAsync(toSave);
                ShowToast(L.T("Autofill_SavedToast"));
            }
        }

        private void DismissSaveAutofill_Click(object sender, RoutedEventArgs e)
        {
            _pendingCapturedAutofill = null;
            EdgeAutofillPromptBorder.Visibility = Visibility.Collapsed;
        }

        private void OnAccountOrSyncChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, RefreshAccountToolbarVisuals);
        }

        private void OnAccountSessionExpired(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                RefreshAccountToolbarVisuals();
                ShowToast(L.T("Toast_SessionExpired"));
            });
        }

        private async void RefreshAccountToolbarVisuals()
        {
            bool signedIn = KlyraAccountService.Instance.IsAuthenticated;
            KlyraUserProfile user = KlyraAccountService.Instance.CurrentUser;

            AccountContactGlyph.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;

            AccountFlyoutSignedOutPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
            AccountFlyoutSignedInPanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;

            if (signedIn && user != null)
            {
                string initials = user.Initials;
                AccountAvatarInitials.Text = initials;
                FlyoutAvatarInitialsText.Text = initials;
                FlyoutDisplayNameText.Text = string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName;
                FlyoutEmailText.Text = user.Email;
                FlyoutSyncStatusText.Text = KlyraSyncService.Instance.StatusSummary;
                FlyoutSyncProgressBar.Visibility = KlyraSyncService.Instance.IsSyncing ? Visibility.Visible : Visibility.Collapsed;
                ToolTipService.SetToolTip(AccountToolbarButton, $"{FlyoutDisplayNameText.Text} ({user.Email})");

                if (user.HasAvatar)
                {
                    if (_lastToolbarAvatarData != user.AvatarData || ToolbarAvatarImageBrush.ImageSource == null)
                    {
                        _lastToolbarAvatarData = user.AvatarData;
                        BitmapImage bmp = await AvatarImageHelper.DecodeAvatarDataUrlAsync(user.AvatarData);
                        if (bmp != null)
                        {
                            ToolbarAvatarImageBrush.ImageSource = bmp;
                            FlyoutAvatarImageBrush.ImageSource = bmp;
                            ToolbarAvatarPhotoEllipse.Visibility = Visibility.Visible;
                            AccountAvatarCircle.Visibility = Visibility.Collapsed;
                            FlyoutAvatarPhotoEllipse.Visibility = Visibility.Visible;
                            FlyoutAvatarFallbackGrid.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            ShowInitialsAvatarFallback();
                        }
                    }
                    else
                    {
                        ToolbarAvatarPhotoEllipse.Visibility = Visibility.Visible;
                        AccountAvatarCircle.Visibility = Visibility.Collapsed;
                        FlyoutAvatarPhotoEllipse.Visibility = Visibility.Visible;
                        FlyoutAvatarFallbackGrid.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    _lastToolbarAvatarData = null;
                    ToolbarAvatarImageBrush.ImageSource = null;
                    FlyoutAvatarImageBrush.ImageSource = null;
                    ShowInitialsAvatarFallback();
                }
            }
            else
            {
                _lastToolbarAvatarData = null;
                ToolbarAvatarPhotoEllipse.Visibility = Visibility.Collapsed;
                AccountAvatarCircle.Visibility = Visibility.Collapsed;
                ToolTipService.SetToolTip(AccountToolbarButton, L.T("Toolbar_SignInTooltip"));
            }
        }

        private void ShowInitialsAvatarFallback()
        {
            ToolbarAvatarPhotoEllipse.Visibility = Visibility.Collapsed;
            AccountAvatarCircle.Visibility = Visibility.Visible;
            FlyoutAvatarPhotoEllipse.Visibility = Visibility.Collapsed;
            FlyoutAvatarFallbackGrid.Visibility = Visibility.Visible;
        }

        private void FlyoutAvatarButton_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            FlyoutAvatarHoverOverlay.Opacity = 1.0;
        }

        private void FlyoutAvatarButton_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            FlyoutAvatarHoverOverlay.Opacity = 0.0;
        }

        private async void FlyoutChangeAvatar_Click(object sender, RoutedEventArgs e)
        {
            AccountProfileFlyout.Hide();
            try
            {
                StorageFile picked = await AvatarImageHelper.PickAvatarImageFileAsync();
                if (picked == null) return;

                ShowToast(L.T("Toast_UpdatingAvatar"));
                string dataUrl = await AvatarImageHelper.EncodeStorageFileToAvatarDataUrlAsync(picked);
                await KlyraAccountService.Instance.UpdateAvatarAsync(dataUrl);
                RefreshAccountToolbarVisuals();
                ShowToast(L.T("Toast_AvatarUpdated"));
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message);
            }
        }

        private void AccountToolbarButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshAccountToolbarVisuals();
        }

        private async void FlyoutSignInButton_Click(object sender, RoutedEventArgs e)
        {
            AccountProfileFlyout.Hide();
            await OpenKlyraAccountDialogAsync(KlyraDialogInitialMode.Login);
        }

        private async void FlyoutCreateAccountButton_Click(object sender, RoutedEventArgs e)
        {
            AccountProfileFlyout.Hide();
            await OpenKlyraAccountDialogAsync(KlyraDialogInitialMode.Register);
        }

        private async void FlyoutSyncNowButton_Click(object sender, RoutedEventArgs e)
        {
            await KlyraSyncService.Instance.SyncNowAsync();
            RefreshAccountToolbarVisuals();
        }

        private void FlyoutAccountSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            AccountProfileFlyout.Hide();
            OpenSettingsDrawer();
            BrowserSettingsPane.ScrollToTopAccountSection();
        }

        private async void FlyoutCheckUpdatesButton_Click(object sender, RoutedEventArgs e)
        {
            AccountProfileFlyout.Hide();
            ShowToast(L.T("Update_CheckingToast"));
            await CheckAndHandleAppUpdateAsync(isManualTrigger: true);
        }

        private void FlyoutSignOutButton_Click(object sender, RoutedEventArgs e)
        {
            AccountProfileFlyout.Hide();
            KlyraAccountService.Instance.SignOut();
            ShowToast(L.T("Toast_SignedOut"));
        }

        private async Task OpenKlyraAccountDialogAsync(KlyraDialogInitialMode mode)
        {
            if (_isAccountDialogOpen || _isUpdateDialogOpen) return;
            _isAccountDialogOpen = true;
            try
            {
                var dlg = new KlyraAccountDialog(mode);
                dlg.OpenUrlInBrowserRequested += (_, url) =>
                {
                    OpenUrlInNewTab(url, selectImmediately: true);
                };
                await dlg.ShowAsync();
                if (dlg.CompletedSuccessfully && KlyraAccountService.Instance.CurrentUser != null)
                {
                    ShowToast(L.F("Toast_ConnectedAs", KlyraAccountService.Instance.CurrentUser.DisplayName));
                }
            }
            finally
            {
                _isAccountDialogOpen = false;
            }
        }

        private async Task OpenSecurity2FaDialogAsync(KlyraSecurityUpdateResult secRes)
        {
            if (_isAccountDialogOpen || _isUpdateDialogOpen || secRes == null) return;
            _isAccountDialogOpen = true;
            try
            {
                var dlg = new KlyraAccountDialog(KlyraDialogInitialMode.SecurityEnable2Fa);
                dlg.ConfigureSecurity2FaChallenge(secRes.TempToken, secRes.MaskedEmail, secRes.Message);
                await dlg.ShowAsync();
                if (dlg.CompletedSuccessfully)
                {
                    ShowToast(L.T("Toast_2FaEnabled"));
                }
            }
            finally
            {
                _isAccountDialogOpen = false;
            }
        }

        // =====================================================================
        // REAL-TIME MULTI-LANGUAGE (i18n) & GITHUB RELEASES AUTO-UPDATER
        // =====================================================================
        private void OnGlobalLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                ApplyLocalization();
            });
        }

        public void ApplyLocalization()
        {
            // Top Title Bar & Tab Strip Tooltips
            ToolTipService.SetToolTip(ShowSetAsideButton, L.T("Tab_ShowSetAsideTooltip"));
            ToolTipService.SetToolTip(SweepCurrentTabsButton, L.T("Tab_SweepTabsTooltip"));
            ToolTipService.SetToolTip(TabScrollLeftButton, L.T("Tab_ScrollLeftTooltip"));
            ToolTipService.SetToolTip(TabScrollRightButton, L.T("Tab_ScrollRightTooltip"));
            ToolTipService.SetToolTip(NewTabPlusButton, L.T("Tab_NewTabTooltip"));
            ToolTipService.SetToolTip(RecentlyClosedChevronButton, L.T("Tab_RecentlyClosedTooltip"));

            RecentlyClosedHeaderText.Text = L.T("Tab_RecentlyClosedHeader");
            RecentlyClosedEmptyLabel.Text = L.T("Tab_RecentlyClosedEmpty");
            RecentlyClosedClearLabel.Text = L.T("Tab_ClearList");

            // Main Navigation Toolbar
            ToolTipService.SetToolTip(BackButton, L.T("Nav_BackTooltip"));
            ToolTipService.SetToolTip(ForwardButton, L.T("Nav_ForwardTooltip"));
            ToolTipService.SetToolTip(HomeButton, L.T("Nav_HomeTooltip"));
            ToolTipService.SetToolTip(SslBadgeButton, L.T("Ssl_ButtonTooltip"));
            AddressTextBox.PlaceholderText = L.T("Addr_Placeholder");
            ToolTipService.SetToolTip(ReadingViewButton, L.T("Toolbar_ReadingViewTooltip"));
            ToolTipService.SetToolTip(AddFavoriteStarButton, L.T("Toolbar_StarTooltip"));
            ToolTipService.SetToolTip(HubToolbarButton, L.T("Toolbar_HubTooltip"));
            ToolTipService.SetToolTip(WebNotesToolbarButton, L.T("Toolbar_WebNotesTooltip"));
            ToolTipService.SetToolTip(ShareToolbarButton, L.T("Toolbar_ShareTooltip"));
            ToolTipService.SetToolTip(MoreMenuButton, L.T("Toolbar_MoreTooltip"));

            // Star Flyout & Favorites Bar
            SaveAsFavoriteRadio.Content = L.T("FavFlyout_Favorites");
            SaveAsReadingListRadio.Content = L.T("FavFlyout_ReadingList");
            FavNameInput.Header = L.T("FavFlyout_NameHeader");
            FavFolderCombo.Header = L.T("FavFlyout_SaveInHeader");
            FavFolderDefaultItem.Content = L.T("FavFlyout_FolderFavorites");
            FavFolderBarItem.Content = L.T("FavFlyout_FolderBar");
            FavFolderWorkItem.Content = L.T("FavFlyout_FolderWork");
            FavShowOnBarCheck.Content = L.T("FavFlyout_ShowOnBar");
            FavFlyoutAddBtn.Content = L.T("Common_Add");
            FavFlyoutCancelBtn.Content = L.T("Common_Cancel");
            FavoritesBarEmptyHint.Text = L.T("FavBar_EmptyHint");

            // Account Flyout (Signed-Out & Signed-In)
            AccFlyoutSignedOutTitleText.Text = L.T("AccFlyout_SignOutTitle");
            AccFlyoutSignedOutDescText.Text = L.T("AccFlyout_SignOutDesc");
            FlyoutSignInBtn.Content = L.T("AccFlyout_SignInBtn");
            FlyoutCreateAccBtn.Content = L.T("AccFlyout_CreateBtn");
            FlyoutSignedOutCheckUpdatesLabel.Text = L.T("AccFlyout_CheckUpdates");
            ToolTipService.SetToolTip(FlyoutAvatarCircleButton, L.T("AccFlyout_ChangeAvatarTooltip"));
            FlyoutSyncNowLabel.Text = L.T("AccFlyout_SyncNow");
            FlyoutAccountSettingsLabel.Text = L.T("AccFlyout_AccountSettings");
            FlyoutSignedInCheckUpdatesLabel.Text = L.T("AccFlyout_CheckUpdates");
            FlyoutSignOutLabel.Text = L.T("AccFlyout_SignOut");

            // '...' More Menu
            MenuNewTabLabel.Text = L.T("Menu_NewTab");
            MenuNewWindowLabel.Text = L.T("Menu_NewWindow");
            MenuNewInPrivateLabel.Text = L.T("Menu_NewInPrivate");
            MenuZoomLabel.Text = L.T("Menu_Zoom");
            ToolTipService.SetToolTip(ZoomOutBtn, L.T("Menu_ZoomOutTooltip"));
            ToolTipService.SetToolTip(ZoomResetButton, L.T("Menu_ZoomResetTooltip"));
            ToolTipService.SetToolTip(ZoomInBtn, L.T("Menu_ZoomInTooltip"));
            ToolTipService.SetToolTip(FullScreenMenuBtn, L.T("Menu_FullScreenTooltip"));
            MenuFavoritesLabel.Text = L.T("Menu_Favorites");
            MenuHistoryLabel.Text = L.T("Menu_History");
            MenuFindLabel.Text = L.T("Menu_FindOnPage");
            MenuPrintLabel.Text = L.T("Menu_Print");
            MenuPinStartLabel.Text = L.T("Menu_PinToStart");
            MenuDownloadsLabel.Text = L.T("Menu_Downloads");
            MenuSettingsLabel.Text = L.T("Menu_Settings");

            // Reading View & Find on Page Bars
            ReadingBarTitleText.Text = L.T("ReadingBar_Title");
            ReadingBarThemeLabel.Text = L.T("ReadingBar_ThemeLabel");
            ReadingLightBtn.Content = L.T("ReadingBar_Light");
            ReadingPaperBtn.Content = L.T("ReadingBar_Paper");
            ReadingDarkBtn.Content = L.T("ReadingBar_Dark");
            ReadingBarTextSizeLabel.Text = L.T("ReadingBar_TextSize");
            ExitReadingViewBtn.Content = L.T("ReadingBar_Exit");

            FindQueryTextBox.PlaceholderText = L.T("FindBar_Placeholder");
            ToolTipService.SetToolTip(FindPrevBtn, L.T("FindBar_PrevTooltip"));
            ToolTipService.SetToolTip(FindNextBtn, L.T("FindBar_NextTooltip"));
            ToolTipService.SetToolTip(CloseFindBarBtn, L.T("FindBar_CloseTooltip"));

            // Permission, Autofill, and Classic Download Bottom Bars
            PermAllowBtn.Content = L.T("Common_Yes");
            PermDenyBtn.Content = L.T("Common_No");
            ToolTipService.SetToolTip(PermCloseBtn, L.T("Common_Close"));

            AutofillAcceptBtn.Content = L.T("Common_Save");
            AutofillDismissBtn.Content = L.T("Autofill_NotNow");
            if (_pendingCapturedAutofill != null)
            {
                AutofillPromptSummaryText.Text = L.F("Autofill_PromptFormat", _pendingCapturedAutofill.PrimaryLabel);
            }
            else
            {
                AutofillPromptSummaryText.Text = L.T("Autofill_PromptDefault");
            }

            DownloadRunBtn.Content = L.T("Dl_Run");
            DownloadSaveBtn.Content = L.T("Dl_Save");
            DownloadSaveAsBtn.Content = L.T("Dl_SaveAs");
            DownloadDecisionCancelBtn.Content = L.T("Common_Cancel");
            DownloadOpenFileButton.Content = L.T("Dl_Open");
            DownloadOpenFolderButton.Content = L.T("Dl_OpenFolder");
            DownloadViewAllBtn.Content = L.T("Dl_ViewDownloads");
            DownloadAbortActiveButton.Content = L.T("Common_Cancel");
            ToolTipService.SetToolTip(DismissDownloadBarBtn, L.T("Dl_DismissTooltip"));

            // Refresh open tabs, downloads, active bar, account toolbar, and window caption
            foreach (var tab in Tabs)
            {
                tab.RefreshLocalizedLabels(_isInPrivate);
                if (tab.HasErrorOverlayVisible && !tab.IsNewTab)
                {
                    if (tab.Url != null && tab.Url.StartsWith("about:blocked", StringComparison.OrdinalIgnoreCase))
                        tab.Title = L.T("Err_BlockedTabTitle");
                }
            }

            foreach (var closed in BrowserDataService.Instance.RecentlyClosedTabs)
            {
                closed.RefreshRelativeTime();
            }

            if (_activeBarDownload != null)
            {
                RefreshBottomDownloadBarVisuals();
            }

            RefreshAccountToolbarVisuals();
            SyncToolbarFromActiveTab();
            UpdateWindowCaption();
        }

        private async Task CheckAndHandleAppUpdateAsync(bool isManualTrigger)
        {
            AppUpdateCheckOutcome outcome;
            try
            {
                outcome = await AppUpdateService.Instance.CheckForUpdateAsync();
            }
            catch
            {
                if (isManualTrigger)
                {
                    await ShowWindows10UpdateNoticeAsync(L.T("Update_CheckFailedBody"));
                }
                return;
            }

            if (outcome == null) return;

            if (outcome.Status == AppUpdateCheckStatus.UpdateAvailable && outcome.LatestRelease != null)
            {
                _remindLaterUpdateTimer?.Stop();
                _snoozedReleaseInfo = outcome.LatestRelease;
                await PresentUpdateDialogAsync(outcome.CurrentVersionString, outcome.LatestRelease);
            }
            else if (isManualTrigger)
            {
                if (outcome.Status == AppUpdateCheckStatus.NetworkError)
                {
                    await ShowWindows10UpdateNoticeAsync(L.T("Update_CheckFailedBody"));
                }
                else
                {
                    // Already up to date OR repository has no published releases yet -> friendly Windows 10 confirmation!
                    string ver = !string.IsNullOrWhiteSpace(outcome.CurrentVersionString)
                        ? outcome.CurrentVersionString
                        : AppUpdateService.GetCurrentInstalledVersionString();
                    await ShowWindows10UpdateNoticeAsync(L.F("Update_AlreadyUpToDateBody", ver));
                }
            }
        }

        private async Task PresentUpdateDialogAsync(string currentVersionStr, AppReleaseInfo release)
        {
            if (release == null || _isUpdateDialogOpen || _isAccountDialogOpen) return;

            _isUpdateDialogOpen = true;
            try
            {
                var dlg = new AppUpdateDialog(currentVersionStr, release);
                await dlg.ShowAsync();

                if (!string.IsNullOrWhiteSpace(dlg.NavigateReleaseUrlRequested))
                {
                    OpenUrlInNewTab(dlg.NavigateReleaseUrlRequested, selectImmediately: true);
                }
                else if (dlg.RemindMeLaterRequested)
                {
                    // Exact 15-minute snooze before automatically re-prompting the update dialog
                    _snoozedReleaseInfo = release;
                    _remindLaterUpdateTimer.Stop();
                    _remindLaterUpdateTimer.Start();
                }
                else
                {
                    _remindLaterUpdateTimer.Stop();
                    _snoozedReleaseInfo = null;
                }
            }
            catch
            {
                // Safely ignore if another ContentDialog was concurrently active on this XamlRoot
            }
            finally
            {
                _isUpdateDialogOpen = false;
            }
        }

        private async Task ShowWindows10UpdateNoticeAsync(string bodyMessage)
        {
            if (string.IsNullOrWhiteSpace(bodyMessage)) return;

            if (_isAccountDialogOpen || _isUpdateDialogOpen)
            {
                ShowToast(bodyMessage);
                return;
            }

            _isUpdateDialogOpen = true;
            try
            {
                bool isDark = _isInPrivate || BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
                var contentPanel = new StackPanel { Spacing = 10, MinWidth = 340 };
                contentPanel.Children.Add(new TextBlock
                {
                    Text = bodyMessage,
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap
                });

                var infoDlg = new ContentDialog
                {
                    Title = L.T("Update_AlreadyUpToDateTitle"),
                    Content = contentPanel,
                    PrimaryButtonText = L.T("Common_OK"),
                    DefaultButton = ContentDialogButton.Primary,
                    CornerRadius = new CornerRadius(0),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215)),
                    BorderThickness = new Thickness(1),
                    RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light
                };

                await infoDlg.ShowAsync();
            }
            catch
            {
                ShowToast(bodyMessage);
            }
            finally
            {
                _isUpdateDialogOpen = false;
            }
        }
    }
}
