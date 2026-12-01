using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Data.Json;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Models;

namespace Klyra_Remastered.Services
{
    public sealed class BrowserDataService
    {
        public static BrowserDataService Instance { get; } = new BrowserDataService();

        private const string SettingsFile = "settings.json";
        private const string FavoritesFile = "favorites.json";
        private const string ReadingListFile = "reading_list.json";
        private const string HistoryFile = "history.json";
        private const string DownloadsFile = "downloads.json";
        private const string TopSitesFile = "top_sites.json";
        private const string SetAsideFile = "set_aside_tabs.json";
        private const string RememberedInputsFile = "remembered_inputs.json";
        private const string RecentlyClosedFile = "recently_closed_tabs.json";

        private bool _isInitialized;

        public BrowserSettings Settings { get; private set; } = new BrowserSettings();
        public ObservableCollection<FavoriteItem> Favorites { get; } = new ObservableCollection<FavoriteItem>();
        public ObservableCollection<ReadingListItem> ReadingList { get; } = new ObservableCollection<ReadingListItem>();
        public ObservableCollection<HistoryItem> History { get; } = new ObservableCollection<HistoryItem>();
        public ObservableCollection<DownloadRecord> Downloads { get; } = new ObservableCollection<DownloadRecord>();
        public ObservableCollection<TopSiteItem> TopSites { get; } = new ObservableCollection<TopSiteItem>();
        public ObservableCollection<SetAsideGroup> SetAsideGroups { get; } = new ObservableCollection<SetAsideGroup>();
        public ObservableCollection<RecentlyClosedTabItem> RecentlyClosedTabs { get; } = new ObservableCollection<RecentlyClosedTabItem>();
        public List<RememberedInputEntry> RememberedInputs { get; } = new List<RememberedInputEntry>();

        public event EventHandler SettingsChanged;
        public event EventHandler FavoritesChanged;
        public event EventHandler ReadingListChanged;
        public event EventHandler HistoryChanged;
        public event EventHandler DownloadsChanged;
        public event EventHandler TopSitesChanged;
        public event EventHandler SetAsideChanged;
        public event EventHandler RecentlyClosedChanged;

        private BrowserDataService() { }

