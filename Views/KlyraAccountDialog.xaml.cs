using System;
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
    public enum KlyraDialogInitialMode
    {
        Login = 0,
        Register = 1,
        SecurityEnable2Fa = 2
    }

    public sealed partial class KlyraAccountDialog : ContentDialog
    {
        private bool _isBusy;
        private bool _isSecurity2FaChallenge;
        private string _pendingTempToken;
        private string _pendingSignupToken;
        private string _pendingSignupMaskedEmail;
        private string _pendingResetEmail;
        private DispatcherTimer _signupResendTimer;
        private int _signupResendSecondsLeft;

        public bool CompletedSuccessfully { get; private set; }
        public event EventHandler<string> OpenUrlInBrowserRequested;

        public KlyraAccountDialog(KlyraDialogInitialMode mode = KlyraDialogInitialMode.Login)
        {
            this.InitializeComponent();

            bool isDark = BrowserDataService.Instance.Settings.Theme == AppThemeMode.Dark;
            this.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

            _signupResendTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _signupResendTimer.Tick += SignupResendTimer_Tick;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
            this.Closing += (_, __) => StopSignupResendCooldown();
            this.Unloaded += (_, __) =>
            {
                StopSignupResendCooldown();
                LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
            };

            ApplyLocalization();

            if (mode == KlyraDialogInitialMode.Register)
            {
                ShowStep(RegisterStepPanel);
            }
            else
            {
                ShowStep(LoginStepPanel);
            }
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, ApplyLocalization);
        }

        public void ApplyLocalization()
        {
            ToolTipService.SetToolTip(CloseDialogHeaderBtn, L.T("Common_Close"));

            LoginStepTitleText.Text = L.T("AccDlg_SignInTitle");
            LoginStepSubText.Text = L.T("AccDlg_SignInSub");
            LoginEmailBox.Header = L.T("AccDlg_EmailHeader");
            LoginPasswordBox.Header = L.T("AccDlg_PasswordHeader");
            LoginPasswordBox.PlaceholderText = L.T("AccDlg_PasswordPlaceholder");
            ForgotPasswordLink.Content = L.T("AccDlg_ForgotPwdLink");
            NoAccountPromptText.Text = L.T("AccDlg_NoAccount");
            CreateOneLink.Content = L.T("AccDlg_CreateOne");
            LoginSubmitButton.Content = L.T("AccDlg_SignInTitle");
            LoginCancelBtn.Content = L.T("Common_Cancel");

            RegisterStepTitleText.Text = L.T("AccDlg_RegisterTitle");
            RegisterStepSubText.Text = L.T("AccDlg_RegisterSub");
            RegisterDisplayNameBox.Header = L.T("AccDlg_DisplayNameHeader");
            RegisterEmailBox.Header = L.T("AccDlg_PrimaryEmailHeader");
            RegisterPasswordBox.Header = L.T("AccDlg_PasswordHeader");
            RegisterPasswordBox.PlaceholderText = L.T("AccDlg_CreateStrongPwd");
            RegisterRecoveryEmailBox.Header = L.T("AccDlg_RecoveryOptHeader");
            RegisterAgreeDocsText.Text = L.T("AccDlg_AgreeDocs");
            PrivacyPolicyLink.Content = L.T("AccDlg_PrivacyPolicy");
            TermsOfUseLink.Content = L.T("AccDlg_TermsOfUse");
            AlreadyHaveAccountLink.Content = L.T("AccDlg_AlreadyHaveAcc");
            RegisterSubmitButton.Content = L.T("AccDlg_RegisterTitle");
            RegisterCancelBtn.Content = L.T("Common_Cancel");

            SignupVerifyTitleText.Text = L.T("AccDlg_VerifyEmailTitle");
            SignupVerifyCodeBox.Header = L.T("AccDlg_VerifyCodeHeader");
            VerifySignupSubmitButton.Content = L.T("AccDlg_VerifyAndFinish");
            BackFromSignupVerifyButton.Content = L.T("Common_Back");
            UpdateSignupResendButtonLabel();

            TwoFactorTitleText.Text = L.T("AccDlg_2FaTitle");
            TwoFactorCodeBox.Header = L.T("AccDlg_SecurityCodeHeader");
            Verify2FaSubmitButton.Content = L.T("AccDlg_VerifyBtn");
            Cancel2FaButton.Content = _isSecurity2FaChallenge ? L.T("Common_Cancel") : L.T("Common_Back");

            ForgotStepTitleText.Text = L.T("AccDlg_RecoverTitle");
            ForgotStepSubText.Text = L.T("AccDlg_RecoverSub");
            ForgotEmailBox.Header = L.T("AccDlg_AccountEmailHeader");
            ForgotSendCodeToLabel.Text = L.T("AccDlg_SendCodeTo");
            ForgotUsePrimaryRadio.Content = L.T("AccDlg_PrimaryEmailRadio");
            ForgotUseRecoveryRadio.Content = L.T("AccDlg_RecoveryEmailRadio");
            SendResetCodeButton.Content = L.T("AccDlg_SendCodeBtn");
            ForgotBackBtn.Content = L.T("Common_Back");

            ResetStepTitleText.Text = L.T("AccDlg_ResetTitle");
            ResetStepSubText.Text = L.T("AccDlg_ResetSub");
            ResetOtpCodeBox.Header = L.T("AccDlg_VerifyCodeHeader");
            ResetNewPasswordBox.Header = L.T("AccDlg_NewPwdHeader");
            ResetConfirmPasswordBox.Header = L.T("AccDlg_ConfirmPwdHeader");
            CommitPasswordResetButton.Content = L.T("AccDlg_ResetSubmitBtn");
            ResetBackBtn.Content = L.T("Common_Back");
        }

        public void ConfigureSecurity2FaChallenge(string tempToken, string maskedEmail, string customMessage = null)
        {
            _isSecurity2FaChallenge = true;
            _pendingTempToken = tempToken;
            Cancel2FaButton.Content = L.T("Common_Cancel");

            string emailDisplay = string.IsNullOrWhiteSpace(maskedEmail) ? L.T("AccDlg_EmailHeader") : maskedEmail;
            TwoFactorDescriptionText.Text = !string.IsNullOrWhiteSpace(customMessage)
                ? $"{customMessage} ({emailDisplay})"
                : L.F("AccDlg_2FaEnableSent", emailDisplay);

            ShowStep(TwoFactorStepPanel);
        }

        private void ShowStep(UIElement activePanel, bool preserveFeedback = false)
        {
            LoginStepPanel.Visibility = activePanel == LoginStepPanel ? Visibility.Visible : Visibility.Collapsed;
            RegisterStepPanel.Visibility = activePanel == RegisterStepPanel ? Visibility.Visible : Visibility.Collapsed;
            SignupVerifyStepPanel.Visibility = activePanel == SignupVerifyStepPanel ? Visibility.Visible : Visibility.Collapsed;
            TwoFactorStepPanel.Visibility = activePanel == TwoFactorStepPanel ? Visibility.Visible : Visibility.Collapsed;
            ForgotRequestStepPanel.Visibility = activePanel == ForgotRequestStepPanel ? Visibility.Visible : Visibility.Collapsed;
            ResetConfirmStepPanel.Visibility = activePanel == ResetConfirmStepPanel ? Visibility.Visible : Visibility.Collapsed;

            if (!preserveFeedback)
            {
                ClearFeedback();
            }
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            BusyProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            StaticTopAccentBar.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;

            LoginSubmitButton.IsEnabled = !busy;
            RegisterSubmitButton.IsEnabled = !busy;
            VerifySignupSubmitButton.IsEnabled = !busy;
            BackFromSignupVerifyButton.IsEnabled = !busy;
            ResendSignupCodeButton.IsEnabled = !busy && _signupResendSecondsLeft <= 0;
            Verify2FaSubmitButton.IsEnabled = !busy;
            SendResetCodeButton.IsEnabled = !busy;
            CommitPasswordResetButton.IsEnabled = !busy;
        }

        private void StartSignupResendCooldown(int seconds = 60)
        {
            _signupResendSecondsLeft = Math.Max(1, seconds);
            UpdateSignupResendButtonLabel();
            _signupResendTimer.Stop();
            _signupResendTimer.Start();
        }

        private void StopSignupResendCooldown()
        {
            _signupResendTimer?.Stop();
            _signupResendSecondsLeft = 0;
        }

        private void SignupResendTimer_Tick(object sender, object e)
        {
            if (_signupResendSecondsLeft > 0)
            {
                _signupResendSecondsLeft--;
            }

            if (_signupResendSecondsLeft <= 0)
            {
                _signupResendTimer.Stop();
            }

            UpdateSignupResendButtonLabel();
        }

        private void UpdateSignupResendButtonLabel()
        {
            if (_signupResendSecondsLeft > 0)
            {
                ResendSignupCodeButton.Content = L.F("AccDlg_ResendCooldown", _signupResendSecondsLeft);
                ResendSignupCodeButton.IsEnabled = false;
            }
            else
            {
                ResendSignupCodeButton.Content = L.T("AccDlg_ResendCode");
                ResendSignupCodeButton.IsEnabled = !_isBusy;
            }
        }

        private void ShowError(string message)
        {
            FeedbackBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 197, 15, 31));
            FeedbackMessageText.Text = message ?? "Ocorreu um erro inesperado.";
            FeedbackBanner.Visibility = Visibility.Visible;
        }

        private void ShowInfoOrSuccess(string message, bool isSuccess = false)
        {
            FeedbackBanner.BorderBrush = new SolidColorBrush(
                isSuccess ? Color.FromArgb(255, 16, 124, 16) : Color.FromArgb(255, 0, 120, 215));
            FeedbackMessageText.Text = message ?? string.Empty;
            FeedbackBanner.Visibility = Visibility.Visible;
        }

        private void ClearFeedback()
        {
            FeedbackBanner.Visibility = Visibility.Collapsed;
            FeedbackMessageText.Text = string.Empty;
        }

        private void CloseDialog_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            this.Hide();
        }

        // =====================================================================
        // STEP NAVIGATION LINKS
        // =====================================================================
        private void GoToRegisterStep_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            if (!string.IsNullOrWhiteSpace(LoginEmailBox.Text) && string.IsNullOrWhiteSpace(RegisterEmailBox.Text))
            {
                RegisterEmailBox.Text = LoginEmailBox.Text.Trim();
            }
            ShowStep(RegisterStepPanel);
        }

        private void GoToLoginStep_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isSecurity2FaChallenge = false;
            ShowStep(LoginStepPanel);
        }

        private void GoToForgotStep_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            if (!string.IsNullOrWhiteSpace(LoginEmailBox.Text) && string.IsNullOrWhiteSpace(ForgotEmailBox.Text))
            {
                ForgotEmailBox.Text = LoginEmailBox.Text.Trim();
            }
            ShowStep(ForgotRequestStepPanel);
        }

        private void OpenPrivacyLink_Click(object sender, RoutedEventArgs e)
        {
            OpenUrlInBrowserRequested?.Invoke(this, KlyraAccountService.PrivacyPolicyUrl);
            this.Hide();
        }

        private void OpenTermsLink_Click(object sender, RoutedEventArgs e)
        {
            OpenUrlInBrowserRequested?.Invoke(this, KlyraAccountService.TermsOfUseUrl);
            this.Hide();
        }

        // =====================================================================
        // 1. LOGIN FLOW
        // =====================================================================
        private void LoginInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter && !_isBusy)
            {
                e.Handled = true;
                LoginSubmitButton_Click(sender, e);
            }
        }

        private async void LoginSubmitButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            string email = LoginEmailBox.Text?.Trim();
            string pwd = LoginPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(pwd))
            {
                ShowError(L.T("AccDlg_Err_FillLogin"));
                return;
            }

            ClearFeedback();
            SetBusy(true);
            try
            {
                KlyraAuthStepResult result = await KlyraAccountService.Instance.LoginAsync(email, pwd);
                if (result.Requires2Fa)
                {
                    _isSecurity2FaChallenge = false;
                    _pendingTempToken = result.TempToken;
                    Cancel2FaButton.Content = L.T("Common_Back");
                    string masked = string.IsNullOrWhiteSpace(result.MaskedEmail) ? email : result.MaskedEmail;
                    TwoFactorDescriptionText.Text = L.F("AccDlg_2FaSent", masked);
                    TwoFactorCodeBox.Text = string.Empty;
                    ShowStep(TwoFactorStepPanel);
                    TwoFactorCodeBox.Focus(FocusState.Programmatic);
                }
                else
                {
                    CompletedSuccessfully = true;
                    this.Hide();
                }
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        // =====================================================================
        // 2. REGISTER & EMAIL OTP VERIFICATION FLOW (verify-signup + resend-signup-code)
        // =====================================================================
        private void RegisterInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter && !_isBusy)
            {
                e.Handled = true;
                RegisterSubmitButton_Click(sender, e);
            }
        }

        private async void RegisterSubmitButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            string name = RegisterDisplayNameBox.Text?.Trim();
            string email = RegisterEmailBox.Text?.Trim();
            string pwd = RegisterPasswordBox.Password;
            string recovery = RegisterRecoveryEmailBox.Text?.Trim();

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(pwd))
            {
                ShowError(L.T("AccDlg_Err_FillRegister"));
                return;
            }

            ClearFeedback();
            SetBusy(true);
            try
            {
                KlyraAuthStepResult res = await KlyraAccountService.Instance.RegisterAsync(name, email, pwd, recovery);
                if (res.RequiresEmailVerification)
                {
                    _pendingSignupToken = res.PendingToken;
                    _pendingSignupMaskedEmail = !string.IsNullOrWhiteSpace(res.MaskedEmail) ? res.MaskedEmail : email;
                    SignupVerifyDescriptionText.Text = L.F("AccDlg_VerifyEmailSent", _pendingSignupMaskedEmail);
                    SignupVerifyCodeBox.Text = string.Empty;
                    StartSignupResendCooldown(60);
                    ShowStep(SignupVerifyStepPanel);
                    if (!string.IsNullOrWhiteSpace(res.Message))
                    {
                        ShowInfoOrSuccess(res.Message, isSuccess: false);
                    }
                    SignupVerifyCodeBox.Focus(FocusState.Programmatic);
                }
                else
                {
                    CompletedSuccessfully = true;
                    this.Hide();
                }
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void SignupVerifyCodeBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter && !_isBusy)
            {
                e.Handled = true;
                VerifySignupSubmitButton_Click(sender, e);
            }
        }

        private async void VerifySignupSubmitButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            string code = SignupVerifyCodeBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(code) || code.Length < 6)
            {
                ShowError(L.T("AccDlg_Err_Enter6Digit"));
                return;
            }

            if (string.IsNullOrWhiteSpace(_pendingSignupToken))
            {
                ShowError(L.T("AccDlg_Err_PendingExpired"));
                return;
            }

            ClearFeedback();
            SetBusy(true);
            try
            {
                await KlyraAccountService.Instance.VerifySignupAsync(_pendingSignupToken, code);
                StopSignupResendCooldown();
                _pendingSignupToken = null;
                CompletedSuccessfully = true;
                this.Hide();
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void ResendSignupCodeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _signupResendSecondsLeft > 0) return;

            if (string.IsNullOrWhiteSpace(_pendingSignupToken))
            {
                ShowError(L.T("AccDlg_Err_PendingExpired"));
                return;
            }

            ClearFeedback();
            SetBusy(true);
            try
            {
                KlyraAuthStepResult refreshed = await KlyraAccountService.Instance.ResendSignupCodeAsync(_pendingSignupToken);
                if (!string.IsNullOrWhiteSpace(refreshed.PendingToken))
                {
                    // Always store the latest 10-minute pending_token returned by resend-signup-code!
                    _pendingSignupToken = refreshed.PendingToken;
                }
                if (!string.IsNullOrWhiteSpace(refreshed.MaskedEmail))
                {
                    _pendingSignupMaskedEmail = refreshed.MaskedEmail;
                    SignupVerifyDescriptionText.Text = L.F("AccDlg_VerifyEmailSent", _pendingSignupMaskedEmail);
                }

                StartSignupResendCooldown(60);
                ShowInfoOrSuccess(
                    !string.IsNullOrWhiteSpace(refreshed.Message)
                        ? refreshed.Message
                        : L.T("AccDlg_CodeResent"),
                    isSuccess: true);
                SignupVerifyCodeBox.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void BackFromSignupVerifyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            StopSignupResendCooldown();
            _pendingSignupToken = null;
            ShowStep(RegisterStepPanel);
        }

        // =====================================================================
        // 3. 2FA VERIFICATION FLOW (LOGIN OR SECURITY ENABLE)
        // =====================================================================
        private void TwoFactorCodeBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter && !_isBusy)
            {
                e.Handled = true;
                Verify2FaSubmitButton_Click(sender, e);
            }
        }

        private async void Verify2FaSubmitButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            string code = TwoFactorCodeBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(code) || code.Length < 6)
            {
                ShowError(L.T("AccDlg_Err_Enter6Digit"));
                return;
            }

            ClearFeedback();
            SetBusy(true);
            try
            {
                if (_isSecurity2FaChallenge)
                {
                    await KlyraAccountService.Instance.VerifyEnableSecurity2FaAsync(_pendingTempToken, code);
                }
                else
                {
                    await KlyraAccountService.Instance.VerifyLogin2FaAsync(_pendingTempToken, code);
                }

                _pendingTempToken = null;
                CompletedSuccessfully = true;
                this.Hide();
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void Cancel2FaButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _pendingTempToken = null;
            if (_isSecurity2FaChallenge)
            {
                this.Hide();
            }
            else
            {
                ShowStep(LoginStepPanel);
            }
        }

        // =====================================================================
        // 4. FORGOT PASSWORD & RESET PASSWORD FLOW
        // =====================================================================
        private async void SendResetCodeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            string email = ForgotEmailBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(email))
            {
                ShowError(L.T("AccDlg_Err_EnterEmail"));
                return;
            }

            bool useRecovery = ForgotUseRecoveryRadio.IsChecked == true;
            ClearFeedback();
            SetBusy(true);
            try
            {
                string serverMsg = await KlyraAccountService.Instance.ForgotPasswordAsync(email, useRecovery);
                _pendingResetEmail = email;
                ResetOtpCodeBox.Text = string.Empty;
                ResetNewPasswordBox.Password = string.Empty;
                ResetConfirmPasswordBox.Password = string.Empty;
                ShowStep(ResetConfirmStepPanel);
                ShowInfoOrSuccess(serverMsg, isSuccess: false);
                ResetOtpCodeBox.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void CommitPasswordResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            string code = ResetOtpCodeBox.Text?.Trim();
            string newPwd = ResetNewPasswordBox.Password;
            string confirmPwd = ResetConfirmPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(code) || code.Length < 6)
            {
                ShowError(L.T("AccDlg_Err_Enter6Digit"));
                return;
            }

            if (string.IsNullOrEmpty(newPwd))
            {
                ShowError(L.T("AccDlg_Err_EnterNewPwd"));
                return;
            }

            if (newPwd != confirmPwd)
            {
                ShowError(L.T("AccDlg_Err_PwdMismatch"));
                return;
            }

            ClearFeedback();
            SetBusy(true);
            try
            {
                string msg = await KlyraAccountService.Instance.ResetPasswordAsync(_pendingResetEmail, code, newPwd);
                LoginEmailBox.Text = _pendingResetEmail ?? string.Empty;
                LoginPasswordBox.Password = string.Empty;
                ShowStep(LoginStepPanel);
                ShowInfoOrSuccess(msg + L.T("AccDlg_PwdResetDoneSuffix"), isSuccess: true);
                LoginPasswordBox.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }
    }
}

