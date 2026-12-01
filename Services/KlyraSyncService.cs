using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Models;

namespace Klyra_Remastered.Services
{
    public sealed class KlyraSyncService
    {
        public static KlyraSyncService Instance { get; } = new KlyraSyncService();

        private readonly SemaphoreSlim _syncLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource _debounceCts;
        private Timer _periodicFiveMinTimer;
        private bool _listenersAttached;
        private bool _isApplyingRemote;

        public bool IsSyncing { get; private set; }
        public DateTimeOffset? LastSyncedAtLocal { get; private set; }
        public string LastErrorMessage { get; private set; }

        public event EventHandler SyncStatusChanged;

        private KlyraSyncService() { }

        public string StatusSummary
        {
            get
            {
                if (!KlyraAccountService.Instance.IsAuthenticated)
                    return L.T("Sync_NotConnected");
                if (!BrowserDataService.Instance.Settings.SyncEnabled)
                    return L.T("Sync_Paused");
                if (IsSyncing)
                    return L.T("Sync_Syncing");
                if (!string.IsNullOrWhiteSpace(LastErrorMessage))
                    return LastErrorMessage;
                if (LastSyncedAtLocal.HasValue)
                    return L.F("Sync_SyncedAt", LastSyncedAtLocal.Value.LocalDateTime.ToString("HH:mm"));
                return L.T("Sync_Active");
            }
        }

        public void AttachListeners()
        {
            if (_listenersAttached) return;
            _listenersAttached = true;

            BrowserDataService.Instance.FavoritesChanged += OnLocalCoreDataChanged;
            BrowserDataService.Instance.SetAsideChanged += OnLocalCoreDataChanged;
            BrowserDataService.Instance.SettingsChanged += OnLocalCoreDataChanged;
            BrowserDataService.Instance.HistoryChanged += OnLocalHistoryOrAutofillChanged;
            AutofillService.Instance.AutofillChanged += OnLocalHistoryOrAutofillChanged;
            KlyraAccountService.Instance.AuthStateChanged += OnAuthStateChanged;

            // Periodic automatic full sync every 5 minutes
            _periodicFiveMinTimer = new Timer(
                OnPeriodicTimerTick,
                null,
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(5));
        }

        private async void OnPeriodicTimerTick(object state)
        {
            if (!KlyraAccountService.Instance.IsAuthenticated) return;
            if (!BrowserDataService.Instance.Settings.SyncEnabled) return;
            if (IsSyncing) return;

            try
            {
                await KlyraAccountService.Instance.RefreshProfileAsync();
            }
            catch { }

            try
            {
                await SyncNowAsync();
            }
            catch { }
        }