        public async Task InitializeAsync()
        {
            if (_isInitialized) return;
            _isInitialized = true;

            // Load Settings
            JsonObject settingsJson = await StorageService.ReadJsonObjectAsync(SettingsFile);
            if (settingsJson != null)
            {
                Settings = BrowserSettings.FromJson(settingsJson);
            }
            else
            {
                Settings.AppLanguage = LocalizationService.Instance.SelectedPreference;
            }
            LocalizationService.Instance.ApplyLanguagePreference(Settings.AppLanguage, notify: false);

            // Load Favorites
            JsonArray favArr = await StorageService.ReadJsonArrayAsync(FavoritesFile);
            if (favArr != null)
            {
                foreach (IJsonValue v in favArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                        Favorites.Add(FavoriteItem.FromJson(v.GetObject()));
                }
            }

            // Load Reading List
            JsonArray rlArr = await StorageService.ReadJsonArrayAsync(ReadingListFile);
            if (rlArr != null)
            {
                foreach (IJsonValue v in rlArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                        ReadingList.Add(ReadingListItem.FromJson(v.GetObject()));
                }
            }

            // Load History
            JsonArray histArr = await StorageService.ReadJsonArrayAsync(HistoryFile);
            if (histArr != null)
            {
                foreach (IJsonValue v in histArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                        History.Add(HistoryItem.FromJson(v.GetObject()));
                }
            }

            // Load Downloads
            JsonArray dlArr = await StorageService.ReadJsonArrayAsync(DownloadsFile);
            if (dlArr != null)
            {
                foreach (IJsonValue v in dlArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                        Downloads.Add(DownloadRecord.FromJson(v.GetObject()));
                }
            }

            // Load Top Sites (or seed defaults)
            JsonArray topArr = await StorageService.ReadJsonArrayAsync(TopSitesFile);
            if (topArr != null && topArr.Count > 0)
            {
                foreach (IJsonValue v in topArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                        TopSites.Add(TopSiteItem.FromJson(v.GetObject()));
                }
            }
            else
            {
                SeedDefaultTopSites();
                await SaveTopSitesAsync();
            }

            // Load Set-Aside Tab Groups & Previews
            JsonArray saArr = await StorageService.ReadJsonArrayAsync(SetAsideFile);
            if (saArr != null)
            {
                foreach (IJsonValue v in saArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                    {
                        SetAsideGroup group = SetAsideGroup.FromJson(v.GetObject());
                        foreach (var tab in group.Tabs)
                        {
                            if (!string.IsNullOrEmpty(tab.ThumbnailFileName))
                            {
                                tab.ThumbnailImage = await StorageService.LoadPreviewBitmapAsync(tab.ThumbnailFileName);
                            }
                        }
                        if (group.Tabs.Count > 0)
                        {
                            SetAsideGroups.Add(group);
                        }
                    }
                }
            }

            // Load Remembered Searches & Web Addresses
            JsonArray remArr = await StorageService.ReadJsonArrayAsync(RememberedInputsFile);
            if (remArr != null)
            {
                foreach (IJsonValue v in remArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                    {
                        var entry = RememberedInputEntry.FromJson(v.GetObject());
                        if (!string.IsNullOrWhiteSpace(entry.Text))
                        {
                            RememberedInputs.Add(entry);
                        }
                    }
                }
            }

            // Load Recently Closed Tabs (up to 30)
            JsonArray closedArr = await StorageService.ReadJsonArrayAsync(RecentlyClosedFile);
            if (closedArr != null)
            {
                foreach (IJsonValue v in closedArr)
                {
                    if (v.ValueType == JsonValueType.Object)
                    {
                        var item = RecentlyClosedTabItem.FromJson(v.GetObject());
                        if (!string.IsNullOrWhiteSpace(item.Url))
                        {
                            RecentlyClosedTabs.Add(item);
                        }
                    }
                }
            }
        }

        private void SeedDefaultTopSites()
        {
            TopSites.Clear();
            TopSites.Add(new TopSiteItem { Title = "Bing", Url = "https://www.bing.com", IsPinned = true, AccentHex = "#008272" });
            TopSites.Add(new TopSiteItem { Title = "Wikipédia", Url = "https://pt.wikipedia.org", IsPinned = true, AccentHex = "#3A3A3A" });
            TopSites.Add(new TopSiteItem { Title = "GitHub", Url = "https://github.com", IsPinned = true, AccentHex = "#24292E" });
            TopSites.Add(new TopSiteItem { Title = "YouTube", Url = "https://www.youtube.com", IsPinned = true, AccentHex = "#C50F1F" });
            TopSites.Add(new TopSiteItem { Title = "Microsoft Learn", Url = "https://learn.microsoft.com", IsPinned = false, AccentHex = "#0078D7" });
            TopSites.Add(new TopSiteItem { Title = "MSN Notícias", Url = "https://www.msn.com/pt-br", IsPinned = false, AccentHex = "#0063B1" });
            TopSites.Add(new TopSiteItem { Title = "DuckDuckGo", Url = "https://duckduckgo.com", IsPinned = false, AccentHex = "#D83B01" });
            TopSites.Add(new TopSiteItem { Title = "Reddit", Url = "https://www.reddit.com", IsPinned = false, AccentHex = "#CA5010" });
        }

