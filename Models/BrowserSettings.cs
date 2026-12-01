using System;
using Windows.Data.Json;

namespace Klyra_Remastered.Models
{
    public enum AppThemeMode
    {
        Light = 0,
        Dark = 1
    }

    public enum SearchEngineType
    {
        Bing = 0,
        Google = 1,
        DuckDuckGo = 2
    }

    public enum StartupOpenMode
    {
        NewTabPage = 0,
        HomePage = 1,
        SpecificPage = 2
    }

    public sealed class BrowserLaunchParams
    {
        public string InitialUrl { get; set; }
        public bool IsInPrivate { get; set; }
    }

    public sealed class BrowserSettings
    {
        public AppThemeMode Theme { get; set; } = AppThemeMode.Light;
        public SearchEngineType SearchEngine { get; set; } = SearchEngineType.Bing;
        public StartupOpenMode OpenWith { get; set; } = StartupOpenMode.NewTabPage;
        public bool ShowHomeButton { get; set; } = true;
        public string HomePageUrl { get; set; } = "https://www.bing.com";
        public bool ShowFavoritesBar { get; set; } = false;
        public bool ShowTopSitesOnNewTab { get; set; } = true;
        public bool SyncEnabled { get; set; } = true;
        public bool SyncHistoryAndAutofillEnabled { get; set; } = true;
        public bool EnableFormAutofill { get; set; } = true;
        public string AppLanguage { get; set; } = "system";

        public JsonObject ToJson()
        {
            var obj = new JsonObject();
            obj["theme"] = JsonValue.CreateNumberValue((int)Theme);
            obj["searchEngine"] = JsonValue.CreateNumberValue((int)SearchEngine);
            obj["openWith"] = JsonValue.CreateNumberValue((int)OpenWith);
            obj["showHomeButton"] = JsonValue.CreateBooleanValue(ShowHomeButton);
            obj["homePageUrl"] = JsonValue.CreateStringValue(HomePageUrl ?? "https://www.bing.com");
            obj["showFavoritesBar"] = JsonValue.CreateBooleanValue(ShowFavoritesBar);
            obj["showTopSitesOnNewTab"] = JsonValue.CreateBooleanValue(ShowTopSitesOnNewTab);
            obj["syncEnabled"] = JsonValue.CreateBooleanValue(SyncEnabled);
            obj["syncHistoryAndAutofillEnabled"] = JsonValue.CreateBooleanValue(SyncHistoryAndAutofillEnabled);
            obj["enableFormAutofill"] = JsonValue.CreateBooleanValue(EnableFormAutofill);
            obj["language"] = JsonValue.CreateStringValue(string.IsNullOrWhiteSpace(AppLanguage) ? "system" : AppLanguage);
            return obj;
        }

        public static BrowserSettings FromJson(JsonObject obj)
        {
            var s = new BrowserSettings();
            if (obj == null) return s;

            if (obj.TryGetValue("theme", out IJsonValue vTheme))
            {
                if (vTheme.ValueType == JsonValueType.Number)
                    s.Theme = (AppThemeMode)(int)vTheme.GetNumber();
                else if (vTheme.ValueType == JsonValueType.String)
                    s.Theme = string.Equals(vTheme.GetString(), "dark", StringComparison.OrdinalIgnoreCase) ? AppThemeMode.Dark : AppThemeMode.Light;
            }
            if (obj.TryGetValue("searchEngine", out IJsonValue vEngine) && vEngine.ValueType == JsonValueType.Number)
                s.SearchEngine = (SearchEngineType)(int)vEngine.GetNumber();
            if (obj.TryGetValue("openWith", out IJsonValue vOpen) && vOpen.ValueType == JsonValueType.Number)
                s.OpenWith = (StartupOpenMode)(int)vOpen.GetNumber();
            if (obj.TryGetValue("showHomeButton", out IJsonValue vHome) && vHome.ValueType == JsonValueType.Boolean)
                s.ShowHomeButton = vHome.GetBoolean();
            if (obj.TryGetValue("homePageUrl", out IJsonValue vHomeUrl) && vHomeUrl.ValueType == JsonValueType.String)
                s.HomePageUrl = vHomeUrl.GetString();
            if (obj.TryGetValue("showFavoritesBar", out IJsonValue vFavBar) && vFavBar.ValueType == JsonValueType.Boolean)
                s.ShowFavoritesBar = vFavBar.GetBoolean();
            if (obj.TryGetValue("showTopSitesOnNewTab", out IJsonValue vTop) && vTop.ValueType == JsonValueType.Boolean)
                s.ShowTopSitesOnNewTab = vTop.GetBoolean();
            if (obj.TryGetValue("syncEnabled", out IJsonValue vSync) && vSync.ValueType == JsonValueType.Boolean)
                s.SyncEnabled = vSync.GetBoolean();
            if (obj.TryGetValue("syncHistoryAndAutofillEnabled", out IJsonValue vSyncHa) && vSyncHa.ValueType == JsonValueType.Boolean)
                s.SyncHistoryAndAutofillEnabled = vSyncHa.GetBoolean();
            if (obj.TryGetValue("enableFormAutofill", out IJsonValue vAuto) && vAuto.ValueType == JsonValueType.Boolean)
                s.EnableFormAutofill = vAuto.GetBoolean();
            if (obj.TryGetValue("language", out IJsonValue vLang) && vLang.ValueType == JsonValueType.String)
                s.AppLanguage = Services.LocalizationService.NormalizePreferenceCode(vLang.GetString());

            return s;
        }
    }
}

