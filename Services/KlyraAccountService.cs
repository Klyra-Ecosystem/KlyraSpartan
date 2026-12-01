using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Security.Credentials;
using Windows.System.UserProfile;
using Klyra_Remastered.Models;

namespace Klyra_Remastered.Services
{
    public sealed class KlyraAccountService
    {
        public static KlyraAccountService Instance { get; } = new KlyraAccountService();

        public const string BaseWorkerUrl = "https://klyra-account-sync.azureoptimizer.workers.dev";
        public const string PrivacyPolicyUrl = BaseWorkerUrl + "/privacy";
        public const string TermsOfUseUrl = BaseWorkerUrl + "/terms";
        private const string VaultResourceName = "KlyraSpartanAccount";
        private const string CachedProfileFile = "klyra_profile_cache.json";

        private readonly HttpClient _http;
        private string _sessionToken;
        private bool _isRestored;

        public KlyraUserProfile CurrentUser { get; private set; }
        public bool IsAuthenticated => !string.IsNullOrEmpty(_sessionToken) && CurrentUser != null;

        public event EventHandler AuthStateChanged;
        public event EventHandler SessionExpired;

        private KlyraAccountService()
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri(BaseWorkerUrl + "/"),
                Timeout = TimeSpan.FromSeconds(25)
            };
        }

        internal string GetSessionToken() => _sessionToken;

        // =====================================================================
        // SESSION RESTORATION & PASSWORDVAULT ENCRYPTED STORAGE
        // =====================================================================
        public async Task InitializeAndRestoreSessionAsync()
        {
            if (_isRestored) return;
            _isRestored = true;

            PasswordCredential savedCred = ReadVaultCredential();
            if (savedCred == null || string.IsNullOrWhiteSpace(savedCred.Password))
            {
                return;
            }

            _sessionToken = savedCred.Password;
            JsonObject cachedObj = await StorageService.ReadJsonObjectAsync(CachedProfileFile);
            if (cachedObj != null)
            {
                CurrentUser = KlyraUserProfile.FromJson(cachedObj);
                if (string.IsNullOrWhiteSpace(CurrentUser.Email))
                    CurrentUser.Email = savedCred.UserName;
            }
            else
            {
                CurrentUser = new KlyraUserProfile
                {
                    Email = savedCred.UserName,
                    DisplayName = savedCred.UserName.Split('@')[0]
                };
            }
            AuthStateChanged?.Invoke(this, EventArgs.Empty);

            try
            {
                await RefreshProfileAsync();
                _ = KlyraSyncService.Instance.PullAndMergeAsync();
            }
            catch (KlyraApiException ex) when (ex.IsUnauthorized)
            {
                ClearSessionInternal(raiseExpired: false);
            }
            catch
            {
                // Offline or transient network error: keep cached Vault identity active
            }
        }

        private PasswordCredential ReadVaultCredential()
        {
            try
            {
                var vault = new PasswordVault();
                IReadOnlyList<PasswordCredential> list = vault.FindAllByResource(VaultResourceName);
                PasswordCredential first = list?.FirstOrDefault();
                if (first != null)
                {
                    first.RetrievePassword();
                    return first;
                }
            }
            catch
            {
                // Vault empty for this resource
            }
            return null;
        }

        private void SaveSessionToVault(string email, string jwtToken)
        {
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(jwtToken)) return;

            ClearVaultOnly();
            try
            {
                var vault = new PasswordVault();
                vault.Add(new PasswordCredential(VaultResourceName, email.Trim(), jwtToken));
            }
            catch
            {
                // Ignore if OS credential store unavailable
            }
        }

        private void ClearVaultOnly()
        {
            try
            {
                var vault = new PasswordVault();
                IReadOnlyList<PasswordCredential> list = vault.FindAllByResource(VaultResourceName);
                if (list != null)
                {
                    foreach (var c in list)
                    {
                        vault.Remove(c);
                    }
                }
            }
            catch
            {
                // Resource not found
            }
        }

        public void SignOut()
        {
            ClearSessionInternal(raiseExpired: false);
        }

        internal void HandleUnauthorizedError()
        {
            ClearSessionInternal(raiseExpired: true);
        }

        private void ClearSessionInternal(bool raiseExpired)
        {
            _sessionToken = null;
            CurrentUser = null;
            ClearVaultOnly();
            _ = StorageService.WriteJsonAsync(CachedProfileFile, new JsonObject());
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
            if (raiseExpired)
            {
                SessionExpired?.Invoke(this, EventArgs.Empty);
            }
        }

        private async Task SaveProfileCacheAsync()
        {
            if (CurrentUser == null) return;
            var obj = new JsonObject();
            obj["id"] = JsonValue.CreateStringValue(CurrentUser.Id ?? string.Empty);
            obj["email"] = JsonValue.CreateStringValue(CurrentUser.Email ?? string.Empty);
            obj["display_name"] = JsonValue.CreateStringValue(CurrentUser.DisplayName ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(CurrentUser.RecoveryEmail))
                obj["recovery_email"] = JsonValue.CreateStringValue(CurrentUser.RecoveryEmail);
            if (!string.IsNullOrWhiteSpace(CurrentUser.AvatarData))
                obj["avatar_data"] = JsonValue.CreateStringValue(CurrentUser.AvatarData);
            obj["two_factor_enabled"] = JsonValue.CreateBooleanValue(CurrentUser.TwoFactorEnabled);
            await StorageService.WriteJsonAsync(CachedProfileFile, obj);
        }

        // =====================================================================
        // AUTHENTICATION ENDPOINTS
        // =====================================================================
        public async Task<KlyraAuthStepResult> RegisterAsync(string displayName, string email, string password, string recoveryEmail = null)
        {
            var payload = new JsonObject();
            payload["display_name"] = JsonValue.CreateStringValue(displayName?.Trim() ?? string.Empty);
            payload["email"] = JsonValue.CreateStringValue(email?.Trim() ?? string.Empty);
            payload["password"] = JsonValue.CreateStringValue(password ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(recoveryEmail))
            {
                payload["recovery_email"] = JsonValue.CreateStringValue(recoveryEmail.Trim());
            }

            (JsonObject data, string msg) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/register", payload, useBearer: false);

            bool reqEmailVerification = GetOptionalBool(data, "requires_email_verification");
            string pendingToken = GetOptionalString(data, "pending_token");
            if (reqEmailVerification || !string.IsNullOrEmpty(pendingToken))
            {
                // HTTP 202: Account is pending 6-digit email OTP verification. Never persist pending_token as session token!
                return new KlyraAuthStepResult
                {
                    RequiresEmailVerification = true,
                    PendingToken = pendingToken,
                    MaskedEmail = GetOptionalString(data, "masked_email"),
                    Message = msg
                };
            }

            string token = GetOptionalString(data, "token");
            JsonObject userObj = GetOptionalObject(data, "user");
            if (string.IsNullOrEmpty(token))
            {
                throw new KlyraApiException("O token de verificação de cadastro não foi retornado pelo servidor.");
            }

            KlyraUserProfile profile = KlyraUserProfile.FromJson(userObj);
            if (string.IsNullOrWhiteSpace(profile.Email)) profile.Email = email?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(profile.DisplayName)) profile.DisplayName = displayName?.Trim() ?? string.Empty;

            EstablishAuthenticatedSession(token, profile);
            _ = KlyraSyncService.Instance.PullAndMergeAsync();

            return new KlyraAuthStepResult
            {
                Requires2Fa = false,
                RequiresEmailVerification = false,
                User = profile,
                Message = msg
            };
        }

        public async Task<KlyraAuthStepResult> VerifySignupAsync(string pendingToken, string code)
        {
            var payload = new JsonObject();
            payload["pending_token"] = JsonValue.CreateStringValue(pendingToken ?? string.Empty);
            payload["code"] = JsonValue.CreateStringValue(code?.Trim() ?? string.Empty);

            (JsonObject data, string msg) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/verify-signup", payload, useBearer: false);

            string token = GetOptionalString(data, "token");
            if (string.IsNullOrEmpty(token))
            {
                throw new KlyraApiException("Código inválido ou o token temporário de cadastro expirou.");
            }

            KlyraUserProfile profile = KlyraUserProfile.FromJson(GetOptionalObject(data, "user"));
            EstablishAuthenticatedSession(token, profile);
            _ = KlyraSyncService.Instance.PullAndMergeAsync();

            return new KlyraAuthStepResult
            {
                Requires2Fa = false,
                RequiresEmailVerification = false,
                User = profile,
                Message = msg
            };
        }

        public async Task<KlyraAuthStepResult> ResendSignupCodeAsync(string pendingToken)
        {
            var payload = new JsonObject();
            payload["pending_token"] = JsonValue.CreateStringValue(pendingToken ?? string.Empty);

            (JsonObject data, string msg) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/resend-signup-code", payload, useBearer: false);

            string refreshedPendingToken = GetOptionalString(data, "pending_token");
            return new KlyraAuthStepResult
            {
                RequiresEmailVerification = true,
                PendingToken = !string.IsNullOrEmpty(refreshedPendingToken) ? refreshedPendingToken : pendingToken,
                MaskedEmail = GetOptionalString(data, "masked_email"),
                Message = msg
            };
        }

        public async Task<KlyraAuthStepResult> LoginAsync(string email, string password)
        {
            var payload = new JsonObject();
            payload["email"] = JsonValue.CreateStringValue(email?.Trim() ?? string.Empty);
            payload["password"] = JsonValue.CreateStringValue(password ?? string.Empty);

            (JsonObject data, string msg) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/login", payload, useBearer: false);

            bool req2Fa = GetOptionalBool(data, "requires_2fa");
            if (req2Fa)
            {
                // Never persist temp_token as session token!
                return new KlyraAuthStepResult
                {
                    Requires2Fa = true,
                    TempToken = GetOptionalString(data, "temp_token"),
                    MaskedEmail = GetOptionalString(data, "masked_email"),
                    Message = msg
                };
            }

            string token = GetOptionalString(data, "token");
            if (string.IsNullOrEmpty(token))
            {
                throw new KlyraApiException("O token de sessão não foi retornado.");
            }

            KlyraUserProfile profile = KlyraUserProfile.FromJson(GetOptionalObject(data, "user"));
            if (string.IsNullOrWhiteSpace(profile.Email)) profile.Email = email?.Trim() ?? string.Empty;

            EstablishAuthenticatedSession(token, profile);
            _ = KlyraSyncService.Instance.PullAndMergeAsync();

            return new KlyraAuthStepResult
            {
                Requires2Fa = false,
                User = profile,
                Message = msg
            };
        }

        public async Task<KlyraAuthStepResult> VerifyLogin2FaAsync(string tempToken, string code)
        {
            var payload = new JsonObject();
            payload["temp_token"] = JsonValue.CreateStringValue(tempToken ?? string.Empty);
            payload["code"] = JsonValue.CreateStringValue(code?.Trim() ?? string.Empty);

            (JsonObject data, string msg) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/verify-2fa", payload, useBearer: false);

            string token = GetOptionalString(data, "token");
            if (string.IsNullOrEmpty(token))
            {
                throw new KlyraApiException("Código inválido ou sessão temporária expirada.");
            }

            KlyraUserProfile profile = KlyraUserProfile.FromJson(GetOptionalObject(data, "user"));
            EstablishAuthenticatedSession(token, profile);
            _ = KlyraSyncService.Instance.PullAndMergeAsync();

            return new KlyraAuthStepResult
            {
                Requires2Fa = false,
                User = profile,
                Message = msg
            };
        }

        public async Task<bool> VerifyEnableSecurity2FaAsync(string tempToken, string code)
        {
            var payload = new JsonObject();
            payload["temp_token"] = JsonValue.CreateStringValue(tempToken ?? string.Empty);
            payload["code"] = JsonValue.CreateStringValue(code?.Trim() ?? string.Empty);

            (JsonObject data, _) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/verify-2fa", payload, useBearer: true);

            bool enabled = GetOptionalBool(data, "two_factor_enabled", defaultValue: true);
            if (CurrentUser != null)
            {
                CurrentUser.TwoFactorEnabled = enabled;
                AuthStateChanged?.Invoke(this, EventArgs.Empty);
            }
            return enabled;
        }

        public async Task<string> ForgotPasswordAsync(string email, bool useRecoveryEmail)
        {
            var payload = new JsonObject();
            payload["email"] = JsonValue.CreateStringValue(email?.Trim() ?? string.Empty);
            payload["use_recovery_email"] = JsonValue.CreateBooleanValue(useRecoveryEmail);

            (_, string msg) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/forgot-password", payload, useBearer: false);
            return string.IsNullOrWhiteSpace(msg)
                ? "Se a conta e o endereço selecionado forem elegíveis, enviamos um código de verificação."
                : msg;
        }

        public async Task<string> ResetPasswordAsync(string email, string code, string newPassword)
        {
            var payload = new JsonObject();
            payload["email"] = JsonValue.CreateStringValue(email?.Trim() ?? string.Empty);
            payload["code"] = JsonValue.CreateStringValue(code?.Trim() ?? string.Empty);
            payload["new_password"] = JsonValue.CreateStringValue(newPassword ?? string.Empty);

            (_, string msg) = await SendApiJsonAsync(HttpMethod.Post, "api/auth/reset-password", payload, useBearer: false);
            return string.IsNullOrWhiteSpace(msg) ? "Senha atualizada com sucesso." : msg;
        }

        // =====================================================================
        // ACCOUNT PROFILE, SECURITY & PERMANENT DELETION
        // =====================================================================
        public async Task<KlyraUserProfile> RefreshProfileAsync()
        {
            EnsureSignedIn();
            (JsonObject data, _) = await SendApiJsonAsync(HttpMethod.Get, "api/account/me", null, useBearer: true);
            KlyraUserProfile refreshed = KlyraUserProfile.FromJson(data);
            if (CurrentUser != null && string.IsNullOrWhiteSpace(refreshed.Id))
            {
                refreshed.Id = CurrentUser.Id;
            }
            CurrentUser = refreshed;
            await SaveProfileCacheAsync();
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
            return refreshed;
        }

        public async Task<string> UpdateAvatarAsync(string avatarDataUrlOrNull)
        {
            EnsureSignedIn();
            var payload = new JsonObject();
            payload["avatar_data"] = string.IsNullOrWhiteSpace(avatarDataUrlOrNull)
                ? JsonValue.CreateNullValue()
                : JsonValue.CreateStringValue(avatarDataUrlOrNull);

            (JsonObject data, _) = await SendApiJsonAsync(HttpMethod.Put, "api/account/avatar", payload, useBearer: true);
            string returnedAvatar = data != null ? GetOptionalString(data, "avatar_data") : avatarDataUrlOrNull;

            if (CurrentUser != null)
            {
                CurrentUser.AvatarData = string.IsNullOrWhiteSpace(avatarDataUrlOrNull) ? null : (returnedAvatar ?? avatarDataUrlOrNull);
                await SaveProfileCacheAsync();
                AuthStateChanged?.Invoke(this, EventArgs.Empty);
            }

            return CurrentUser?.AvatarData;
        }

        public async Task UpdateDisplayNameAsync(string newDisplayName)
        {
            EnsureSignedIn();
            var payload = new JsonObject();
            payload["display_name"] = JsonValue.CreateStringValue(newDisplayName?.Trim() ?? string.Empty);

            await SendApiJsonAsync(HttpMethod.Put, "api/account/security", payload, useBearer: true);
            if (CurrentUser != null)
            {
                CurrentUser.DisplayName = newDisplayName?.Trim() ?? CurrentUser.DisplayName;
                AuthStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public async Task UpdateRecoveryEmailAsync(string currentPassword, string recoveryEmail)
        {
            EnsureSignedIn();
            var payload = new JsonObject();
            payload["current_password"] = JsonValue.CreateStringValue(currentPassword ?? string.Empty);
            payload["recovery_email"] = string.IsNullOrWhiteSpace(recoveryEmail)
                ? JsonValue.CreateNullValue()
                : JsonValue.CreateStringValue(recoveryEmail.Trim());

            await SendApiJsonAsync(HttpMethod.Put, "api/account/security", payload, useBearer: true);
            if (CurrentUser != null)
            {
                CurrentUser.RecoveryEmail = string.IsNullOrWhiteSpace(recoveryEmail) ? null : recoveryEmail.Trim();
                AuthStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public async Task ChangePasswordAsync(string currentPassword, string newPassword)
        {
            EnsureSignedIn();
            var payload = new JsonObject();
            payload["current_password"] = JsonValue.CreateStringValue(currentPassword ?? string.Empty);
            payload["new_password"] = JsonValue.CreateStringValue(newPassword ?? string.Empty);

            await SendApiJsonAsync(HttpMethod.Put, "api/account/security", payload, useBearer: true);
        }

        public async Task<KlyraSecurityUpdateResult> SetTwoFactorEnabledAsync(string currentPassword, bool enable)
        {
            EnsureSignedIn();
            var payload = new JsonObject();
            payload["current_password"] = JsonValue.CreateStringValue(currentPassword ?? string.Empty);
            payload["two_factor_enabled"] = JsonValue.CreateBooleanValue(enable);

            (JsonObject data, string topMsg) = await SendApiJsonAsync(HttpMethod.Put, "api/account/security", payload, useBearer: true);

            bool req2Fa = GetOptionalBool(data, "requires_2fa");
            string innerMsg = GetOptionalString(data, "message");
            bool? currentFlag = null;
            if (data != null && data.TryGetValue("two_factor_enabled", out var tfVal))
            {
                if (tfVal.ValueType == JsonValueType.Boolean) currentFlag = tfVal.GetBoolean();
                else if (tfVal.ValueType == JsonValueType.Number) currentFlag = ((int)tfVal.GetNumber()) != 0;
            }

            if (!req2Fa && currentFlag.HasValue && CurrentUser != null)
            {
                CurrentUser.TwoFactorEnabled = currentFlag.Value;
                AuthStateChanged?.Invoke(this, EventArgs.Empty);
            }

            return new KlyraSecurityUpdateResult
            {
                Requires2Fa = req2Fa,
                TempToken = GetOptionalString(data, "temp_token"),
                MaskedEmail = GetOptionalString(data, "masked_email"),
                Message = !string.IsNullOrWhiteSpace(innerMsg) ? innerMsg : topMsg,
                TwoFactorEnabled = currentFlag
            };
        }

        public async Task DeleteAccountPermanentlyAsync(string confirmation = "yes")
        {
            EnsureSignedIn();
            if (!string.Equals(confirmation?.Trim(), "yes", StringComparison.Ordinal))
            {
                throw new KlyraApiException("Digite exatamente \"yes\" para confirmar a exclusão permanente da conta.");
            }

            var payload = new JsonObject();
            payload["confirm"] = JsonValue.CreateStringValue("yes");

            await SendApiJsonAsync(HttpMethod.Delete, "api/account", payload, useBearer: true);
            ClearSessionInternal(raiseExpired: false);
        }

        // =====================================================================
        // SHARED HTTP TRANSPORT (USED BY ACCOUNT & SYNC SERVICES)
        // =====================================================================
        internal async Task<(JsonObject Data, string Message)> SendApiJsonAsync(
            HttpMethod method,
            string relativePath,
            JsonObject body,
            bool useBearer)
        {
            using (var request = new HttpRequestMessage(method, relativePath))
            {
                string acceptLang = BuildSystemAcceptLanguageHeader();
                request.Headers.TryAddWithoutValidation("Accept-Language", acceptLang);

                if (useBearer && !string.IsNullOrEmpty(_sessionToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _sessionToken);
                }

                if (body != null)
                {
                    request.Content = new StringContent(body.Stringify(), Encoding.UTF8, "application/json");
                }

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request);
                }
                catch (Exception)
                {
                    throw new KlyraApiException("Não foi possível conectar ao servidor Klyra Account. Verifique sua conexão com a internet.");
                }

                using (response)
                {
                    string rawText = await response.Content.ReadAsStringAsync();
                    JsonObject root = null;
                    if (!string.IsNullOrWhiteSpace(rawText))
                    {
                        JsonObject.TryParse(rawText, out root);
                    }

                    bool okFlag = root != null && GetOptionalBool(root, "ok");
                    string msg = root != null ? GetOptionalString(root, "message") : null;
                    int statusCode = (int)response.StatusCode;

                    if (statusCode == 401 && useBearer)
                    {
                        HandleUnauthorizedError();
                        throw new KlyraApiException(
                            !string.IsNullOrWhiteSpace(msg) ? msg : "Sua sessão expirou. Faça login novamente.",
                            statusCode);
                    }

                    if (!response.IsSuccessStatusCode || !okFlag)
                    {
                        string errMsg = !string.IsNullOrWhiteSpace(msg)
                            ? msg
                            : $"Erro na comunicação com Klyra API (HTTP {statusCode}).";
                        throw new KlyraApiException(errMsg, statusCode);
                    }

                    JsonObject dataObj = root != null ? GetOptionalObject(root, "data") : null;
                    // Signup start (202) and resend-signup-code expose their fields at the top level of root
                    return (dataObj ?? root, msg);
                }
            }
        }

        private void EstablishAuthenticatedSession(string token, KlyraUserProfile profile)
        {
            _sessionToken = token;
            CurrentUser = profile;
            SaveSessionToVault(profile.Email, token);
            _ = SaveProfileCacheAsync();
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
        }

        private void EnsureSignedIn()
        {
            if (!IsAuthenticated)
            {
                throw new KlyraApiException("Você precisa entrar na sua Klyra Account primeiro.", 401);
            }
        }

        private static string BuildSystemAcceptLanguageHeader()
        {
            try
            {
                string activeHeader = LocalizationService.Instance.BuildAcceptLanguageHeader();
                if (!string.IsNullOrWhiteSpace(activeHeader))
                {
                    return activeHeader;
                }
            }
            catch { }

            string fallback = CultureInfo.CurrentUICulture?.Name;
            return string.IsNullOrWhiteSpace(fallback) ? "en-US,en;q=0.9" : fallback;
        }

        internal static string GetOptionalString(JsonObject obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out IJsonValue val) && val.ValueType == JsonValueType.String)
            {
                return val.GetString();
            }
            return null;
        }

        internal static bool GetOptionalBool(JsonObject obj, string key, bool defaultValue = false)
        {
            if (obj != null && obj.TryGetValue(key, out IJsonValue val))
            {
                if (val.ValueType == JsonValueType.Boolean) return val.GetBoolean();
                if (val.ValueType == JsonValueType.Number) return ((int)val.GetNumber()) != 0;
            }
            return defaultValue;
        }

        internal static JsonObject GetOptionalObject(JsonObject obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out IJsonValue val) && val.ValueType == JsonValueType.Object)
            {
                return val.GetObject();
            }
            return null;
        }

        internal static JsonArray GetOptionalArray(JsonObject obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out IJsonValue val) && val.ValueType == JsonValueType.Array)
            {
                return val.GetArray();
            }
            return null;
        }
    }
}