        private void OnAuthStateChanged(object sender, EventArgs e)
        {
            if (!KlyraAccountService.Instance.IsAuthenticated)
            {
                CancelPendingDebounce();
                IsSyncing = false;
                LastErrorMessage = null;
                LastSyncedAtLocal = null;
            }
            SyncStatusChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnLocalCoreDataChanged(object sender, EventArgs e)
        {
            if (_isApplyingRemote) return;
            if (!KlyraAccountService.Instance.IsAuthenticated) return;
            if (!BrowserDataService.Instance.Settings.SyncEnabled)
            {
                SyncStatusChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            ScheduleDebouncedPush();
        }

        private void OnLocalHistoryOrAutofillChanged(object sender, EventArgs e)
        {
            if (_isApplyingRemote) return;
            if (!KlyraAccountService.Instance.IsAuthenticated) return;
            if (!BrowserDataService.Instance.Settings.SyncEnabled) return;
            if (!BrowserDataService.Instance.Settings.SyncHistoryAndAutofillEnabled) return;

            ScheduleDebouncedPush();
        }

        private void CancelPendingDebounce()
        {
            try
            {
                _debounceCts?.Cancel();
                _debounceCts?.Dispose();
            }
            catch { }
            _debounceCts = null;
        }

        public void ScheduleDebouncedPush()
        {
            CancelPendingDebounce();
            var cts = new CancellationTokenSource();
            _debounceCts = cts;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), cts.Token);
                    if (!cts.Token.IsCancellationRequested)
                    {
                        await PushSnapshotAsync();
                    }
                }
                catch (TaskCanceledException)
                {
                    // Debounced by newer local mutation
                }
                catch
                {
                    // Handled inside PushSnapshotAsync
                }
            });
        }

        // =====================================================================
        // PULL + NON-DESTRUCTIVE MERGE (FAVORITES, SET-ASIDE, SETTINGS, HISTORY, AUTOFILL)
        // =====================================================================
        public async Task<bool> PullAndMergeAsync()
        {
            if (!KlyraAccountService.Instance.IsAuthenticated) return false;
            if (!BrowserDataService.Instance.Settings.SyncEnabled) return false;

            CancelPendingDebounce();
            await _syncLock.WaitAsync();
            try
            {
                SetSyncingState(true, null);

                (JsonObject data, _) = await KlyraAccountService.Instance.SendApiJsonAsync(
                    HttpMethod.Get, "api/sync/pull", null, useBearer: true);

                JsonArray remoteFavorites = KlyraAccountService.GetOptionalArray(data, "favorites_json");
                JsonArray remoteSetAside = KlyraAccountService.GetOptionalArray(data, "set_aside_tabs_json");
                JsonObject remoteSettings = KlyraAccountService.GetOptionalObject(data, "settings_json");
                JsonArray remoteHistory = KlyraAccountService.GetOptionalArray(data, "history_json");
                JsonArray remoteAutofill = KlyraAccountService.GetOptionalArray(data, "autofill_json");
                string updatedAtStr = KlyraAccountService.GetOptionalString(data, "updated_at");

                bool needFollowUpPush = false;

                var dispatcher = Windows.ApplicationModel.Core.CoreApplication.MainView?.CoreWindow?.Dispatcher;
                if (dispatcher != null)
                {
                    var tcs = new TaskCompletionSource<bool>();
                    await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, async () =>
                    {
                        try
                        {
                            bool pushNeeded = await ApplyMergedRemoteDataOnUiThreadAsync(
                                remoteFavorites,
                                remoteSetAside,
                                remoteSettings,
                                remoteHistory,
                                remoteAutofill);
                            tcs.TrySetResult(pushNeeded);
                        }
                        catch (Exception ex)
                        {
                            tcs.TrySetException(ex);
                        }
                    });
                    needFollowUpPush = await tcs.Task;
                }

                UpdateLastSyncTimestamp(updatedAtStr);
                SetSyncingState(false, null);

                if (needFollowUpPush)
                {
                    await PushSnapshotInternalUnlockedAsync();
                }

                return true;
            }
            catch (KlyraApiException ex)
            {
                SetSyncingState(false, ex.Message);
                return false;
            }
            catch
            {
                SetSyncingState(false, "Falha ao sincronizar");
                return false;
            }
            finally
            {
                _syncLock.Release();
            }
        }

        private async Task<bool> ApplyMergedRemoteDataOnUiThreadAsync(
            JsonArray remoteFavorites,
            JsonArray remoteSetAside,
            JsonObject remoteSettings,
            JsonArray remoteHistory,
            JsonArray remoteAutofill)
        {
            _isApplyingRemote = true;
            try
            {
                var dataService = BrowserDataService.Instance;
                var autofillService = AutofillService.Instance;

                bool remoteFavChangedLocal = false;
                bool remoteSetAsideChangedLocal = false;
                bool remoteHistoryChangedLocal = false;
                bool remoteAutofillChangedLocal = false;

                var remoteFavUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 1. Merge Favorites
                if (remoteFavorites != null)
                {
                    foreach (IJsonValue val in remoteFavorites)
                    {
                        if (val.ValueType != JsonValueType.Object) continue;
                        FavoriteItem remoteItem = FavoriteItem.FromJson(val.GetObject());
                        if (string.IsNullOrWhiteSpace(remoteItem.Url)) continue;

                        string normUrl = NormalizeUrlKey(remoteItem.Url);
                        remoteFavUrls.Add(normUrl);

                        var localMatch = dataService.Favorites.FirstOrDefault(f => NormalizeUrlKey(f.Url) == normUrl);
                        if (localMatch == null)
                        {
                            if (string.IsNullOrWhiteSpace(remoteItem.Title))
                                remoteItem.Title = UrlHelper.ExtractDomain(remoteItem.Url);
                            if (string.IsNullOrWhiteSpace(remoteItem.FaviconUrl))
                                remoteItem.FaviconUrl = UrlHelper.GetFaviconServiceUrl(remoteItem.Url);
                            dataService.Favorites.Add(remoteItem);
                            remoteFavChangedLocal = true;
                        }
                    }
                }

                if (remoteFavChangedLocal)
                {
                    await dataService.SaveFavoritesAsync();
                }

                bool localHasExtraFavorites = dataService.Favorites.Any(f =>
                    !string.IsNullOrWhiteSpace(f.Url) && !remoteFavUrls.Contains(NormalizeUrlKey(f.Url)));

                // 2. Merge Set-Aside Tabs
                var remoteTabKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (remoteSetAside != null && remoteSetAside.Count > 0)
                {
                    var flatGroupedBuckets = new Dictionary<string, SetAsideGroup>(StringComparer.OrdinalIgnoreCase);

                    foreach (IJsonValue val in remoteSetAside)
                    {
                        if (val.ValueType != JsonValueType.Object) continue;
                        JsonObject obj = val.GetObject();

                        if (obj.ContainsKey("tabs") && obj["tabs"].ValueType == JsonValueType.Array)
                        {
                            SetAsideGroup remoteGroup = SetAsideGroup.FromJson(obj);
                            foreach (var rt in remoteGroup.Tabs)
                            {
                                if (!string.IsNullOrWhiteSpace(rt.Url))
                                    remoteTabKeys.Add(NormalizeUrlKey(rt.Url));
                            }

                            if (remoteGroup.Tabs.Count > 0 &&
                                !dataService.SetAsideGroups.Any(g => string.Equals(g.Id, remoteGroup.Id, StringComparison.OrdinalIgnoreCase)))
                            {
                                dataService.SetAsideGroups.Add(remoteGroup);
                                remoteSetAsideChangedLocal = true;
                            }
                        }
                        else
                        {
                            string url = KlyraAccountService.GetOptionalString(obj, "url");
                            if (string.IsNullOrWhiteSpace(url)) continue;

                            string norm = NormalizeUrlKey(url);
                            remoteTabKeys.Add(norm);

                            bool alreadyInLocalGroups = dataService.SetAsideGroups.Any(g =>
                                g.Tabs.Any(t => NormalizeUrlKey(t.Url) == norm));
                            if (alreadyInLocalGroups) continue;

                            string groupId = KlyraAccountService.GetOptionalString(obj, "groupId") ?? "synced_cloud_group";
                            if (!flatGroupedBuckets.TryGetValue(groupId, out SetAsideGroup bucket))
                            {
                                DateTimeOffset created = DateTimeOffset.UtcNow;
                                if (obj.TryGetValue("groupCreatedAtUtc", out var ts) && ts.ValueType == JsonValueType.Number)
                                {
                                    created = DateTimeOffset.FromUnixTimeSeconds((long)ts.GetNumber());
                                }
                                bucket = new SetAsideGroup
                                {
                                    Id = groupId,
                                    CreatedAtUtc = created
                                };
                                flatGroupedBuckets[groupId] = bucket;
                            }

                            string title = KlyraAccountService.GetOptionalString(obj, "title");
                            string accent = KlyraAccountService.GetOptionalString(obj, "accentHex") ?? UrlHelper.PickAccentHex(url);
                            bucket.Tabs.Add(new SetAsideTabEntry
                            {
                                Id = KlyraAccountService.GetOptionalString(obj, "id") ?? Guid.NewGuid().ToString("N"),
                                GroupId = groupId,
                                Title = string.IsNullOrWhiteSpace(title) ? UrlHelper.ExtractDomain(url) : title,
                                Url = url,
                                AccentHex = accent
                            });
                        }
                    }

                    foreach (var bucket in flatGroupedBuckets.Values)
                    {
                        if (bucket.Tabs.Count > 0)
                        {
                            var existingGroup = dataService.SetAsideGroups.FirstOrDefault(g =>
                                string.Equals(g.Id, bucket.Id, StringComparison.OrdinalIgnoreCase));
                            if (existingGroup != null)
                            {
                                foreach (var t in bucket.Tabs)
                                    existingGroup.Tabs.Add(t);
                                existingGroup.NotifyHeaderChanged();
                            }
                            else
                            {
                                dataService.SetAsideGroups.Add(bucket);
                            }
                            remoteSetAsideChangedLocal = true;
                        }
                    }
                }

                if (remoteSetAsideChangedLocal)
                {
                    await dataService.SaveSetAsideGroupsAsync();
                }

                bool localHasExtraSetAside = dataService.SetAsideGroups.Any(g =>
                    g.Tabs.Any(t => !string.IsNullOrWhiteSpace(t.Url) && !remoteTabKeys.Contains(NormalizeUrlKey(t.Url))));

                // 3. Merge Settings
                bool remoteHadSettings = remoteSettings != null && remoteSettings.Keys.Count > 0;
                if (remoteHadSettings)
                {
                    bool keepSyncEnabled = dataService.Settings.SyncEnabled;
                    bool keepSyncHa = dataService.Settings.SyncHistoryAndAutofillEnabled;
                    bool keepFormAutofill = dataService.Settings.EnableFormAutofill;

                    BrowserSettings merged = BrowserSettings.FromJson(remoteSettings);
                    if (!remoteSettings.ContainsKey("homePageUrl"))
                        merged.HomePageUrl = dataService.Settings.HomePageUrl;
                    if (!remoteSettings.ContainsKey("showHomeButton"))
                        merged.ShowHomeButton = dataService.Settings.ShowHomeButton;
                    if (!remoteSettings.ContainsKey("showFavoritesBar"))
                        merged.ShowFavoritesBar = dataService.Settings.ShowFavoritesBar;
                    if (!remoteSettings.ContainsKey("searchEngine"))
                        merged.SearchEngine = dataService.Settings.SearchEngine;
                    if (!remoteSettings.ContainsKey("openWith"))
                        merged.OpenWith = dataService.Settings.OpenWith;
                    if (!remoteSettings.ContainsKey("showTopSitesOnNewTab"))
                        merged.ShowTopSitesOnNewTab = dataService.Settings.ShowTopSitesOnNewTab;

                    merged.SyncEnabled = keepSyncEnabled;
                    merged.SyncHistoryAndAutofillEnabled = remoteSettings.ContainsKey("syncHistoryAndAutofillEnabled")
                        ? merged.SyncHistoryAndAutofillEnabled
                        : keepSyncHa;
                    merged.EnableFormAutofill = remoteSettings.ContainsKey("enableFormAutofill")
                        ? merged.EnableFormAutofill
                        : keepFormAutofill;

                    dataService.Settings.Theme = merged.Theme;
                    dataService.Settings.SearchEngine = merged.SearchEngine;
                    dataService.Settings.OpenWith = merged.OpenWith;
                    dataService.Settings.ShowHomeButton = merged.ShowHomeButton;
                    dataService.Settings.HomePageUrl = merged.HomePageUrl;
                    dataService.Settings.ShowFavoritesBar = merged.ShowFavoritesBar;
                    dataService.Settings.ShowTopSitesOnNewTab = merged.ShowTopSitesOnNewTab;
                    dataService.Settings.SyncHistoryAndAutofillEnabled = merged.SyncHistoryAndAutofillEnabled;
                    dataService.Settings.EnableFormAutofill = merged.EnableFormAutofill;
                    if (remoteSettings.ContainsKey("language"))
                    {
                        dataService.Settings.AppLanguage = merged.AppLanguage;
                        LocalizationService.Instance.ApplyLanguagePreference(merged.AppLanguage, notify: true);
                    }
                    await dataService.SaveSettingsAsync();
                }

                bool localHasExtraHistory = false;
                bool localHasExtraAutofill = false;

                if (dataService.Settings.SyncHistoryAndAutofillEnabled)
                {
                    // 4. Merge History (deduplicating URLs on the same timestamp)
                    var remoteHistoryFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var existingLocalFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var lh in dataService.History)
                    {
                        existingLocalFingerprints.Add(BuildHistoryKey(lh.Url, lh.VisitedAtUtc));
                    }

                    if (remoteHistory != null && remoteHistory.Count > 0)
                    {
                        var mergedList = dataService.History.ToList();

                        foreach (IJsonValue val in remoteHistory)
                        {
                            if (val.ValueType != JsonValueType.Object) continue;
                            JsonObject hObj = val.GetObject();

                            string url = KlyraAccountService.GetOptionalString(hObj, "url");
                            if (string.IsNullOrWhiteSpace(url)) continue;

                            string title = KlyraAccountService.GetOptionalString(hObj, "title");
                            DateTimeOffset visitedUtc = DateTimeOffset.UtcNow;

                            string visitedAtIso = KlyraAccountService.GetOptionalString(hObj, "visited_at");
                            if (!string.IsNullOrWhiteSpace(visitedAtIso) && DateTimeOffset.TryParse(visitedAtIso, out DateTimeOffset parsedIso))
                            {
                                visitedUtc = parsedIso.ToUniversalTime();
                            }
                            else if (hObj.TryGetValue("visitedAtUtc", out var tsNum) && tsNum.ValueType == JsonValueType.Number)
                            {
                                visitedUtc = DateTimeOffset.FromUnixTimeSeconds((long)tsNum.GetNumber());
                            }

                            string hKey = BuildHistoryKey(url, visitedUtc);
                            remoteHistoryFingerprints.Add(hKey);

                            if (!existingLocalFingerprints.Contains(hKey))
                            {
                                existingLocalFingerprints.Add(hKey);
                                mergedList.Add(new HistoryItem
                                {
                                    Title = string.IsNullOrWhiteSpace(title) ? url : title,
                                    Url = url,
                                    VisitedAtUtc = visitedUtc
                                });
                                remoteHistoryChangedLocal = true;
                            }
                        }

                        if (remoteHistoryChangedLocal)
                        {
                            var sorted = mergedList
                                .OrderByDescending(h => h.VisitedAtUtc)
                                .Take(500)
                                .ToList();

                            dataService.History.Clear();
                            foreach (var item in sorted)
                            {
                                dataService.History.Add(item);
                            }
                            await dataService.SaveHistoryAsync();
                        }
                    }

                    localHasExtraHistory = dataService.History.Any(h =>
                        !string.IsNullOrWhiteSpace(h.Url) && !remoteHistoryFingerprints.Contains(BuildHistoryKey(h.Url, h.VisitedAtUtc)));

                    // 5. Merge Autofill Entries
                    var remoteAutofillKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (remoteAutofill != null && remoteAutofill.Count > 0)
                    {
                        foreach (IJsonValue val in remoteAutofill)
                        {
                            if (val.ValueType != JsonValueType.Object) continue;
                            AutofillEntry remoteEntry = AutofillEntry.FromJson(val.GetObject());
                            if (!remoteEntry.HasAnyValue) continue;

                            string key = remoteEntry.GetDedupeKey();
                            remoteAutofillKeys.Add(key);

                            if (!autofillService.ContainsEquivalent(remoteEntry))
                            {
                                autofillService.Entries.Add(remoteEntry);
                                remoteAutofillChangedLocal = true;
                            }
                        }

                        if (remoteAutofillChangedLocal)
                        {
                            await autofillService.SaveAsync();
                        }
                    }

                    localHasExtraAutofill = autofillService.Entries.Any(e =>
                        e.HasAnyValue && !remoteAutofillKeys.Contains(e.GetDedupeKey()));
                }

                return localHasExtraFavorites ||
                       localHasExtraSetAside ||
                       localHasExtraHistory ||
                       localHasExtraAutofill ||
                       !remoteHadSettings;
            }
            finally
            {
                _isApplyingRemote = false;
            }
        }

        // =====================================================================
        // PUSH FULL SNAPSHOT & MANUAL SYNC NOW
        // =====================================================================
        public async Task<bool> SyncNowAsync()
        {
            if (!KlyraAccountService.Instance.IsAuthenticated) return false;
            CancelPendingDebounce();

            try
            {
                await KlyraAccountService.Instance.RefreshProfileAsync();
            }
            catch { }

            await PullAndMergeAsync();
            return await PushSnapshotAsync();
        }

        public async Task<bool> PushSnapshotAsync()
        {
            if (!KlyraAccountService.Instance.IsAuthenticated) return false;
            if (!BrowserDataService.Instance.Settings.SyncEnabled) return false;

            await _syncLock.WaitAsync();
            try
            {
                return await PushSnapshotInternalUnlockedAsync();
            }
            finally
            {
                _syncLock.Release();
            }
        }

        private async Task<bool> PushSnapshotInternalUnlockedAsync()
        {
            try
            {
                SetSyncingState(true, null);

                JsonObject payload = await BuildPushPayloadOnUiThreadAsync();
                (JsonObject data, _) = await KlyraAccountService.Instance.SendApiJsonAsync(
                    HttpMethod.Post, "api/sync/push", payload, useBearer: true);

                string updatedAt = KlyraAccountService.GetOptionalString(data, "updated_at");
                UpdateLastSyncTimestamp(updatedAt);
                SetSyncingState(false, null);
                return true;
            }
            catch (KlyraApiException ex)
            {
                SetSyncingState(false, ex.Message);
                return false;
            }
            catch
            {
                SetSyncingState(false, "Falha ao enviar dados de sincronização");
                return false;
            }
        }

        public async Task<string> ClearCloudSyncDataAsync(string confirmation = "yes")
        {
            if (!KlyraAccountService.Instance.IsAuthenticated)
            {
                throw new KlyraApiException("Você precisa entrar na sua Klyra Account primeiro.", 401);
            }

            if (!string.Equals(confirmation?.Trim(), "yes", StringComparison.Ordinal))
            {
                throw new KlyraApiException("Digite exatamente \"yes\" para confirmar a limpeza dos dados na nuvem.");
            }

            CancelPendingDebounce();
            await _syncLock.WaitAsync();
            try
            {
                SetSyncingState(true, null);
                var confirmPayload = new JsonObject();
                confirmPayload["confirm"] = JsonValue.CreateStringValue("yes");

                (JsonObject data, string msg) = await KlyraAccountService.Instance.SendApiJsonAsync(
                    HttpMethod.Post, "api/sync/clear", confirmPayload, useBearer: true);
                string updatedAt = KlyraAccountService.GetOptionalString(data, "updated_at");
                UpdateLastSyncTimestamp(updatedAt);
                SetSyncingState(false, null);
                return !string.IsNullOrWhiteSpace(msg) ? msg : "Dados sincronizados na nuvem apagados com sucesso.";
            }
            catch (Exception ex)
            {
                SetSyncingState(false, ex.Message);
                throw;
            }
            finally
            {
                _syncLock.Release();
            }
        }

        private async Task<JsonObject> BuildPushPayloadOnUiThreadAsync()
        {
            var dispatcher = Windows.ApplicationModel.Core.CoreApplication.MainView?.CoreWindow?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                var tcs = new TaskCompletionSource<JsonObject>();
                await dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    tcs.TrySetResult(BuildPushPayloadCore());
                });
                return await tcs.Task;
            }
            return BuildPushPayloadCore();
        }

        private static JsonObject BuildPushPayloadCore()
        {
            var ds = BrowserDataService.Instance;
            var af = AutofillService.Instance;

            // 1. favorites_json
            var favArray = new JsonArray();
            foreach (var f in ds.Favorites)
            {
                if (string.IsNullOrWhiteSpace(f.Url)) continue;
                favArray.Add(f.ToJson());
            }

            // 2. set_aside_tabs_json (<250KB, no binary thumbnails)
            var setAsideArray = new JsonArray();
            foreach (var group in ds.SetAsideGroups)
            {
                long groupTs = group.CreatedAtUtc.ToUnixTimeSeconds();
                foreach (var tab in group.Tabs)
                {
                    if (string.IsNullOrWhiteSpace(tab.Url)) continue;
                    var item = new JsonObject();
                    item["id"] = JsonValue.CreateStringValue(tab.Id ?? Guid.NewGuid().ToString("N"));
                    item["url"] = JsonValue.CreateStringValue(tab.Url);
                    item["title"] = JsonValue.CreateStringValue(tab.Title ?? UrlHelper.ExtractDomain(tab.Url));
                    item["groupId"] = JsonValue.CreateStringValue(group.Id);
                    item["groupCreatedAtUtc"] = JsonValue.CreateNumberValue(groupTs);
                    item["accentHex"] = JsonValue.CreateStringValue(tab.AccentHex ?? "#0078D7");
                    setAsideArray.Add(item);
                }
            }

            // 3. settings_json
            var settingsObj = new JsonObject();
            settingsObj["theme"] = JsonValue.CreateStringValue(ds.Settings.Theme == AppThemeMode.Dark ? "dark" : "light");
            settingsObj["searchEngine"] = JsonValue.CreateNumberValue((int)ds.Settings.SearchEngine);
            settingsObj["openWith"] = JsonValue.CreateNumberValue((int)ds.Settings.OpenWith);
            settingsObj["showHomeButton"] = JsonValue.CreateBooleanValue(ds.Settings.ShowHomeButton);
            settingsObj["homePageUrl"] = JsonValue.CreateStringValue(ds.Settings.HomePageUrl ?? "https://www.bing.com");
            settingsObj["showFavoritesBar"] = JsonValue.CreateBooleanValue(ds.Settings.ShowFavoritesBar);
            settingsObj["showTopSitesOnNewTab"] = JsonValue.CreateBooleanValue(ds.Settings.ShowTopSitesOnNewTab);
            settingsObj["syncHistoryAndAutofillEnabled"] = JsonValue.CreateBooleanValue(ds.Settings.SyncHistoryAndAutofillEnabled);
            settingsObj["enableFormAutofill"] = JsonValue.CreateBooleanValue(ds.Settings.EnableFormAutofill);
            settingsObj["language"] = JsonValue.CreateStringValue(ds.Settings.AppLanguage ?? "system");

            var root = new JsonObject();
            root["favorites_json"] = favArray;
            root["set_aside_tabs_json"] = setAsideArray;
            root["settings_json"] = settingsObj;

            // 4 & 5. history_json (up to 500 recent items, <240KB) & autofill_json
            if (ds.Settings.SyncHistoryAndAutofillEnabled)
            {
                var historyArray = new JsonArray();
                int approxBytes = 2;
                foreach (var h in ds.History.Take(500))
                {
                    if (string.IsNullOrWhiteSpace(h.Url)) continue;
                    var hObj = new JsonObject();
                    hObj["url"] = JsonValue.CreateStringValue(h.Url);
                    hObj["title"] = JsonValue.CreateStringValue(h.Title ?? string.Empty);
                    hObj["visited_at"] = JsonValue.CreateStringValue(h.VisitedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));

                    string itemJson = hObj.Stringify();
                    if (approxBytes + itemJson.Length + 2 > 240 * 1024)
                    {
                        break;
                    }
                    approxBytes += itemJson.Length + 1;
                    historyArray.Add(hObj);
                }

                root["history_json"] = historyArray;
                root["autofill_json"] = af.ToJsonArray();
            }

            return root;
        }

        private void UpdateLastSyncTimestamp(string isoTimestamp)
        {
            if (!string.IsNullOrWhiteSpace(isoTimestamp) &&
                DateTimeOffset.TryParse(isoTimestamp, out DateTimeOffset parsed))
            {
                LastSyncedAtLocal = parsed.ToLocalTime();
            }
            else
            {
                LastSyncedAtLocal = DateTimeOffset.Now;
            }
        }

        private void SetSyncingState(bool syncing, string error)
        {
            IsSyncing = syncing;
            LastErrorMessage = error;

            var dispatcher = Windows.ApplicationModel.Core.CoreApplication.MainView?.CoreWindow?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                var ignored = dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    SyncStatusChanged?.Invoke(this, EventArgs.Empty);
                });
            }
            else
            {
                SyncStatusChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private static string NormalizeUrlKey(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            return url.Trim().TrimEnd('/').ToLowerInvariant();
        }

        private static string BuildHistoryKey(string url, DateTimeOffset visitedUtc)
        {
            return $"{NormalizeUrlKey(url)}|{visitedUtc.ToUnixTimeSeconds()}";
        }
    }
}
