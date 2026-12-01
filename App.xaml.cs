using System;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered
{
    sealed partial class App : Application
    {
        public App()
        {
            this.InitializeComponent();
            this.Suspending += OnSuspending;
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            await BrowserDataService.Instance.InitializeAsync();
            LocalizationService.Instance.ApplyLanguagePreference(BrowserDataService.Instance.Settings.AppLanguage, notify: false);
            await AutofillService.Instance.InitializeAsync();
            KlyraSyncService.Instance.AttachListeners();
            _ = KlyraAccountService.Instance.InitializeAndRestoreSessionAsync();

            ConfigureTitleBarForCurrentView(BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark);

            Frame rootFrame = Window.Current.Content as Frame;

            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = rootFrame;
            }

            if (e.PrelaunchActivated == false)
            {
                var launchParams = new BrowserLaunchParams
                {
                    InitialUrl = !string.IsNullOrWhiteSpace(e.Arguments) ? e.Arguments : null,
                    IsInPrivate = false
                };

                if (rootFrame.Content == null)
                {
                    rootFrame.Navigate(typeof(MainPage), launchParams);
                }
                else if (!string.IsNullOrWhiteSpace(e.Arguments) && rootFrame.Content is MainPage existingPage)
                {
                    existingPage.OpenUrlInNewTab(e.Arguments, true);
                }

                Window.Current.Activate();
            }
        }

        public static void ConfigureTitleBarForCurrentView(bool isDark)
        {
            var coreTitleBar = CoreApplication.GetCurrentView().TitleBar;
            coreTitleBar.ExtendViewIntoTitleBar = true;

            var titleBar = ApplicationView.GetForCurrentView().TitleBar;
            Color fg = isDark ? Colors.White : Color.FromArgb(255, 31, 31, 31);
            Color fgInactive = isDark ? Color.FromArgb(160, 255, 255, 255) : Color.FromArgb(160, 31, 31, 31);
            Color hoverBg = isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0);
            Color pressedBg = isDark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(56, 0, 0, 0);

            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonForegroundColor = fg;
            titleBar.ButtonInactiveForegroundColor = fgInactive;
            titleBar.ButtonHoverBackgroundColor = hoverBg;
            titleBar.ButtonHoverForegroundColor = fg;
            titleBar.ButtonPressedBackgroundColor = pressedBg;
            titleBar.ButtonPressedForegroundColor = fg;
        }

        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                await BrowserDataService.Instance.FlushAllAsync();
            }
            finally
            {
                deferral.Complete();
            }
        }
    }
}