        // ==================== SETTINGS ====================
        public async Task SaveSettingsAsync()
        {
            await StorageService.WriteJsonAsync(SettingsFile, Settings.ToJson());
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        // ==================== FAVORITES ====================
        public bool IsUrlFavorited(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            return Favorites.Any(f => string.Equals(f.Url?.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        }

        public async Task AddOrUpdateFavoriteAsync(string title, string url, string folderName, bool showOnBar)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            var existing = Favorites.FirstOrDefault(f => string.Equals(f.Url?.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Title = string.IsNullOrWhiteSpace(title) ? url : title;
                existing.FolderName = string.IsNullOrWhiteSpace(folderName) ? "Favoritos" : folderName;
                existing.IsOnFavoritesBar = showOnBar;
            }
            else
            {
                Favorites.Insert(0, new FavoriteItem
                {
                    Title = string.IsNullOrWhiteSpace(title) ? url : title,
                    Url = url,
                    FolderName = string.IsNullOrWhiteSpace(folderName) ? "Favoritos" : folderName,
                    FaviconUrl = UrlHelper.GetFaviconServiceUrl(url),
                    IsOnFavoritesBar = showOnBar,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                });
            }
            await SaveFavoritesAsync();
        }

        public async Task RemoveFavoriteAsync(FavoriteItem item)
        {
            if (item == null) return;
            Favorites.Remove(item);
            await SaveFavoritesAsync();
        }

        public async Task SaveFavoritesAsync()
        {
            var arr = new JsonArray();
            foreach (var f in Favorites) arr.Add(f.ToJson());
            await StorageService.WriteJsonAsync(FavoritesFile, arr);
            FavoritesChanged?.Invoke(this, EventArgs.Empty);
        }

        public string ExportFavoritesToHtml()
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE NETSCAPE-Bookmark-file-1>");
            sb.AppendLine("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">");
            sb.AppendLine("<TITLE>Favoritos - Klyra Spartan</TITLE>");
            sb.AppendLine("<H1>Favoritos</H1>");
            sb.AppendLine("<DL><p>");
            foreach (var fav in Favorites)
            {
                long ts = fav.CreatedAtUtc.ToUnixTimeSeconds();
                sb.AppendLine($"    <DT><A HREF=\"{WebUtility.HtmlEncode(fav.Url)}\" ADD_DATE=\"{ts}\">{WebUtility.HtmlEncode(fav.Title)}</A>");
            }
            sb.AppendLine("</DL><p>");
            return sb.ToString();
        }

        public async Task<int> ImportFavoritesFromHtmlAsync(string html)
        {
            if (string.IsNullOrWhiteSpace(html)) return 0;
            int added = 0;
            var regex = new Regex("<A\\s+[^>]*HREF\\s*=\\s*\"([^\"]+)\"[^>]*>(.*?)</A>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            foreach (Match m in regex.Matches(html))
            {
                string url = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                string title = WebUtility.HtmlDecode(Regex.Replace(m.Groups[2].Value, "<.*?>", string.Empty)).Trim();
                if (!string.IsNullOrWhiteSpace(url) && !IsUrlFavorited(url))
                {
                    Favorites.Add(new FavoriteItem
                    {
                        Title = string.IsNullOrWhiteSpace(title) ? url : title,
                        Url = url,
                        FolderName = "Importados",
                        FaviconUrl = UrlHelper.GetFaviconServiceUrl(url),
                        IsOnFavoritesBar = false
                    });
                    added++;
                }
            }
            if (added > 0)
            {
                await SaveFavoritesAsync();
            }
            return added;
        }

        // ==================== READING LIST ====================
        public async Task AddReadingListItemAsync(string title, string url, string excerpt = "")
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            var existing = ReadingList.FirstOrDefault(r => string.Equals(r.Url?.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                ReadingList.Remove(existing);
            }
            ReadingList.Insert(0, new ReadingListItem
            {
                Title = string.IsNullOrWhiteSpace(title) ? url : title,
                Url = url,
                Domain = UrlHelper.ExtractDomain(url),
                Excerpt = excerpt ?? string.Empty,
                AccentHex = UrlHelper.PickAccentHex(url),
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            await SaveReadingListAsync();
        }

        public async Task RemoveReadingListItemAsync(ReadingListItem item)
        {
            if (item == null) return;
            ReadingList.Remove(item);
            await SaveReadingListAsync();
        }

        public async Task SaveReadingListAsync()
        {
            var arr = new JsonArray();
            foreach (var r in ReadingList) arr.Add(r.ToJson());
            await StorageService.WriteJsonAsync(ReadingListFile, arr);
            ReadingListChanged?.Invoke(this, EventArgs.Empty);
        }

        // ==================== HISTORY ====================
        public async Task RecordHistoryVisitAsync(string title, string url, bool isInPrivate)
        {
            if (isInPrivate || string.IsNullOrWhiteSpace(url)) return;
            if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Avoid duplicate consecutive entries within 2 minutes
            var first = History.FirstOrDefault();
            if (first != null &&
                string.Equals(first.Url, url, StringComparison.OrdinalIgnoreCase) &&
                (DateTimeOffset.UtcNow - first.VisitedAtUtc).TotalMinutes < 2)
            {
                if (!string.IsNullOrWhiteSpace(title)) first.Title = title;
                return;
            }

            History.Insert(0, new HistoryItem
            {
                Title = string.IsNullOrWhiteSpace(title) ? url : title,
                Url = url,
                VisitedAtUtc = DateTimeOffset.UtcNow
            });

            while (History.Count > 500)
            {
                History.RemoveAt(History.Count - 1);
            }

            await SaveHistoryAsync();
        }

        public List<HistoryGroup> GetGroupedHistory(string filter = null)
        {
            IEnumerable<HistoryItem> query = History;
            if (!string.IsNullOrWhiteSpace(filter))
            {
                string q = filter.Trim();
                query = query.Where(h =>
                    (h.Title != null && h.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (h.Url != null && h.Url.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            var groups = new List<HistoryGroup>();
            string[] order =
            {
                L.T("Hub_Hist_LastHour"),
                L.T("Hub_Hist_EarlierToday"),
                L.T("Hub_Hist_Yesterday"),
                L.T("Hub_Hist_LastWeek"),
                L.T("Hub_Hist_Older")
            };
            var map = new Dictionary<string, HistoryGroup>();

            foreach (var item in query)
            {
                string key = item.GroupTitle;
                if (!map.TryGetValue(key, out HistoryGroup g))
                {
                    g = new HistoryGroup { Header = key };
                    map[key] = g;
                }
                g.Items.Add(item);
            }

            foreach (string header in order)
            {
                if (map.TryGetValue(header, out HistoryGroup g) && g.Items.Count > 0)
                {
                    groups.Add(g);
                }
            }
            return groups;
        }

        public async Task RemoveHistoryItemAsync(HistoryItem item)
        {
            if (item == null) return;
            History.Remove(item);
            await SaveHistoryAsync();
        }

        public async Task ClearHistoryAsync()
        {
            History.Clear();
            RememberedInputs.Clear();
            RecentlyClosedTabs.Clear();
            await SaveHistoryAsync();
            await SaveRememberedInputsAsync();
            await SaveRecentlyClosedTabsAsync();
        }

        public async Task SaveHistoryAsync()
        {
            var arr = new JsonArray();
            foreach (var h in History) arr.Add(h.ToJson());
            await StorageService.WriteJsonAsync(HistoryFile, arr);
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        // ==================== DOWNLOADS ====================
        public async Task AddDownloadRecordAsync(DownloadRecord record, bool isInPrivate)
        {
            Downloads.Insert(0, record);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
            if (!isInPrivate)
            {
                await SaveDownloadsAsync();
            }
        }

        public async Task ClearDownloadsAsync()
        {
            for (int i = Downloads.Count - 1; i >= 0; i--)
            {
                if (!Downloads[i].IsInProgress)
                {
                    Downloads.RemoveAt(i);
                }
            }
            await SaveDownloadsAsync();
        }

        public async Task SaveDownloadsAsync()
        {
            var arr = new JsonArray();
            foreach (var d in Downloads) arr.Add(d.ToJson());
            await StorageService.WriteJsonAsync(DownloadsFile, arr);
            DownloadsChanged?.Invoke(this, EventArgs.Empty);
        }

        // ==================== TOP SITES ====================
        public async Task SaveTopSitesAsync()
        {
            var arr = new JsonArray();
            foreach (var t in TopSites) arr.Add(t.ToJson());
            await StorageService.WriteJsonAsync(TopSitesFile, arr);
            TopSitesChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task AddOrUpdateTopSiteAsync(TopSiteItem existing, string title, string url, bool isPinned)
        {
            string resolvedUrl = UrlHelper.ResolveInputToUrl(url, Settings.SearchEngine);
            if (existing != null)
            {
                existing.Title = string.IsNullOrWhiteSpace(title) ? UrlHelper.ExtractDomain(resolvedUrl) : title.Trim();
                existing.Url = resolvedUrl;
                existing.IsPinned = isPinned;
                existing.AccentHex = UrlHelper.PickAccentHex(resolvedUrl);
            }
            else
            {
                TopSites.Add(new TopSiteItem
                {
                    Title = string.IsNullOrWhiteSpace(title) ? UrlHelper.ExtractDomain(resolvedUrl) : title.Trim(),
                    Url = resolvedUrl,
                    IsPinned = isPinned,
                    AccentHex = UrlHelper.PickAccentHex(resolvedUrl)
                });
            }
            await SaveTopSitesAsync();
        }

        public async Task RemoveTopSiteAsync(TopSiteItem item)
        {
            if (item == null) return;
            TopSites.Remove(item);
            await SaveTopSitesAsync();
        }

        public async Task ResetDefaultTopSitesAsync()
        {
            SeedDefaultTopSites();
            await SaveTopSitesAsync();
        }

        // ==================== SET TABS ASIDE ====================
        public async Task AddSetAsideGroupAsync(SetAsideGroup group)
        {
            if (group == null || group.Tabs.Count == 0) return;
            SetAsideGroups.Insert(0, group);
            await SaveSetAsideGroupsAsync();
        }

        public async Task RemoveSetAsideGroupAsync(SetAsideGroup group)
        {
            if (group == null) return;
            foreach (var tab in group.Tabs)
            {
                await StorageService.DeletePreviewFileAsync(tab.ThumbnailFileName);
            }
            SetAsideGroups.Remove(group);
            await SaveSetAsideGroupsAsync();
        }

        public async Task RemoveSingleSetAsideTabAsync(SetAsideGroup group, SetAsideTabEntry entry)
        {
            if (group == null || entry == null) return;
            await StorageService.DeletePreviewFileAsync(entry.ThumbnailFileName);
            group.Tabs.Remove(entry);
            group.NotifyHeaderChanged();
            if (group.Tabs.Count == 0)
            {
                SetAsideGroups.Remove(group);
            }
            await SaveSetAsideGroupsAsync();
        }

        public async Task ClearAllSetAsideGroupsAsync()
        {
            foreach (var g in SetAsideGroups)
            {
                foreach (var tab in g.Tabs)
                {
                    await StorageService.DeletePreviewFileAsync(tab.ThumbnailFileName);
                }
            }
            SetAsideGroups.Clear();
            await SaveSetAsideGroupsAsync();
        }

        public async Task SaveSetAsideGroupsAsync()
        {
            var arr = new JsonArray();
            foreach (var g in SetAsideGroups) arr.Add(g.ToJson());
            await StorageService.WriteJsonAsync(SetAsideFile, arr);
            SetAsideChanged?.Invoke(this, EventArgs.Empty);
        }

        public async Task FlushAllAsync()
        {
            await SaveSettingsAsync();
            await SaveFavoritesAsync();
            await SaveReadingListAsync();
            await SaveHistoryAsync();
            await SaveDownloadsAsync();
            await SaveTopSitesAsync();
            await SaveSetAsideGroupsAsync();
            await SaveRememberedInputsAsync();
            await SaveRecentlyClosedTabsAsync();
        }

        // ==================== RECENTLY CLOSED TABS (LAST 30) ====================
        public async Task RecordRecentlyClosedTabAsync(string title, string url, string faviconUrl, bool isInPrivate)
        {
            if (isInPrivate || string.IsNullOrWhiteSpace(url)) return;
            if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Avoid immediate consecutive duplicate if same URL is already on top within 2 seconds
            var top = RecentlyClosedTabs.FirstOrDefault();
            if (top != null &&
                string.Equals(top.Url?.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) &&
                (DateTimeOffset.UtcNow - top.ClosedAtUtc).TotalSeconds < 2)
            {
                return;
            }

            RecentlyClosedTabs.Insert(0, new RecentlyClosedTabItem
            {
                Title = string.IsNullOrWhiteSpace(title) ? UrlHelper.ExtractDomain(url) : title,
                Url = url,
                FaviconUrl = !string.IsNullOrWhiteSpace(faviconUrl) ? faviconUrl : UrlHelper.GetFaviconServiceUrl(url),
                AccentHex = UrlHelper.PickAccentHex(url),
                ClosedAtUtc = DateTimeOffset.UtcNow
            });

            while (RecentlyClosedTabs.Count > 30)
            {
                RecentlyClosedTabs.RemoveAt(RecentlyClosedTabs.Count - 1);
            }

            await SaveRecentlyClosedTabsAsync();
        }

        public async Task<RecentlyClosedTabItem> PopMostRecentClosedTabAsync()
        {
            if (RecentlyClosedTabs.Count == 0) return null;
            RecentlyClosedTabItem item = RecentlyClosedTabs[0];
            RecentlyClosedTabs.RemoveAt(0);
            await SaveRecentlyClosedTabsAsync();
            return item;
        }

        public async Task RemoveRecentlyClosedTabAsync(RecentlyClosedTabItem item)
        {
            if (item == null) return;
            RecentlyClosedTabs.Remove(item);
            await SaveRecentlyClosedTabsAsync();
        }

        public async Task ClearRecentlyClosedTabsAsync()
        {
            RecentlyClosedTabs.Clear();
            await SaveRecentlyClosedTabsAsync();
        }

        public async Task SaveRecentlyClosedTabsAsync()
        {
            var arr = new JsonArray();
            foreach (var c in RecentlyClosedTabs) arr.Add(c.ToJson());
            await StorageService.WriteJsonAsync(RecentlyClosedFile, arr);
            RecentlyClosedChanged?.Invoke(this, EventArgs.Empty);
        }

        // ==================== AUTOCOMPLETE / REMEMBERED SEARCHES & URLS ====================
        public async Task RecordTypedInputAsync(string rawInput, string resolvedUrl, bool isInPrivate)
        {
            if (isInPrivate || string.IsNullOrWhiteSpace(rawInput)) return;

            string trimmed = rawInput.Trim();
            if (trimmed.Equals("about:tabs", StringComparison.OrdinalIgnoreCase)) return;

            bool isUrlLike = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                             (!trimmed.Contains(" ") && trimmed.Contains("."));

            string cleanStoredText = isUrlLike ? StripProtocolAndWww(resolvedUrl ?? trimmed) : trimmed;
            if (string.IsNullOrWhiteSpace(cleanStoredText)) return;

            var existing = RememberedInputs.FirstOrDefault(r =>
                string.Equals(r.Text, cleanStoredText, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                existing.UseCount++;
                existing.LastUsedUtc = DateTimeOffset.UtcNow;
                if (!isUrlLike) existing.Text = trimmed;
                existing.NavigationTarget = isUrlLike ? (resolvedUrl ?? trimmed) : trimmed;
                existing.IsSearch = !isUrlLike;
            }
            else
            {
                RememberedInputs.Insert(0, new RememberedInputEntry
                {
                    Text = isUrlLike ? cleanStoredText : trimmed,
                    NavigationTarget = isUrlLike ? (resolvedUrl ?? trimmed) : trimmed,
                    IsSearch = !isUrlLike,
                    UseCount = 1,
                    LastUsedUtc = DateTimeOffset.UtcNow
                });
            }

            while (RememberedInputs.Count > 300)
            {
                RememberedInputs.RemoveAt(RememberedInputs.Count - 1);
            }

            await SaveRememberedInputsAsync();
        }

        public async Task SaveRememberedInputsAsync()
        {
            var arr = new JsonArray();
            foreach (var r in RememberedInputs) arr.Add(r.ToJson());
            await StorageService.WriteJsonAsync(RememberedInputsFile, arr);
        }

        public List<AutocompleteSuggestion> GetAutocompleteSuggestions(string rawPrefix, int maxResults = 6)
        {
            var results = new List<AutocompleteSuggestion>();
            if (string.IsNullOrWhiteSpace(rawPrefix)) return results;

            string typed = rawPrefix;
            string trimmed = rawPrefix.TrimStart();
            if (string.IsNullOrEmpty(trimmed)) return results;

            bool typedHasProtocol = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                    trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            bool typedHasWww = trimmed.StartsWith("www.", StringComparison.OrdinalIgnoreCase);

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Typed / Remembered Searches & URLs (ordered by frequency + recency)
            foreach (var rem in RememberedInputs
                .OrderByDescending(r => r.UseCount)
                .ThenByDescending(r => r.LastUsedUtc))
            {
                if (rem.IsSearch)
                {
                    if (rem.Text.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase) && seenKeys.Add("Q:" + rem.Text))
                    {
                        results.Add(new AutocompleteSuggestion
                        {
                            CompletionText = AlignPrefixCasing(typed, rem.Text),
                            NavigationInput = rem.Text,
                            DisplayPrimary = rem.Text,
                            DisplaySecondary = L.T("Addr_RecentSearch"),
                            IconGlyph = "\uE721",
                            IsSearch = true
                        });
                    }
                }
                else
                {
                    string candidate = FormatUrlCandidateForPrefix(rem.NavigationTarget ?? rem.Text, trimmed, typedHasProtocol, typedHasWww);
                    if (candidate != null && seenKeys.Add("U:" + StripProtocolAndWww(rem.NavigationTarget ?? rem.Text)))
                    {
                        results.Add(new AutocompleteSuggestion
                        {
                            CompletionText = AlignPrefixCasing(typed, candidate),
                            NavigationInput = rem.NavigationTarget ?? ("https://" + rem.Text),
                            DisplayPrimary = candidate,
                            DisplaySecondary = rem.NavigationTarget,
                            IconGlyph = "\uE774",
                            IsSearch = false
                        });
                    }
                }
                if (results.Count >= maxResults) return results;
            }

            // 2. Favorites
            foreach (var fav in Favorites)
            {
                if (string.IsNullOrWhiteSpace(fav.Url)) continue;
                string candidate = FormatUrlCandidateForPrefix(fav.Url, trimmed, typedHasProtocol, typedHasWww);
                if (candidate != null && seenKeys.Add("U:" + StripProtocolAndWww(fav.Url)))
                {
                    results.Add(new AutocompleteSuggestion
                    {
                        CompletionText = AlignPrefixCasing(typed, candidate),
                        NavigationInput = fav.Url,
                        DisplayPrimary = candidate,
                        DisplaySecondary = fav.Title,
                        IconGlyph = "\uE734",
                        IsSearch = false
                    });
                    if (results.Count >= maxResults) return results;
                }
            }

            // 3. History (both clean root domain & full URL path)
            foreach (var hist in History)
            {
                if (string.IsNullOrWhiteSpace(hist.Url)) continue;

                // First offer clean root domain (e.g. "github.com") before deep paths
                if (Uri.TryCreate(hist.Url, UriKind.Absolute, out Uri histUri) && !string.IsNullOrEmpty(histUri.Host))
                {
                    string rootUrl = $"{histUri.Scheme}://{histUri.Host}";
                    string rootCandidate = FormatUrlCandidateForPrefix(rootUrl, trimmed, typedHasProtocol, typedHasWww);
                    if (rootCandidate != null && seenKeys.Add("U:" + StripProtocolAndWww(rootUrl)))
                    {
                        results.Add(new AutocompleteSuggestion
                        {
                            CompletionText = AlignPrefixCasing(typed, rootCandidate),
                            NavigationInput = rootUrl,
                            DisplayPrimary = rootCandidate,
                            DisplaySecondary = hist.Domain,
                            IconGlyph = "\uE81C",
                            IsSearch = false
                        });
                        if (results.Count >= maxResults) return results;
                    }
                }

                string fullCandidate = FormatUrlCandidateForPrefix(hist.Url, trimmed, typedHasProtocol, typedHasWww);
                if (fullCandidate != null && seenKeys.Add("U:" + StripProtocolAndWww(hist.Url)))
                {
                    results.Add(new AutocompleteSuggestion
                    {
                        CompletionText = AlignPrefixCasing(typed, fullCandidate),
                        NavigationInput = hist.Url,
                        DisplayPrimary = fullCandidate,
                        DisplaySecondary = hist.Title,
                        IconGlyph = "\uE81C",
                        IsSearch = false
                    });
                    if (results.Count >= maxResults) return results;
                }
            }

            // 4. Top Sites
            foreach (var site in TopSites)
            {
                if (string.IsNullOrWhiteSpace(site.Url)) continue;
                string candidate = FormatUrlCandidateForPrefix(site.Url, trimmed, typedHasProtocol, typedHasWww);
                if (candidate != null && seenKeys.Add("U:" + StripProtocolAndWww(site.Url)))
                {
                    results.Add(new AutocompleteSuggestion
                    {
                        CompletionText = AlignPrefixCasing(typed, candidate),
                        NavigationInput = site.Url,
                        DisplayPrimary = candidate,
                        DisplaySecondary = site.Title,
                        IconGlyph = "\uE774",
                        IsSearch = false
                    });
                    if (results.Count >= maxResults) return results;
                }
            }

            return results;
        }

        private static string StripProtocolAndWww(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            string s = url.Trim();
            if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
            else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
            if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = s.Substring(4);
            return s.TrimEnd('/');
        }

        private static string FormatUrlCandidateForPrefix(string fullUrl, string prefix, bool keepProtocol, bool keepWww)
        {
            if (string.IsNullOrWhiteSpace(fullUrl)) return null;
            string cleaned = fullUrl.Trim().TrimEnd('/');

            if (keepProtocol)
            {
                if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return cleaned;
                return null;
            }

            string noProto = cleaned;
            if (noProto.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) noProto = noProto.Substring(8);
            else if (noProto.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) noProto = noProto.Substring(7);

            if (keepWww)
            {
                if (noProto.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return noProto;
                return null;
            }

            string noWww = noProto.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                ? noProto.Substring(4)
                : noProto;

            if (noWww.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return noWww;
            if (noProto.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return noProto;

            return null;
        }

        private static string AlignPrefixCasing(string userTyped, string suggestion)
        {
            if (string.IsNullOrEmpty(userTyped) || string.IsNullOrEmpty(suggestion))
                return suggestion;
            if (suggestion.Length >= userTyped.Length &&
                suggestion.StartsWith(userTyped, StringComparison.OrdinalIgnoreCase))
            {
                return userTyped + suggestion.Substring(userTyped.Length);
            }
            return suggestion;
        }
    }
}

