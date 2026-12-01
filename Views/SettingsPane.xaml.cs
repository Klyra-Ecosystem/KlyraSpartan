using System;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Models;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Views
{
    public sealed class ClearBrowsingDataOptions
    {
        public bool ClearHistory { get; set; }
        public bool ClearCookies { get; set; }
        public bool ClearCache { get; set; }
        public bool ClearDownloads { get; set; }
        public bool ClearSetAside { get; set; }
        public bool ClearAutofill { get; set; }
    }

    public sealed partial class SettingsPane : UserControl
    {
        private bool _isSyncingControls;
        private bool _pendingTwoFactorTarget;
        private string _lastRenderedAvatarData;

        public event EventHandler CloseRequested;
        public event EventHandler<ClearBrowsingDataOptions> ClearDataRequested;
        public event EventHandler<KlyraDialogInitialMode> OpenAccountDialogRequested;
        public event EventHandler<KlyraSecurityUpdateResult> Security2FaVerificationRequested;
        public event EventHandler<string> NavigateUrlRequested;

        public SettingsPane()
        {
            this.InitializeComponent();

            AutofillEntriesItemsControl.ItemsSource = AutofillService.Instance.Entries;

            KlyraAccountService.Instance.AuthStateChanged += OnAccountOrSyncStateChanged;
            KlyraSyncService.Instance.SyncStatusChanged += OnAccountOrSyncStateChanged;
            AutofillService.Instance.AutofillChanged += OnAutofillChanged;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Unloaded += SettingsPane_Unloaded;

            ApplyLocalization();
            LoadCurrentSettingsToControls();
        }

        private void SettingsPane_Unloaded(object sender, RoutedEventArgs e)
        {
            KlyraAccountService.Instance.AuthStateChanged -= OnAccountOrSyncStateChanged;
            KlyraSyncService.Instance.SyncStatusChanged -= OnAccountOrSyncStateChanged;
            AutofillService.Instance.AutofillChanged -= OnAutofillChanged;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                ApplyLocalization();
                LoadCurrentSettingsToControls();
            });
        }

        public void ApplyLocalization()
        {
            bool prevSyncing = _isSyncingControls;
            _isSyncingControls = true;
            try
            {
                SettingsHeaderTitleText.Text = L.T("Set_Header");
                ToolTipService.SetToolTip(CloseSettingsHeaderButton, L.T("Set_CloseTooltip"));

                AccountSectionHeaderText.Text = L.T("Set_AccSection");
                AccountSignedOutDescText.Text = L.T("Set_AccSignedOutDesc");
                SignInSettingsBtn.Content = L.T("Set_SignInBtn");
                RegisterSettingsBtn.Content = L.T("Set_CreateAccBtn");

                ToolTipService.SetToolTip(SettingsAvatarCircleButton, L.T("AccFlyout_ChangeAvatarTooltip"));
                ChangeAvatarLinkButton.Content = L.T("Set_ChangePhotoLink");
                RemoveAvatarLinkButton.Content = L.T("Set_RemovePhotoLink");
                SyncNowLinkButton.Content = L.T("AccFlyout_SyncNow");

                string onTxt = L.T("Common_On");
                string offTxt = L.T("Common_Off");

                SyncMasterToggle.Header = L.T("Set_SyncMasterHeader");
                SyncMasterToggle.OnContent = onTxt;
                SyncMasterToggle.OffContent = offTxt;

                SyncHistoryAutofillToggle.Header = L.T("Set_SyncHistHeader");
                SyncHistoryAutofillToggle.OnContent = onTxt;
                SyncHistoryAutofillToggle.OffContent = offTxt;

                RecoveryEmailLabelText.Text = L.T("Set_RecoveryEmailLabel");
                ChangeRecoveryLinkButton.Content = L.T("Set_ChangeLink");
                RecoveryEmailInput.Header = L.T("Set_NewRecoveryHeader");
                RecoveryCurrentPwdBox.Header = L.T("Set_CurrentPwdRequired");
                RecoveryCurrentPwdBox.PlaceholderText = L.T("Set_CurrentPwdPlaceholder");
                SaveRecoveryBtn.Content = L.T("Common_Save");
                CancelRecoveryBtn.Content = L.T("Common_Cancel");

                TwoFactorToggle.Header = L.T("Set_2FaHeader");
                TwoFactorToggle.OnContent = onTxt;
                TwoFactorToggle.OffContent = offTxt;
                TwoFactorCurrentPwdBox.PlaceholderText = L.T("Set_CurrentPwdPlaceholder");
                Confirm2FaBtn.Content = L.T("Set_ConfirmBtn");
                Cancel2FaChangeBtn.Content = L.T("Common_Cancel");

                OpenWebPortalLinkButton.Content = L.T("Set_ManagePortal");
                SignOutSettingsBtn.Content = L.T("AccFlyout_SignOut");
                ClearCloudDataBtn.Content = L.T("Set_ClearCloudBtn");
                DeleteAccountBtn.Content = L.T("Set_DeleteAccBtn");

                ClearCloudWarnText.Text = L.T("Set_ClearCloudWarn");
                ClearCloudConfirmTextBox.Header = L.T("Set_TypeYesClearHeader");
                ConfirmClearCloudButton.Content = L.T("Set_ConfirmClearCloudBtn");
                CancelClearCloudBtn.Content = L.T("Common_Cancel");

                DeleteAccountWarnText.Text = L.T("Set_DeleteAccWarn");
                DeleteAccountConfirmTextBox.Header = L.T("Set_TypeYesDeleteHeader");
                ConfirmPermanentDeleteButton.Content = L.T("Set_ConfirmDeleteBtn");
                CancelDeleteAccountBtn.Content = L.T("Common_Cancel");

                LanguageHeaderText.Text = L.T("Set_LanguageHeader");
                LangSystemItem.Content = L.T("Set_Lang_System");
                LangPtBrItem.Content = L.T("Set_Lang_PtBr");
                LangEnUsItem.Content = L.T("Set_Lang_EnUs");
                LangEsEsItem.Content = L.T("Set_Lang_EsEs");

                ThemeHeaderText.Text = L.T("Set_ThemeHeader");
                ThemeLightItem.Content = L.T("Set_ThemeLight");
                ThemeDarkItem.Content = L.T("Set_ThemeDark");

                OpenWithHeaderText.Text = L.T("Set_OpenWithHeader");
                OpenNewTabItem.Content = L.T("Set_OpenNewTab");
                OpenHomePageItem.Content = L.T("Set_OpenHomePage");

                ShowHomeButtonToggle.Header = L.T("Set_ShowHomeToggle");
                ShowHomeButtonToggle.OnContent = onTxt;
                ShowHomeButtonToggle.OffContent = offTxt;
                SaveHomePageBtn.Content = L.T("Common_Save");

                ShowFavoritesBarToggle.Header = L.T("Set_ShowFavBarToggle");
                ShowFavoritesBarToggle.OnContent = onTxt;
                ShowFavoritesBarToggle.OffContent = offTxt;

                AutofillSectionHeaderText.Text = L.T("Set_AutofillSection");
                EnableFormAutofillToggle.Header = L.T("Set_AutofillToggle");
                EnableFormAutofillToggle.OnContent = onTxt;
                EnableFormAutofillToggle.OffContent = offTxt;
                ManageAutofillBtn.Content = L.T("Set_ManageAutofillBtn");
                AddAutofillProfileLink.Content = L.T("Set_AddProfileLink");
                DeleteAllAutofillLink.Content = L.T("Set_DeleteAllLink");
                AfNameInput.Header = L.T("Set_AfName");
                AfEmailInput.Header = L.T("Set_AfEmail");
                AfPhoneInput.Header = L.T("Set_AfPhone");
                AfAddressInput.Header = L.T("Set_AfAddress");
                AfPostalInput.Header = L.T("Set_AfPostal");
                SaveAfEntryBtn.Content = L.T("Common_Save");
                CancelAfEntryBtn.Content = L.T("Common_Cancel");
                AutofillEmptyHintText.Text = L.T("Set_AfEmpty");

                SearchEngineHeaderText.Text = L.T("Set_SearchEngineHeader");
                SearchEngineBingItem.Content = L.T("Set_BingDefault");

                ClearDataSectionHeaderText.Text = L.T("Set_ClearDataSection");
                ToggleClearOptionsButton.Content = L.T("Set_ChooseWhatToClear");
                ClearHistoryCheck.Content = L.T("Set_ChkHistory");
                ClearCookiesCheck.Content = L.T("Set_ChkCookies");
                ClearCacheCheck.Content = L.T("Set_ChkCache");
                ClearDownloadsCheck.Content = L.T("Set_ChkDownloads");
                ClearSetAsideCheck.Content = L.T("Set_ChkSetAside");
                ClearAutofillCheck.Content = L.T("Set_ChkAutofill");
                ExecuteClearButton.Content = L.T("Set_ClearBtn");
                ClearStatusText.Text = L.T("Set_AllClean");

                AboutSectionHeaderText.Text = L.T("Set_AboutHeader");
                AboutVersionText.Text = $"Klyra Spartan {AppUpdateService.GetCurrentInstalledVersionString()}";
                AboutDescriptionText.Text = L.T("Set_AboutDesc");
            }
            finally
            {
                _isSyncingControls = prevSyncing;
            }
        }

        private void OnAccountOrSyncStateChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, RefreshAccountSection);
        }

        private void OnAutofillChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, RefreshAutofillEmptyState);
        }

        public void ScrollToTopAccountSection()
        {
            SettingsScrollViewer?.ChangeView(0, 0, null);
        }

        public void LoadCurrentSettingsToControls()
        {
            _isSyncingControls = true;
            BrowserSettings s = BrowserDataService.Instance.Settings;

            string langPref = LocalizationService.NormalizePreferenceCode(s.AppLanguage);
            if (langPref == LocalizationService.LangPtBr) LanguageComboBox.SelectedIndex = 1;
            else if (langPref == LocalizationService.LangEnUs) LanguageComboBox.SelectedIndex = 2;
            else if (langPref == LocalizationService.LangEsEs) LanguageComboBox.SelectedIndex = 3;
            else LanguageComboBox.SelectedIndex = 0;

            ThemeComboBox.SelectedIndex = s.Theme == AppThemeMode.Dark ? 1 : 0;
            OpenWithComboBox.SelectedIndex = s.OpenWith == StartupOpenMode.HomePage ? 1 : 0;
            ShowHomeButtonToggle.IsOn = s.ShowHomeButton;
            HomePageUrlBox.Text = s.HomePageUrl ?? "https://www.bing.com";
            ShowFavoritesBarToggle.IsOn = s.ShowFavoritesBar;
            EnableFormAutofillToggle.IsOn = s.EnableFormAutofill;
            SearchEngineComboBox.SelectedIndex = (int)s.SearchEngine;
            ClearStatusText.Visibility = Visibility.Collapsed;
            AccountSecurityFeedbackText.Visibility = Visibility.Collapsed;
            RecoveryEditPanel.Visibility = Visibility.Collapsed;
            TwoFactorConfirmPanel.Visibility = Visibility.Collapsed;
            ClearCloudSyncConfirmPanel.Visibility = Visibility.Collapsed;
            ClearCloudConfirmTextBox.Text = string.Empty;
            ConfirmClearCloudButton.IsEnabled = false;
            DeleteAccountConfirmPanel.Visibility = Visibility.Collapsed;
            DeleteAccountConfirmTextBox.Text = string.Empty;
            ConfirmPermanentDeleteButton.IsEnabled = false;
            _isSyncingControls = false;

            RefreshAccountSection();
            RefreshAutofillEmptyState();
        }

        private async void RefreshAccountSection()
        {
            _isSyncingControls = true;
            try
            {
                bool loggedIn = KlyraAccountService.Instance.IsAuthenticated;
                AccountSignedOutCard.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
                AccountSignedInPanel.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;

                if (loggedIn && KlyraAccountService.Instance.CurrentUser != null)
                {
                    KlyraUserProfile user = KlyraAccountService.Instance.CurrentUser;
                    SettingsAvatarInitialsText.Text = user.Initials;
                    SettingsProfileNameText.Text = string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName;
                    SettingsProfileEmailText.Text = user.Email;
                    CurrentRecoveryEmailText.Text = string.IsNullOrWhiteSpace(user.RecoveryEmail)
                        ? L.T("Set_NoneConfigured")
                        : user.RecoveryEmail;

                    SyncMasterToggle.IsOn = BrowserDataService.Instance.Settings.SyncEnabled;
                    SyncHistoryAutofillToggle.IsOn = BrowserDataService.Instance.Settings.SyncHistoryAndAutofillEnabled;
                    SyncHistoryAutofillToggle.IsEnabled = BrowserDataService.Instance.Settings.SyncEnabled;
                    TwoFactorToggle.IsOn = user.TwoFactorEnabled;
                    RemoveAvatarLinkButton.Visibility = user.HasAvatar ? Visibility.Visible : Visibility.Collapsed;

                    bool syncing = KlyraSyncService.Instance.IsSyncing;
                    SettingsSyncProgressBar.Visibility = syncing ? Visibility.Visible : Visibility.Collapsed;
                    SettingsSyncStatusText.Text = KlyraSyncService.Instance.StatusSummary;
                    SyncNowLinkButton.IsEnabled = !syncing && BrowserDataService.Instance.Settings.SyncEnabled;

                    if (user.HasAvatar)
                    {
                        if (_lastRenderedAvatarData != user.AvatarData || SettingsAvatarImageBrush.ImageSource == null)
                        {
                            _lastRenderedAvatarData = user.AvatarData;
                            BitmapImage bmp = await AvatarImageHelper.DecodeAvatarDataUrlAsync(user.AvatarData);
                            if (bmp != null)
                            {
                                SettingsAvatarImageBrush.ImageSource = bmp;
                                SettingsAvatarPhotoEllipse.Visibility = Visibility.Visible;
                                SettingsAvatarFallbackGrid.Visibility = Visibility.Collapsed;
                            }
                            else
                            {
                                SettingsAvatarPhotoEllipse.Visibility = Visibility.Collapsed;
                                SettingsAvatarFallbackGrid.Visibility = Visibility.Visible;
                            }
                        }
                        else
                        {
                            SettingsAvatarPhotoEllipse.Visibility = Visibility.Visible;
                            SettingsAvatarFallbackGrid.Visibility = Visibility.Collapsed;
                        }
                    }
                    else
                    {
                        _lastRenderedAvatarData = null;
                        SettingsAvatarImageBrush.ImageSource = null;
                        SettingsAvatarPhotoEllipse.Visibility = Visibility.Collapsed;
                        SettingsAvatarFallbackGrid.Visibility = Visibility.Visible;
                    }
                }
            }
            finally
            {
                _isSyncingControls = false;
            }
        }

        private void RefreshAutofillEmptyState()
        {
            AutofillEmptyHintText.Visibility = AutofillService.Instance.Entries.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void ShowAccountFeedback(string text, bool isError)
        {
            AccountSecurityFeedbackText.Text = text ?? string.Empty;
            AccountSecurityFeedbackText.Foreground = new SolidColorBrush(
                isError ? Color.FromArgb(255, 197, 15, 31) : Color.FromArgb(255, 16, 124, 16));
            AccountSecurityFeedbackText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // =====================================================================
        // AVATAR UPLOAD & REMOVAL
        // =====================================================================
        private void SettingsAvatarButton_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            SettingsAvatarHoverOverlay.Opacity = 1.0;
        }

        private void SettingsAvatarButton_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            SettingsAvatarHoverOverlay.Opacity = 0.0;
        }

        private async void ChangeAvatarSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                StorageFile picked = await AvatarImageHelper.PickAvatarImageFileAsync();
                if (picked == null) return;

                ShowAccountFeedback(L.T("Set_UploadingAvatar"), isError: false);
                string dataUrl = await AvatarImageHelper.EncodeStorageFileToAvatarDataUrlAsync(picked);
                await KlyraAccountService.Instance.UpdateAvatarAsync(dataUrl);
                RefreshAccountSection();
                ShowAccountFeedback(L.T("Set_AvatarUpdated"), isError: false);
            }
            catch (Exception ex)
            {
                ShowAccountFeedback(ex.Message, isError: true);
            }
        }

        private async void RemoveAvatarSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await KlyraAccountService.Instance.UpdateAvatarAsync(null);
                RefreshAccountSection();
                ShowAccountFeedback(L.T("Set_AvatarRemoved"), isError: false);
            }
            catch (Exception ex)
            {
                ShowAccountFeedback(ex.Message, isError: true);
            }
        }

        // =====================================================================
        // ACCOUNT & SYNC ACTIONS
        // =====================================================================
        private void SignInSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenAccountDialogRequested?.Invoke(this, KlyraDialogInitialMode.Login);
        }

        private void RegisterSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenAccountDialogRequested?.Invoke(this, KlyraDialogInitialMode.Register);
        }

        private async void SyncNowLinkButton_Click(object sender, RoutedEventArgs e)
        {
            await KlyraSyncService.Instance.SyncNowAsync();
            LoadCurrentSettingsToControls();
        }

        private async void SyncMasterToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingControls) return;
            BrowserDataService.Instance.Settings.SyncEnabled = SyncMasterToggle.IsOn;
            SyncHistoryAutofillToggle.IsEnabled = SyncMasterToggle.IsOn;
            await BrowserDataService.Instance.SaveSettingsAsync();
            RefreshAccountSection();

            if (SyncMasterToggle.IsOn && KlyraAccountService.Instance.IsAuthenticated)
            {
                await KlyraSyncService.Instance.SyncNowAsync();
            }
        }

        private async void SyncHistoryAutofillToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingControls) return;
            BrowserDataService.Instance.Settings.SyncHistoryAndAutofillEnabled = SyncHistoryAutofillToggle.IsOn;
            await BrowserDataService.Instance.SaveSettingsAsync();

            if (SyncHistoryAutofillToggle.IsOn &&
                BrowserDataService.Instance.Settings.SyncEnabled &&
                KlyraAccountService.Instance.IsAuthenticated)
            {
                await KlyraSyncService.Instance.SyncNowAsync();
            }
        }

        private void ToggleRecoveryEdit_Click(object sender, RoutedEventArgs e)
        {
            bool open = RecoveryEditPanel.Visibility != Visibility.Visible;
            RecoveryEditPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open)
            {
                RecoveryEmailInput.Text = KlyraAccountService.Instance.CurrentUser?.RecoveryEmail ?? string.Empty;
                RecoveryCurrentPwdBox.Password = string.Empty;
                AccountSecurityFeedbackText.Visibility = Visibility.Collapsed;
            }
        }

        private void CancelRecoveryEdit_Click(object sender, RoutedEventArgs e)
        {
            RecoveryEditPanel.Visibility = Visibility.Collapsed;
            RecoveryCurrentPwdBox.Password = string.Empty;
        }

        private async void SaveRecoveryEmail_Click(object sender, RoutedEventArgs e)
        {
            string pwd = RecoveryCurrentPwdBox.Password;
            if (string.IsNullOrEmpty(pwd))
            {
                ShowAccountFeedback(L.T("Set_EnterPwdRecovery"), isError: true);
                return;
            }

            try
            {
                await KlyraAccountService.Instance.UpdateRecoveryEmailAsync(pwd, RecoveryEmailInput.Text?.Trim());
                RecoveryCurrentPwdBox.Password = string.Empty;
                RecoveryEditPanel.Visibility = Visibility.Collapsed;
                RefreshAccountSection();
                ShowAccountFeedback(L.T("Set_RecoveryUpdated"), isError: false);
            }
            catch (Exception ex)
            {
                ShowAccountFeedback(ex.Message, isError: true);
            }
        }

        private void TwoFactorToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingControls) return;

            _pendingTwoFactorTarget = TwoFactorToggle.IsOn;
            TwoFactorPromptLabel.Text = _pendingTwoFactorTarget
                ? L.T("Set_2FaEnablePrompt")
                : L.T("Set_2FaDisablePrompt");
            TwoFactorCurrentPwdBox.Password = string.Empty;
            TwoFactorConfirmPanel.Visibility = Visibility.Visible;
            AccountSecurityFeedbackText.Visibility = Visibility.Collapsed;
        }

        private void CancelTwoFactorChange_Click(object sender, RoutedEventArgs e)
        {
            TwoFactorConfirmPanel.Visibility = Visibility.Collapsed;
            TwoFactorCurrentPwdBox.Password = string.Empty;
            RefreshAccountSection();
        }

        private async void ConfirmTwoFactorChange_Click(object sender, RoutedEventArgs e)
        {
            string pwd = TwoFactorCurrentPwdBox.Password;
            if (string.IsNullOrEmpty(pwd))
            {
                ShowAccountFeedback(L.T("Set_EnterPwdConfirm"), isError: true);
                return;
            }

            try
            {
                KlyraSecurityUpdateResult res = await KlyraAccountService.Instance.SetTwoFactorEnabledAsync(pwd, _pendingTwoFactorTarget);
                TwoFactorCurrentPwdBox.Password = string.Empty;
                TwoFactorConfirmPanel.Visibility = Visibility.Collapsed;

                if (res.Requires2Fa && !string.IsNullOrEmpty(res.TempToken))
                {
                    RefreshAccountSection();
                    Security2FaVerificationRequested?.Invoke(this, res);
                }
                else
                {
                    RefreshAccountSection();
                    ShowAccountFeedback(
                        _pendingTwoFactorTarget ? L.T("Set_2FaEnabledMsg") : L.T("Set_2FaDisabledMsg"),
                        isError: false);
                }
            }
            catch (Exception ex)
            {
                RefreshAccountSection();
                ShowAccountFeedback(ex.Message, isError: true);
            }
        }

        private void OpenWebPortal_Click(object sender, RoutedEventArgs e)
        {
            NavigateUrlRequested?.Invoke(this, KlyraAccountService.BaseWorkerUrl);
        }

        private void SignOutButton_Click(object sender, RoutedEventArgs e)
        {
            KlyraAccountService.Instance.SignOut();
            RefreshAccountSection();
        }

        private void PromptClearCloudSync_Click(object sender, RoutedEventArgs e)
        {
            bool willShow = ClearCloudSyncConfirmPanel.Visibility != Visibility.Visible;
            DeleteAccountConfirmPanel.Visibility = Visibility.Collapsed;
            DeleteAccountConfirmTextBox.Text = string.Empty;
            ConfirmPermanentDeleteButton.IsEnabled = false;

            ClearCloudConfirmTextBox.Text = string.Empty;
            ConfirmClearCloudButton.IsEnabled = false;
            ClearCloudSyncConfirmPanel.Visibility = willShow ? Visibility.Visible : Visibility.Collapsed;
            if (willShow)
            {
                AccountSecurityFeedbackText.Visibility = Visibility.Collapsed;
                ClearCloudConfirmTextBox.Focus(FocusState.Programmatic);
            }
        }

        private void ClearCloudConfirmTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ConfirmClearCloudButton.IsEnabled = string.Equals(
                ClearCloudConfirmTextBox.Text?.Trim(),
                "yes",
                StringComparison.Ordinal);
        }

        private void CancelClearCloudSync_Click(object sender, RoutedEventArgs e)
        {
            ClearCloudConfirmTextBox.Text = string.Empty;
            ConfirmClearCloudButton.IsEnabled = false;
            ClearCloudSyncConfirmPanel.Visibility = Visibility.Collapsed;
        }

        private async void ConfirmClearCloudSync_Click(object sender, RoutedEventArgs e)
        {
            string typed = ClearCloudConfirmTextBox.Text?.Trim();
            if (!string.Equals(typed, "yes", StringComparison.Ordinal))
            {
                ShowAccountFeedback(L.T("Set_TypeYesCloudErr"), isError: true);
                return;
            }

            ConfirmClearCloudButton.IsEnabled = false;
            try
            {
                string serverMsg = await KlyraSyncService.Instance.ClearCloudSyncDataAsync(typed);
                ClearCloudConfirmTextBox.Text = string.Empty;
                ClearCloudSyncConfirmPanel.Visibility = Visibility.Collapsed;
                RefreshAccountSection();
                ShowAccountFeedback(serverMsg, isError: false);
            }
            catch (Exception ex)
            {
                ConfirmClearCloudButton.IsEnabled = string.Equals(
                    ClearCloudConfirmTextBox.Text?.Trim(),
                    "yes",
                    StringComparison.Ordinal);
                ShowAccountFeedback(ex.Message, isError: true);
            }
        }

        private void PromptDeleteAccount_Click(object sender, RoutedEventArgs e)
        {
            bool willShow = DeleteAccountConfirmPanel.Visibility != Visibility.Visible;
            ClearCloudSyncConfirmPanel.Visibility = Visibility.Collapsed;
            ClearCloudConfirmTextBox.Text = string.Empty;
            ConfirmClearCloudButton.IsEnabled = false;

            DeleteAccountConfirmTextBox.Text = string.Empty;
            ConfirmPermanentDeleteButton.IsEnabled = false;
            DeleteAccountConfirmPanel.Visibility = willShow ? Visibility.Visible : Visibility.Collapsed;
            if (willShow)
            {
                AccountSecurityFeedbackText.Visibility = Visibility.Collapsed;
                DeleteAccountConfirmTextBox.Focus(FocusState.Programmatic);
            }
        }

        private void DeleteAccountConfirmTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ConfirmPermanentDeleteButton.IsEnabled = string.Equals(
                DeleteAccountConfirmTextBox.Text?.Trim(),
                "yes",
                StringComparison.Ordinal);
        }

        private void CancelPermanentDeleteAccount_Click(object sender, RoutedEventArgs e)
        {
            DeleteAccountConfirmTextBox.Text = string.Empty;
            ConfirmPermanentDeleteButton.IsEnabled = false;
            DeleteAccountConfirmPanel.Visibility = Visibility.Collapsed;
        }

        private async void ConfirmPermanentDeleteAccount_Click(object sender, RoutedEventArgs e)
        {
            string typed = DeleteAccountConfirmTextBox.Text?.Trim();
            if (!string.Equals(typed, "yes", StringComparison.Ordinal))
            {
                ShowAccountFeedback(L.T("Set_TypeYesDeleteErr"), isError: true);
                return;
            }

            ConfirmPermanentDeleteButton.IsEnabled = false;
            try
            {
                await KlyraAccountService.Instance.DeleteAccountPermanentlyAsync(typed);
                DeleteAccountConfirmTextBox.Text = string.Empty;
                DeleteAccountConfirmPanel.Visibility = Visibility.Collapsed;
                RefreshAccountSection();
                ShowAccountFeedback(L.T("Set_AccDeletedMsg"), isError: false);
            }
            catch (Exception ex)
            {
                ConfirmPermanentDeleteButton.IsEnabled = string.Equals(
                    DeleteAccountConfirmTextBox.Text?.Trim(),
                    "yes",
                    StringComparison.Ordinal);
                ShowAccountFeedback(ex.Message, isError: true);
            }
        }

        // =====================================================================
        // AUTOFILL MANAGEMENT
        // =====================================================================
        private async void EnableFormAutofillToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingControls) return;
            BrowserDataService.Instance.Settings.EnableFormAutofill = EnableFormAutofillToggle.IsOn;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private void ToggleManageAutofillPanel_Click(object sender, RoutedEventArgs e)
        {
            ManageAutofillPanel.Visibility = ManageAutofillPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
            RefreshAutofillEmptyState();
        }

        private void ToggleNewAutofillForm_Click(object sender, RoutedEventArgs e)
        {
            bool show = AddAutofillEntryBox.Visibility != Visibility.Visible;
            AddAutofillEntryBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                AfNameInput.Text = string.Empty;
                AfEmailInput.Text = string.Empty;
                AfPhoneInput.Text = string.Empty;
                AfAddressInput.Text = string.Empty;
                AfPostalInput.Text = string.Empty;
            }
        }

        private void CancelNewAutofillEntry_Click(object sender, RoutedEventArgs e)
        {
            AddAutofillEntryBox.Visibility = Visibility.Collapsed;
        }

        private async void SaveNewAutofillEntry_Click(object sender, RoutedEventArgs e)
        {
            var entry = new AutofillEntry
            {
                Name = AfNameInput.Text?.Trim() ?? string.Empty,
                Email = AfEmailInput.Text?.Trim() ?? string.Empty,
                Phone = AfPhoneInput.Text?.Trim() ?? string.Empty,
                Address = AfAddressInput.Text?.Trim() ?? string.Empty,
                PostalCode = AfPostalInput.Text?.Trim() ?? string.Empty
            };
            if (!entry.HasAnyValue) return;

            await AutofillService.Instance.AddOrMergeEntryAsync(entry);
            AddAutofillEntryBox.Visibility = Visibility.Collapsed;
            RefreshAutofillEmptyState();
        }

        private async void DeleteSingleAutofillEntry_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is AutofillEntry entry)
            {
                await AutofillService.Instance.RemoveEntryAsync(entry);
                RefreshAutofillEmptyState();
            }
        }

        private async void ClearAllAutofillEntries_Click(object sender, RoutedEventArgs e)
        {
            await AutofillService.Instance.ClearAllAsync();
            RefreshAutofillEmptyState();
        }

        // =====================================================================
        // GENERAL BROWSER SETTINGS
        // =====================================================================
        private void CloseSettings_Click(object sender, RoutedEventArgs e)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private async void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingControls || LanguageComboBox.SelectedItem == null) return;

            string selectedTag = (LanguageComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? LocalizationService.PrefSystem;
            string normalized = LocalizationService.NormalizePreferenceCode(selectedTag);

            BrowserDataService.Instance.Settings.AppLanguage = normalized;
            LocalizationService.Instance.ApplyLanguagePreference(normalized, notify: true);
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private async void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingControls) return;
            BrowserDataService.Instance.Settings.Theme = ThemeComboBox.SelectedIndex == 1 ? AppThemeMode.Dark : AppThemeMode.Light;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private async void OpenWithComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingControls) return;
            BrowserDataService.Instance.Settings.OpenWith = OpenWithComboBox.SelectedIndex == 1
                ? StartupOpenMode.HomePage
                : StartupOpenMode.NewTabPage;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private async void ShowHomeButtonToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingControls) return;
            BrowserDataService.Instance.Settings.ShowHomeButton = ShowHomeButtonToggle.IsOn;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private async void SaveHomePageUrl_Click(object sender, RoutedEventArgs e)
        {
            string raw = HomePageUrlBox.Text?.Trim();
            string resolved = string.IsNullOrWhiteSpace(raw)
                ? "https://www.bing.com"
                : UrlHelper.ResolveInputToUrl(raw, BrowserDataService.Instance.Settings.SearchEngine);
            HomePageUrlBox.Text = resolved;
            BrowserDataService.Instance.Settings.HomePageUrl = resolved;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private async void ShowFavoritesBarToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingControls) return;
            BrowserDataService.Instance.Settings.ShowFavoritesBar = ShowFavoritesBarToggle.IsOn;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private async void SearchEngineComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingControls || SearchEngineComboBox.SelectedIndex < 0) return;
            BrowserDataService.Instance.Settings.SearchEngine = (SearchEngineType)SearchEngineComboBox.SelectedIndex;
            await BrowserDataService.Instance.SaveSettingsAsync();
        }

        private void ToggleClearOptionsButton_Click(object sender, RoutedEventArgs e)
        {
            ClearOptionsPanel.Visibility = ClearOptionsPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
            ClearStatusText.Visibility = Visibility.Collapsed;
        }

        private void ExecuteClearButton_Click(object sender, RoutedEventArgs e)
        {
            var opts = new ClearBrowsingDataOptions
            {
                ClearHistory = ClearHistoryCheck.IsChecked == true,
                ClearCookies = ClearCookiesCheck.IsChecked == true,
                ClearCache = ClearCacheCheck.IsChecked == true,
                ClearDownloads = ClearDownloadsCheck.IsChecked == true,
                ClearSetAside = ClearSetAsideCheck.IsChecked == true,
                ClearAutofill = ClearAutofillCheck.IsChecked == true
            };
            ClearDataRequested?.Invoke(this, opts);
            ClearStatusText.Text = L.T("Set_AllClean");
            ClearStatusText.Visibility = Visibility.Visible;
        }
    }
}
