using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Windows.Data.Json;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Klyra_Remastered.Helpers;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Models
{
    public sealed class FavoriteItem : ObservableObject
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; }
        public string Url { get; set; }
        public string FolderName { get; set; } = "Favoritos";
        public string FaviconUrl { get; set; }
        public bool IsOnFavoritesBar { get; set; }
        public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

        public string Domain => UrlHelper.ExtractDomain(Url);
        public string DeleteTooltip => L.T("Hub_DeleteFavoriteTooltip");

        public void RefreshLocalizedLabels()
        {
            OnPropertyChanged(nameof(DeleteTooltip));
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id ?? Guid.NewGuid().ToString("N"));
            o["title"] = JsonValue.CreateStringValue(Title ?? string.Empty);
            o["url"] = JsonValue.CreateStringValue(Url ?? string.Empty);
            o["folderName"] = JsonValue.CreateStringValue(FolderName ?? "Favoritos");
            o["faviconUrl"] = JsonValue.CreateStringValue(FaviconUrl ?? string.Empty);
            o["isOnFavoritesBar"] = JsonValue.CreateBooleanValue(IsOnFavoritesBar);
            o["createdAtUtc"] = JsonValue.CreateNumberValue(CreatedAtUtc.ToUnixTimeSeconds());
            return o;
        }

        public static FavoriteItem FromJson(JsonObject o)
        {
            var item = new FavoriteItem();
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) item.Id = id.GetString();
            if (o.TryGetValue("title", out var t) && t.ValueType == JsonValueType.String) item.Title = t.GetString();
            if (o.TryGetValue("url", out var u) && u.ValueType == JsonValueType.String) item.Url = u.GetString();
            if (o.TryGetValue("folderName", out var f) && f.ValueType == JsonValueType.String) item.FolderName = f.GetString();
            if (o.TryGetValue("faviconUrl", out var fav) && fav.ValueType == JsonValueType.String) item.FaviconUrl = fav.GetString();
            if (o.TryGetValue("isOnFavoritesBar", out var bar) && bar.ValueType == JsonValueType.Boolean) item.IsOnFavoritesBar = bar.GetBoolean();
            if (o.TryGetValue("createdAtUtc", out var ts) && ts.ValueType == JsonValueType.Number)
                item.CreatedAtUtc = DateTimeOffset.FromUnixTimeSeconds((long)ts.GetNumber());
            return item;
        }
    }

    public sealed class ReadingListItem : ObservableObject
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; }
        public string Url { get; set; }
        public string Domain { get; set; }
        public string Excerpt { get; set; }
        public string AccentHex { get; set; } = "#0078D7";
        public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

        public string Monogram => UrlHelper.ExtractMonogram(Title, Url);
        public SolidColorBrush AccentBrush => UrlHelper.HexToBrush(AccentHex);
        public string MetaSubtitle => $"{Domain}  •  {UrlHelper.FormatRelativeTimePtBr(CreatedAtUtc)}";
        public string RemoveTooltip => L.T("Hub_RemoveReadingTooltip");

        public void RefreshLocalizedLabels()
        {
            OnPropertyChanged(nameof(MetaSubtitle));
            OnPropertyChanged(nameof(RemoveTooltip));
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id ?? Guid.NewGuid().ToString("N"));
            o["title"] = JsonValue.CreateStringValue(Title ?? string.Empty);
            o["url"] = JsonValue.CreateStringValue(Url ?? string.Empty);
            o["domain"] = JsonValue.CreateStringValue(Domain ?? UrlHelper.ExtractDomain(Url));
            o["excerpt"] = JsonValue.CreateStringValue(Excerpt ?? string.Empty);
            o["accentHex"] = JsonValue.CreateStringValue(AccentHex ?? UrlHelper.PickAccentHex(Url));
            o["createdAtUtc"] = JsonValue.CreateNumberValue(CreatedAtUtc.ToUnixTimeSeconds());
            return o;
        }

        public static ReadingListItem FromJson(JsonObject o)
        {
            var item = new ReadingListItem();
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) item.Id = id.GetString();
            if (o.TryGetValue("title", out var t) && t.ValueType == JsonValueType.String) item.Title = t.GetString();
            if (o.TryGetValue("url", out var u) && u.ValueType == JsonValueType.String) item.Url = u.GetString();
            if (o.TryGetValue("domain", out var d) && d.ValueType == JsonValueType.String) item.Domain = d.GetString();
            if (o.TryGetValue("excerpt", out var e) && e.ValueType == JsonValueType.String) item.Excerpt = e.GetString();
            if (o.TryGetValue("accentHex", out var a) && a.ValueType == JsonValueType.String) item.AccentHex = a.GetString();
            if (o.TryGetValue("createdAtUtc", out var ts) && ts.ValueType == JsonValueType.Number)
                item.CreatedAtUtc = DateTimeOffset.FromUnixTimeSeconds((long)ts.GetNumber());
            return item;
        }
    }

    public sealed class HistoryItem : ObservableObject
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; }
        public string Url { get; set; }
        public DateTimeOffset VisitedAtUtc { get; set; } = DateTimeOffset.UtcNow;

        public string Domain => UrlHelper.ExtractDomain(Url);
        public string TimeShort => VisitedAtUtc.LocalDateTime.ToString("HH:mm");
        public string RemoveTooltip => L.T("Common_Remove");

        public string GroupTitle
        {
            get
            {
                DateTime local = VisitedAtUtc.LocalDateTime;
                DateTime now = DateTime.Now;
                if ((now - local).TotalHours < 1 && local.Date == now.Date)
                    return L.T("Hub_Hist_LastHour");
                if (local.Date == now.Date)
                    return L.T("Hub_Hist_EarlierToday");
                if (local.Date == now.Date.AddDays(-1))
                    return L.T("Hub_Hist_Yesterday");
                if ((now.Date - local.Date).TotalDays <= 7)
                    return L.T("Hub_Hist_LastWeek");
                return L.T("Hub_Hist_Older");
            }
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id ?? Guid.NewGuid().ToString("N"));
            o["title"] = JsonValue.CreateStringValue(Title ?? string.Empty);
            o["url"] = JsonValue.CreateStringValue(Url ?? string.Empty);
            o["visitedAtUtc"] = JsonValue.CreateNumberValue(VisitedAtUtc.ToUnixTimeSeconds());
            return o;
        }

        public static HistoryItem FromJson(JsonObject o)
        {
            var item = new HistoryItem();
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) item.Id = id.GetString();
            if (o.TryGetValue("title", out var t) && t.ValueType == JsonValueType.String) item.Title = t.GetString();
            if (o.TryGetValue("url", out var u) && u.ValueType == JsonValueType.String) item.Url = u.GetString();
            if (o.TryGetValue("visitedAtUtc", out var ts) && ts.ValueType == JsonValueType.Number)
                item.VisitedAtUtc = DateTimeOffset.FromUnixTimeSeconds((long)ts.GetNumber());
            return item;
        }
    }

    public sealed class HistoryGroup
    {
        public string Header { get; set; }
        public List<HistoryItem> Items { get; set; } = new List<HistoryItem>();
    }

    public enum DownloadStateKind
    {
        AwaitingDecision = 4,
        InProgress = 0,
        Completed = 1,
        Cancelled = 2,
        Interrupted = 3
    }

    public sealed class DownloadRecord : ObservableObject
    {
        private ulong _bytesReceived;
        private ulong _totalBytes;
        private DownloadStateKind _state = DownloadStateKind.InProgress;
        private bool _autoRunWhenCompleted;
        private string _interruptReasonText;
        private bool _canResume;
        private int _finalizationStarted;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FileName { get; set; }
        public string Url { get; set; }
        public string FilePath { get; set; }
        public string TempStagingPath { get; set; }
        public string TempStagingFileName { get; set; }
        public bool IsPotentiallyDangerous { get; set; }
        public bool IsUserAccepted { get; set; }
        public bool CoreDownloadCompleted { get; set; }
        public Windows.Storage.StorageFile PickedStorageFile { get; set; }
        public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;

        public CoreWebView2DownloadOperation LiveOperation { get; set; }
        public Windows.Foundation.Deferral StartDeferral { get; set; }
        public Action AcceptDeferredAction { get; set; }
        public Action<string> SaveAsDeferredAction { get; set; }
        public Action CancelDeferredAction { get; set; }

        public bool TryBeginFinalization()
        {
            return System.Threading.Interlocked.CompareExchange(ref _finalizationStarted, 1, 0) == 0;
        }

        public void ResetFinalizationFlag()
        {
            System.Threading.Interlocked.Exchange(ref _finalizationStarted, 0);
        }

        public string InterruptReasonText
        {
            get => _interruptReasonText;
            set
            {
                if (SetProperty(ref _interruptReasonText, value))
                {
                    OnPropertyChanged(nameof(StatusText));
                }
            }
        }

        public bool CanResume
        {
            get => _canResume;
            set => SetProperty(ref _canResume, value);
        }

        public void ConfirmStart(bool autoRun)
        {
            AutoRunWhenCompleted = autoRun;
            IsUserAccepted = true;
            if (State == DownloadStateKind.AwaitingDecision)
            {
                State = DownloadStateKind.InProgress;
            }
            var act = AcceptDeferredAction;
            AcceptDeferredAction = null;
            SaveAsDeferredAction = null;
            CancelDeferredAction = null;
            StartDeferral = null;
            act?.Invoke();
        }

        public void ConfirmSaveAs(string targetPath, Windows.Storage.StorageFile file)
        {
            PickedStorageFile = file;
            if (!string.IsNullOrWhiteSpace(targetPath))
            {
                FilePath = targetPath;
                FileName = System.IO.Path.GetFileName(targetPath);
                OnPropertyChanged(nameof(FileName));
            }
            else if (file != null && !string.IsNullOrWhiteSpace(file.Name))
            {
                FileName = file.Name;
                FilePath = file.Name;
                OnPropertyChanged(nameof(FileName));
            }
            AutoRunWhenCompleted = false;
            IsUserAccepted = true;
            if (State == DownloadStateKind.AwaitingDecision)
            {
                State = DownloadStateKind.InProgress;
            }
            var saveAsAct = SaveAsDeferredAction;
            var acceptAct = AcceptDeferredAction;
            AcceptDeferredAction = null;
            SaveAsDeferredAction = null;
            CancelDeferredAction = null;
            StartDeferral = null;
            if (saveAsAct != null) saveAsAct(targetPath);
            else acceptAct?.Invoke();
        }

        public void CancelDownload()
        {
            IsUserAccepted = false;
            State = DownloadStateKind.Cancelled;
            var cancelAct = CancelDeferredAction;
            AcceptDeferredAction = null;
            SaveAsDeferredAction = null;
            CancelDeferredAction = null;
            StartDeferral = null;
            if (cancelAct != null)
            {
                cancelAct.Invoke();
            }
            else
            {
                try { LiveOperation?.Cancel(); } catch { }
            }
        }

        public bool TryResume()
        {
            try
            {
                if (LiveOperation != null && LiveOperation.CanResume)
                {
                    State = DownloadStateKind.InProgress;
                    InterruptReasonText = null;
                    LiveOperation.Resume();
                    return true;
                }
            }
            catch { }
            return false;
        }

        public bool AutoRunWhenCompleted
        {
            get => _autoRunWhenCompleted;
            set => SetProperty(ref _autoRunWhenCompleted, value);
        }

        public ulong BytesReceived
        {
            get => _bytesReceived;
            set
            {
                if (SetProperty(ref _bytesReceived, value))
                {
                    OnPropertyChanged(nameof(ProgressValue));
                    OnPropertyChanged(nameof(IsIndeterminate));
                    OnPropertyChanged(nameof(StatusText));
                }
            }
        }

        public ulong TotalBytes
        {
            get => _totalBytes;
            set
            {
                if (SetProperty(ref _totalBytes, value))
                {
                    OnPropertyChanged(nameof(ProgressValue));
                    OnPropertyChanged(nameof(IsIndeterminate));
                    OnPropertyChanged(nameof(StatusText));
                }
            }
        }

        public DownloadStateKind State
        {
            get => _state;
            set
            {
                if (SetProperty(ref _state, value))
                {
                    OnPropertyChanged(nameof(IsAwaitingDecision));
                    OnPropertyChanged(nameof(IsInProgress));
                    OnPropertyChanged(nameof(IsCompleted));
                    OnPropertyChanged(nameof(IsInterrupted));
                    OnPropertyChanged(nameof(IsIndeterminate));
                    OnPropertyChanged(nameof(StatusText));
                }
            }
        }

        public bool IsAwaitingDecision => State == DownloadStateKind.AwaitingDecision;
        public bool IsInProgress => State == DownloadStateKind.InProgress;
        public bool IsCompleted => State == DownloadStateKind.Completed;
        public bool IsInterrupted => State == DownloadStateKind.Interrupted;
        public bool IsIndeterminate => IsInProgress && TotalBytes == 0;

        public double ProgressValue
        {
            get
            {
                if (State == DownloadStateKind.Completed) return 100.0;
                if (TotalBytes == 0) return 0;
                return Math.Min(100.0, (BytesReceived * 100.0) / TotalBytes);
            }
        }

        public string Domain => UrlHelper.ExtractDomain(Url);
        public string DeleteTooltip => L.T("Hub_DeleteFavoriteTooltip");

        public void RefreshLocalizedLabels()
        {
            OnPropertyChanged(nameof(DeleteTooltip));
        }

        public string StatusText
        {
            get
            {
                switch (State)
                {
                    case DownloadStateKind.AwaitingDecision:
                        return TotalBytes > 0
                            ? L.F("Dl_Status_AwaitingSize", UrlHelper.FormatBytes(TotalBytes), Domain)
                            : L.F("Dl_Status_Awaiting", Domain);
                    case DownloadStateKind.InProgress:
                        return TotalBytes > 0
                            ? L.F("Dl_Status_DownloadingPct", ProgressValue, UrlHelper.FormatBytes(BytesReceived), UrlHelper.FormatBytes(TotalBytes))
                            : L.F("Dl_Status_Downloading", UrlHelper.FormatBytes(BytesReceived));
                    case DownloadStateKind.Completed:
                        return L.F("Dl_Status_Completed", UrlHelper.FormatBytes(BytesReceived > 0 ? BytesReceived : TotalBytes), Domain);
                    case DownloadStateKind.Cancelled:
                        return L.T("Dl_Status_Cancelled");
                    default:
                        return !string.IsNullOrWhiteSpace(InterruptReasonText)
                            ? L.F("Dl_Status_InterruptedReason", InterruptReasonText)
                            : L.T("Dl_Status_Interrupted");
                }
            }
        }

        public string SaveLabel => L.T("Dl_Save");
        public string SaveAsLabel => L.T("Dl_SaveAs");
        public string OpenFileLabel => L.T("Dl_OpenFile");
        public string RetryLabel => L.T("Dl_Retry");
        public string CancelLabel => L.T("Common_Cancel");

        public void RefreshLocalizedStatus()
        {
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(SaveLabel));
            OnPropertyChanged(nameof(SaveAsLabel));
            OnPropertyChanged(nameof(OpenFileLabel));
            OnPropertyChanged(nameof(RetryLabel));
            OnPropertyChanged(nameof(CancelLabel));
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id ?? Guid.NewGuid().ToString("N"));
            o["fileName"] = JsonValue.CreateStringValue(FileName ?? string.Empty);
            o["url"] = JsonValue.CreateStringValue(Url ?? string.Empty);
            o["filePath"] = JsonValue.CreateStringValue(FilePath ?? string.Empty);
            o["bytesReceived"] = JsonValue.CreateNumberValue(BytesReceived);
            o["totalBytes"] = JsonValue.CreateNumberValue(TotalBytes);
            var persistedState = (State == DownloadStateKind.InProgress || State == DownloadStateKind.AwaitingDecision)
                ? DownloadStateKind.Interrupted
                : State;
            o["state"] = JsonValue.CreateNumberValue((int)persistedState);
            o["startedAtUtc"] = JsonValue.CreateNumberValue(StartedAtUtc.ToUnixTimeSeconds());
            return o;
        }

        public static DownloadRecord FromJson(JsonObject o)
        {
            var d = new DownloadRecord();
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) d.Id = id.GetString();
            if (o.TryGetValue("fileName", out var fn) && fn.ValueType == JsonValueType.String) d.FileName = fn.GetString();
            if (o.TryGetValue("url", out var u) && u.ValueType == JsonValueType.String) d.Url = u.GetString();
            if (o.TryGetValue("filePath", out var fp) && fp.ValueType == JsonValueType.String) d.FilePath = fp.GetString();
            if (o.TryGetValue("bytesReceived", out var br) && br.ValueType == JsonValueType.Number) d.BytesReceived = (ulong)br.GetNumber();
            if (o.TryGetValue("totalBytes", out var tb) && tb.ValueType == JsonValueType.Number) d.TotalBytes = (ulong)tb.GetNumber();
            if (o.TryGetValue("state", out var st) && st.ValueType == JsonValueType.Number) d.State = (DownloadStateKind)(int)st.GetNumber();
            if (o.TryGetValue("startedAtUtc", out var ts) && ts.ValueType == JsonValueType.Number)
                d.StartedAtUtc = DateTimeOffset.FromUnixTimeSeconds((long)ts.GetNumber());
            return d;
        }
    }

    public sealed class TopSiteItem : ObservableObject
    {
        private string _title;
        private string _url;
        private bool _isPinned;
        private string _accentHex;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        public string Title
        {
            get => _title;
            set
            {
                if (SetProperty(ref _title, value))
                {
                    OnPropertyChanged(nameof(Monogram));
                }
            }
        }

        public string Url
        {
            get => _url;
            set
            {
                if (SetProperty(ref _url, value))
                {
                    OnPropertyChanged(nameof(Domain));
                    OnPropertyChanged(nameof(Monogram));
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
                    OnPropertyChanged(nameof(PinGlyph));
                    OnPropertyChanged(nameof(PinTooltip));
                }
            }
        }

        public string AccentHex
        {
            get => string.IsNullOrWhiteSpace(_accentHex) ? UrlHelper.PickAccentHex(Url) : _accentHex;
            set
            {
                if (SetProperty(ref _accentHex, value))
                {
                    OnPropertyChanged(nameof(AccentBrush));
                }
            }
        }

        public string Domain => UrlHelper.ExtractDomain(Url);
        public string DeleteTooltip => L.T("Hub_DeleteFavoriteTooltip");

        public void RefreshLocalizedLabels()
        {
            OnPropertyChanged(nameof(DeleteTooltip));
        }
        public string Monogram => UrlHelper.ExtractMonogram(Title, Url);
        public SolidColorBrush AccentBrush => UrlHelper.HexToBrush(AccentHex);
        public string PinGlyph => IsPinned ? "\uE77A" : "\uE718";
        public string PinTooltip => IsPinned ? L.T("Ntp_UnpinSiteTooltip") : L.T("Ntp_PinSiteTooltip");
        public string EditTooltip => L.T("Ntp_EditSite");
        public string RemoveTooltip => L.T("Common_Remove");

        public void RefreshLocalizedTooltip()
        {
            OnPropertyChanged(nameof(PinTooltip));
            OnPropertyChanged(nameof(EditTooltip));
            OnPropertyChanged(nameof(RemoveTooltip));
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id ?? Guid.NewGuid().ToString("N"));
            o["title"] = JsonValue.CreateStringValue(Title ?? string.Empty);
            o["url"] = JsonValue.CreateStringValue(Url ?? string.Empty);
            o["isPinned"] = JsonValue.CreateBooleanValue(IsPinned);
            o["accentHex"] = JsonValue.CreateStringValue(AccentHex);
            return o;
        }

        public static TopSiteItem FromJson(JsonObject o)
        {
            var item = new TopSiteItem();
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) item.Id = id.GetString();
            if (o.TryGetValue("title", out var t) && t.ValueType == JsonValueType.String) item.Title = t.GetString();
            if (o.TryGetValue("url", out var u) && u.ValueType == JsonValueType.String) item.Url = u.GetString();
            if (o.TryGetValue("isPinned", out var p) && p.ValueType == JsonValueType.Boolean) item.IsPinned = p.GetBoolean();
            if (o.TryGetValue("accentHex", out var a) && a.ValueType == JsonValueType.String) item.AccentHex = a.GetString();
            return item;
        }
    }

    public sealed class SetAsideTabEntry : ObservableObject
    {
        private ImageSource _thumbnailImage;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string GroupId { get; set; }
        public string Title { get; set; }
        public string Url { get; set; }
        public string ThumbnailFileName { get; set; }
        public string AccentHex { get; set; } = "#0078D7";

        public string Domain => UrlHelper.ExtractDomain(Url);
        public string Monogram => UrlHelper.ExtractMonogram(Title, Url);
        public SolidColorBrush AccentBrush => UrlHelper.HexToBrush(AccentHex);

        public ImageSource ThumbnailImage
        {
            get => _thumbnailImage;
            set
            {
                if (SetProperty(ref _thumbnailImage, value))
                {
                    OnPropertyChanged(nameof(HasThumbnail));
                }
            }
        }

        public bool HasThumbnail => ThumbnailImage != null;
        public string RemoveTabTooltip => L.T("SetAside_RemoveSingleTab");

        public void RefreshLocalizedLabels()
        {
            OnPropertyChanged(nameof(RemoveTabTooltip));
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id ?? Guid.NewGuid().ToString("N"));
            o["groupId"] = JsonValue.CreateStringValue(GroupId ?? string.Empty);
            o["title"] = JsonValue.CreateStringValue(Title ?? string.Empty);
            o["url"] = JsonValue.CreateStringValue(Url ?? string.Empty);
            o["thumbnailFileName"] = JsonValue.CreateStringValue(ThumbnailFileName ?? string.Empty);
            o["accentHex"] = JsonValue.CreateStringValue(AccentHex ?? UrlHelper.PickAccentHex(Url));
            return o;
        }

        public static SetAsideTabEntry FromJson(JsonObject o, string groupId)
        {
            var e = new SetAsideTabEntry { GroupId = groupId };
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) e.Id = id.GetString();
            if (o.TryGetValue("title", out var t) && t.ValueType == JsonValueType.String) e.Title = t.GetString();
            if (o.TryGetValue("url", out var u) && u.ValueType == JsonValueType.String) e.Url = u.GetString();
            if (o.TryGetValue("thumbnailFileName", out var tf) && tf.ValueType == JsonValueType.String) e.ThumbnailFileName = tf.GetString();
            if (o.TryGetValue("accentHex", out var a) && a.ValueType == JsonValueType.String) e.AccentHex = a.GetString();
            return e;
        }
    }

    public sealed class SetAsideGroup : ObservableObject
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
        public ObservableCollection<SetAsideTabEntry> Tabs { get; set; } = new ObservableCollection<SetAsideTabEntry>();

        public string TabCountLabel => Tabs.Count == 1 ? L.T("SetAside_OneTab") : L.F("SetAside_ManyTabs", Tabs.Count);
        public string RelativeTimeLabel => UrlHelper.FormatRelativeTimePtBr(CreatedAtUtc);
        public string RestoreTabsLabel => L.T("SetAside_RestoreTabs");
        public string MoreActionsTooltip => L.T("SetAside_MoreActions");
        public string AddTabsToFavoritesLabel => L.T("Tab_Ctx_FavoriteAll");
        public string RemoveGroupTooltip => L.T("SetAside_RemoveGroup");

        public void NotifyHeaderChanged()
        {
            OnPropertyChanged(nameof(TabCountLabel));
            OnPropertyChanged(nameof(RelativeTimeLabel));
            OnPropertyChanged(nameof(RestoreTabsLabel));
            OnPropertyChanged(nameof(MoreActionsTooltip));
            OnPropertyChanged(nameof(AddTabsToFavoritesLabel));
            OnPropertyChanged(nameof(RemoveGroupTooltip));
            foreach (var tab in Tabs)
            {
                tab.RefreshLocalizedLabels();
            }
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id);
            o["createdAtUtc"] = JsonValue.CreateNumberValue(CreatedAtUtc.ToUnixTimeSeconds());
            var arr = new JsonArray();
            foreach (var tab in Tabs)
            {
                tab.GroupId = Id;
                arr.Add(tab.ToJson());
            }
            o["tabs"] = arr;
            return o;
        }

        public static SetAsideGroup FromJson(JsonObject o)
        {
            var g = new SetAsideGroup();
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) g.Id = id.GetString();
            if (o.TryGetValue("createdAtUtc", out var ts) && ts.ValueType == JsonValueType.Number)
                g.CreatedAtUtc = DateTimeOffset.FromUnixTimeSeconds((long)ts.GetNumber());
            if (o.TryGetValue("tabs", out var tabsVal) && tabsVal.ValueType == JsonValueType.Array)
            {
                foreach (IJsonValue item in tabsVal.GetArray())
                {
                    if (item.ValueType == JsonValueType.Object)
                    {
                        g.Tabs.Add(SetAsideTabEntry.FromJson(item.GetObject(), g.Id));
                    }
                }
            }
            return g;
        }
    }

    public sealed class RememberedInputEntry
    {
        public string Text { get; set; }
        public string NavigationTarget { get; set; }
        public bool IsSearch { get; set; }
        public int UseCount { get; set; } = 1;
        public DateTimeOffset LastUsedUtc { get; set; } = DateTimeOffset.UtcNow;

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["text"] = JsonValue.CreateStringValue(Text ?? string.Empty);
            o["target"] = JsonValue.CreateStringValue(NavigationTarget ?? string.Empty);
            o["isSearch"] = JsonValue.CreateBooleanValue(IsSearch);
            o["useCount"] = JsonValue.CreateNumberValue(UseCount);
            o["lastUsedUtc"] = JsonValue.CreateNumberValue(LastUsedUtc.ToUnixTimeSeconds());
            return o;
        }

        public static RememberedInputEntry FromJson(JsonObject o)
        {
            var e = new RememberedInputEntry();
            if (o.TryGetValue("text", out var t) && t.ValueType == JsonValueType.String) e.Text = t.GetString();
            if (o.TryGetValue("target", out var tg) && tg.ValueType == JsonValueType.String) e.NavigationTarget = tg.GetString();
            if (o.TryGetValue("isSearch", out var s) && s.ValueType == JsonValueType.Boolean) e.IsSearch = s.GetBoolean();
            if (o.TryGetValue("useCount", out var uc) && uc.ValueType == JsonValueType.Number) e.UseCount = Math.Max(1, (int)uc.GetNumber());
            if (o.TryGetValue("lastUsedUtc", out var lu) && lu.ValueType == JsonValueType.Number)
                e.LastUsedUtc = DateTimeOffset.FromUnixTimeSeconds((long)lu.GetNumber());
            return e;
        }
    }

    public sealed class AutocompleteSuggestion
    {
        public string CompletionText { get; set; }
        public string NavigationInput { get; set; }
        public string DisplayPrimary { get; set; }
        public string DisplaySecondary { get; set; }
        public string IconGlyph { get; set; }
        public bool IsSearch { get; set; }
    }

    public sealed class RecentlyClosedTabItem : ObservableObject
    {
        private ImageSource _cachedFavicon;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; }
        public string Url { get; set; }
        public string FaviconUrl { get; set; }
        public string AccentHex { get; set; } = "#0078D7";
        public DateTimeOffset ClosedAtUtc { get; set; } = DateTimeOffset.UtcNow;

        public string Domain => UrlHelper.ExtractDomain(Url);
        public string DeleteTooltip => L.T("Hub_DeleteFavoriteTooltip");

        public void RefreshLocalizedLabels()
        {
            OnPropertyChanged(nameof(DeleteTooltip));
        }
        public string Monogram => UrlHelper.ExtractMonogram(Title, Url);
        public SolidColorBrush AccentBrush => UrlHelper.HexToBrush(AccentHex);
        public string RelativeTimeText => UrlHelper.FormatRelativeTimePtBr(ClosedAtUtc);
        public string MetaSubtitle => $"{Domain} • {RelativeTimeText}";
        public bool HasFavicon => !string.IsNullOrWhiteSpace(FaviconUrl);

        public ImageSource FaviconImage
        {
            get
            {
                if (_cachedFavicon == null && !string.IsNullOrWhiteSpace(FaviconUrl) && Uri.TryCreate(FaviconUrl, UriKind.Absolute, out Uri u))
                {
                    _cachedFavicon = new BitmapImage(u) { DecodePixelWidth = 32 };
                }
                return _cachedFavicon;
            }
        }

        public void RefreshRelativeTime()
        {
            OnPropertyChanged(nameof(RelativeTimeText));
            OnPropertyChanged(nameof(MetaSubtitle));
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            o["id"] = JsonValue.CreateStringValue(Id ?? Guid.NewGuid().ToString("N"));
            o["title"] = JsonValue.CreateStringValue(Title ?? string.Empty);
            o["url"] = JsonValue.CreateStringValue(Url ?? string.Empty);
            o["faviconUrl"] = JsonValue.CreateStringValue(FaviconUrl ?? string.Empty);
            o["accentHex"] = JsonValue.CreateStringValue(AccentHex ?? UrlHelper.PickAccentHex(Url));
            o["closedAtUtc"] = JsonValue.CreateNumberValue(ClosedAtUtc.ToUnixTimeSeconds());
            return o;
        }

        public static RecentlyClosedTabItem FromJson(JsonObject o)
        {
            var item = new RecentlyClosedTabItem();
            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) item.Id = id.GetString();
            if (o.TryGetValue("title", out var t) && t.ValueType == JsonValueType.String) item.Title = t.GetString();
            if (o.TryGetValue("url", out var u) && u.ValueType == JsonValueType.String) item.Url = u.GetString();
            if (o.TryGetValue("faviconUrl", out var f) && f.ValueType == JsonValueType.String) item.FaviconUrl = f.GetString();
            if (o.TryGetValue("accentHex", out var a) && a.ValueType == JsonValueType.String) item.AccentHex = a.GetString();
            if (o.TryGetValue("closedAtUtc", out var ts) && ts.ValueType == JsonValueType.Number)
                item.ClosedAtUtc = DateTimeOffset.FromUnixTimeSeconds((long)ts.GetNumber());
            return item;
        }
    }
}

