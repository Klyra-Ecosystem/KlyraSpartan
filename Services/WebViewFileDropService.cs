using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Data.Json;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Klyra_Remastered.Services
{
    /// <summary>
    /// Enables seamless Drag &amp; Drop of single/multiple files and recursive folders from Windows Explorer
    /// onto modern web pages (GitHub, Google Drive, Discord, Imgur, WhatsApp Web, Dropzone, and &lt;input type="file"&gt;)
    /// inside UWP AppContainer WebView2.
    /// </summary>
    public static class WebViewFileDropService
    {
        // 384 KB chunk size (exact multiple of 3 bytes so Base64 chunks never split padding mid-stream)
        private const int Base64RawChunkBytes = 384 * 1024;
        private const int MaxFilesPerDrop = 500;
        private const ulong MaxTotalBytesPerDrop = 256UL * 1024UL * 1024UL;

        private sealed class DropAttachmentState
        {
            public DateTime LastHoverDispatchUtc = DateTime.MinValue;
            public double LastNormX = -1.0;
            public double LastNormY = -1.0;
            public Action<string> NotifyToast;
        }

        private sealed class CollectedDropFile
        {
            public StorageFile File;
            public string Name;
            public string MimeType;
            public long LastModifiedMs;
            public string RelativePath;
            public string FullEntryPath;
            public ulong SizeBytes;
        }

        private sealed class DropCollectionSummary
        {
            public readonly List<CollectedDropFile> Files = new List<CollectedDropFile>();
            public readonly List<string> DirectoryPaths = new List<string>();
            public bool HasDirectories;
            public ulong TotalBytes;
            public bool HitFileCountLimit;
            public bool HitTotalSizeLimit;
        }

        private static readonly ConditionalWeakTable<WebView2, DropAttachmentState> _attachedControls =
            new ConditionalWeakTable<WebView2, DropAttachmentState>();

        public static void Attach(WebView2 webViewControl, CoreWebView2 core, Action<string> notifyToast = null)
        {
            if (webViewControl == null) return;

            webViewControl.AllowDrop = true;
            TryEnableControllerExternalDrop(webViewControl, core);

            if (_attachedControls.TryGetValue(webViewControl, out DropAttachmentState existing))
            {
                existing.NotifyToast = notifyToast;
                return;
            }

            var state = new DropAttachmentState
            {
                NotifyToast = notifyToast
            };
            _attachedControls.Add(webViewControl, state);

            webViewControl.AddHandler(
                UIElement.DragEnterEvent,
                new DragEventHandler((s, e) => OnWebViewDragEnterOrOver(webViewControl, state, e, isEnter: true)),
                handledEventsToo: true);

            webViewControl.AddHandler(
                UIElement.DragOverEvent,
                new DragEventHandler((s, e) => OnWebViewDragEnterOrOver(webViewControl, state, e, isEnter: false)),
                handledEventsToo: true);

            webViewControl.AddHandler(
                UIElement.DragLeaveEvent,
                new DragEventHandler((s, e) => OnWebViewDragLeave(webViewControl, state)),
                handledEventsToo: true);

            webViewControl.AddHandler(
                UIElement.DropEvent,
                new DragEventHandler((s, e) => OnWebViewDrop(webViewControl, state, e)),
                handledEventsToo: true);
        }

        private static void TryEnableControllerExternalDrop(WebView2 webViewControl, CoreWebView2 core)
        {
            try
            {
                PropertyInfo directProp = webViewControl.GetType().GetProperty(
                    "AllowExternalDrop",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (directProp != null && directProp.CanWrite && directProp.PropertyType == typeof(bool))
                {
                    directProp.SetValue(webViewControl, true);
                }
            }
            catch { }

            try
            {
                FieldInfo[] fields = webViewControl.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                for (int i = 0; i < fields.Length; i++)
                {
                    object val = fields[i].GetValue(webViewControl);
                    if (val == null) continue;
                    PropertyInfo allowProp = val.GetType().GetProperty(
                        "AllowExternalDrop",
                        BindingFlags.Public | BindingFlags.Instance);
                    if (allowProp != null && allowProp.CanWrite && allowProp.PropertyType == typeof(bool))
                    {
                        allowProp.SetValue(val, true);
                    }
                }
            }
            catch { }
        }

        private static void OnWebViewDragEnterOrOver(
            WebView2 webViewControl,
            DropAttachmentState state,
            DragEventArgs e,
            bool isEnter)
        {
            if (webViewControl == null || e == null) return;
            if (!webViewControl.IsHitTestVisible || webViewControl.CoreWebView2 == null) return;
            if (e.DataView == null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;

            e.AcceptedOperation = DataPackageOperation.Copy;
            if (e.DragUIOverride != null)
            {
                e.DragUIOverride.IsGlyphVisible = true;
                e.DragUIOverride.IsContentVisible = true;
                e.DragUIOverride.IsCaptionVisible = true;
            }
            e.Handled = true;

            Point pt = e.GetPosition(webViewControl);
            double w = webViewControl.ActualWidth;
            double h = webViewControl.ActualHeight;
            double normX = w > 0 ? Math.Max(0.0, Math.Min(1.0, pt.X / w)) : 0.5;
            double normY = h > 0 ? Math.Max(0.0, Math.Min(1.0, pt.Y / h)) : 0.5;

            DateTime now = DateTime.UtcNow;
            double dx = Math.Abs(normX - state.LastNormX);
            double dy = Math.Abs(normY - state.LastNormY);

            if (isEnter || (now - state.LastHoverDispatchUtc).TotalMilliseconds >= 70.0 || dx > 0.012 || dy > 0.012)
            {
                state.LastHoverDispatchUtc = now;
                state.LastNormX = normX;
                state.LastNormY = normY;

                string script = string.Format(
                    CultureInfo.InvariantCulture,
                    "window.__klyraFileDropHover && window.__klyraFileDropHover({0:F5},{1:F5});",
                    normX,
                    normY);

                var ignored = DispatchHoverScriptSafeAsync(webViewControl, script);
            }
        }

        private static async Task DispatchHoverScriptSafeAsync(WebView2 webViewControl, string script)
        {
            try
            {
                if (webViewControl?.CoreWebView2 != null)
                {
                    await webViewControl.ExecuteScriptAsync(script);
                }
            }
            catch { }
        }

        private static void OnWebViewDragLeave(WebView2 webViewControl, DropAttachmentState state)
        {
            if (webViewControl?.CoreWebView2 == null) return;
            state.LastNormX = -1.0;
            state.LastNormY = -1.0;
            var ignored = DispatchHoverScriptSafeAsync(
                webViewControl,
                "window.__klyraFileDropLeave && window.__klyraFileDropLeave();");
        }

        private static async void OnWebViewDrop(WebView2 webViewControl, DropAttachmentState state, DragEventArgs e)
        {
            if (webViewControl == null || e == null) return;
            if (!webViewControl.IsHitTestVisible || webViewControl.CoreWebView2 == null) return;
            if (e.DataView == null || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;

            Point dropPoint = e.GetPosition(webViewControl);
            double w = webViewControl.ActualWidth;
            double h = webViewControl.ActualHeight;
            double normX = w > 0 ? Math.Max(0.0, Math.Min(1.0, dropPoint.X / w)) : 0.5;
            double normY = h > 0 ? Math.Max(0.0, Math.Min(1.0, dropPoint.Y / h)) : 0.5;

            e.AcceptedOperation = DataPackageOperation.Copy;
            e.Handled = true;

            DragOperationDeferral deferral = null;
            try
            {
                deferral = e.GetDeferral();
            }
            catch { }

            string sessionId = "drop_" + Guid.NewGuid().ToString("N");

            try
            {
                IReadOnlyList<IStorageItem> rootItems = await e.DataView.GetStorageItemsAsync();
                if (rootItems == null || rootItems.Count == 0) return;

                var summary = new DropCollectionSummary();
                for (int i = 0; i < rootItems.Count; i++)
                {
                    await CollectStorageItemRecursiveAsync(rootItems[i], string.Empty, summary);
                    if (summary.HitFileCountLimit || summary.HitTotalSizeLimit) break;
                }

                if (summary.HitTotalSizeLimit)
                {
                    state.NotifyToast?.Invoke(L.T("Drop_TooLarge"));
                    await DispatchHoverScriptSafeAsync(webViewControl, "window.__klyraFileDropLeave && window.__klyraFileDropLeave();");
                    return;
                }

                if (summary.Files.Count == 0 && summary.DirectoryPaths.Count == 0)
                {
                    state.NotifyToast?.Invoke(L.T("Drop_EmptySelection"));
                    await DispatchHoverScriptSafeAsync(webViewControl, "window.__klyraFileDropLeave && window.__klyraFileDropLeave();");
                    return;
                }

                if (summary.HitFileCountLimit)
                {
                    state.NotifyToast?.Invoke(L.T("Drop_TooManyFiles"));
                }

                // Ensure bridge helper functions exist in current document (self-heals if needed)
                string checkFn = await webViewControl.ExecuteScriptAsync("typeof window.__klyraDropBegin");
                if (string.IsNullOrWhiteSpace(checkFn) || checkFn.IndexOf("function", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    await webViewControl.ExecuteScriptAsync(BuildDocumentCreatedScript());
                }

                var sessionInit = new JsonObject();
                sessionInit["id"] = JsonValue.CreateStringValue(sessionId);
                sessionInit["hasDirectories"] = JsonValue.CreateBooleanValue(summary.HasDirectories);
                var dirsJson = new JsonArray();
                for (int d = 0; d < summary.DirectoryPaths.Count; d++)
                {
                    dirsJson.Add(JsonValue.CreateStringValue(summary.DirectoryPaths[d]));
                }
                sessionInit["directories"] = dirsJson;

                await webViewControl.ExecuteScriptAsync(
                    "window.__klyraDropBegin(" + sessionInit.Stringify() + ");");

                byte[] buffer = new byte[Base64RawChunkBytes];

                for (int idx = 0; idx < summary.Files.Count; idx++)
                {
                    CollectedDropFile item = summary.Files[idx];

                    var meta = new JsonObject();
                    meta["name"] = JsonValue.CreateStringValue(item.Name ?? "file");
                    meta["mime"] = JsonValue.CreateStringValue(item.MimeType ?? "application/octet-stream");
                    meta["lastModified"] = JsonValue.CreateNumberValue(item.LastModifiedMs);
                    meta["relativePath"] = JsonValue.CreateStringValue(item.RelativePath ?? string.Empty);
                    meta["fullEntryPath"] = JsonValue.CreateStringValue(item.FullEntryPath ?? ("/" + (item.Name ?? "file")));

                    await webViewControl.ExecuteScriptAsync(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "window.__klyraDropStartFile('{0}',{1},{2});",
                            sessionId,
                            idx,
                            meta.Stringify()));

                    using (Stream stream = await item.File.OpenStreamForReadAsync())
                    {
                        while (true)
                        {
                            int read = await ReadFullChunkAsync(stream, buffer);
                            if (read <= 0) break;

                            string b64 = Convert.ToBase64String(buffer, 0, read);
                            await webViewControl.ExecuteScriptAsync(
                                string.Format(
                                    CultureInfo.InvariantCulture,
                                    "window.__klyraDropAppendChunk('{0}',{1},'{2}');",
                                    sessionId,
                                    idx,
                                    b64));
                        }
                    }

                    await webViewControl.ExecuteScriptAsync(
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "window.__klyraDropFinishFile('{0}',{1});",
                            sessionId,
                            idx));
                }

                await webViewControl.ExecuteScriptAsync(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "window.__klyraDropCommit('{0}',{1:F5},{2:F5});",
                        sessionId,
                        normX,
                        normY));
            }
            catch (Exception ex)
            {
                try
                {
                    await webViewControl.ExecuteScriptAsync(
                        "window.__klyraDropAbort && window.__klyraDropAbort('" + sessionId + "');");
                }
                catch { }

                state.NotifyToast?.Invoke(L.F("Drop_Failed", ex.Message));
            }
            finally
            {
                try { deferral?.Complete(); } catch { }
            }
        }

        private static async Task<int> ReadFullChunkAsync(Stream stream, byte[] buffer)
        {
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer, totalRead, buffer.Length - totalRead);
                if (n <= 0) break;
                totalRead += n;
            }
            return totalRead;
        }

        private static async Task CollectStorageItemRecursiveAsync(
            IStorageItem item,
            string parentRelFolder,
            DropCollectionSummary summary)
        {
            if (item == null || summary.HitFileCountLimit || summary.HitTotalSizeLimit) return;

            StorageFile file = item as StorageFile;
            if (file != null)
            {
                if (summary.Files.Count >= MaxFilesPerDrop)
                {
                    summary.HitFileCountLimit = true;
                    return;
                }

                ulong size = 0;
                long lastModMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                try
                {
                    BasicProperties props = await file.GetBasicPropertiesAsync();
                    if (props != null)
                    {
                        size = props.Size;
                        if (props.DateModified.Year > 1970)
                        {
                            lastModMs = props.DateModified.ToUnixTimeMilliseconds();
                        }
                    }
                }
                catch { }

                if (summary.TotalBytes + size > MaxTotalBytesPerDrop)
                {
                    summary.HitTotalSizeLimit = true;
                    return;
                }

                summary.TotalBytes += size;
                string safeName = string.IsNullOrWhiteSpace(file.Name) ? "file" : file.Name;
                string relPath = string.IsNullOrEmpty(parentRelFolder)
                    ? string.Empty
                    : (parentRelFolder + "/" + safeName);
                string fullEntryPath = string.IsNullOrEmpty(parentRelFolder)
                    ? ("/" + safeName)
                    : ("/" + parentRelFolder + "/" + safeName);

                summary.Files.Add(new CollectedDropFile
                {
                    File = file,
                    Name = safeName,
                    MimeType = ResolveMimeType(file),
                    LastModifiedMs = lastModMs,
                    RelativePath = relPath,
                    FullEntryPath = fullEntryPath,
                    SizeBytes = size
                });
                return;
            }

            StorageFolder folder = item as StorageFolder;
            if (folder != null)
            {
                summary.HasDirectories = true;
                string folderName = string.IsNullOrWhiteSpace(folder.Name) ? "Folder" : folder.Name;
                string nextRelFolder = string.IsNullOrEmpty(parentRelFolder)
                    ? folderName
                    : (parentRelFolder + "/" + folderName);

                summary.DirectoryPaths.Add("/" + nextRelFolder);

                IReadOnlyList<IStorageItem> children = null;
                try
                {
                    children = await folder.GetItemsAsync();
                }
                catch { }

                if (children != null)
                {
                    for (int i = 0; i < children.Count; i++)
                    {
                        await CollectStorageItemRecursiveAsync(children[i], nextRelFolder, summary);
                        if (summary.HitFileCountLimit || summary.HitTotalSizeLimit) break;
                    }
                }
            }
        }

        private static string ResolveMimeType(StorageFile file)
        {
            if (file == null) return "application/octet-stream";

            string ct = file.ContentType;
            if (!string.IsNullOrWhiteSpace(ct) &&
                !ct.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                return ct;
            }

            string ext = (file.FileType ?? Path.GetExtension(file.Name) ?? string.Empty).ToLowerInvariant();
            switch (ext)
            {
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".svg": return "image/svg+xml";
                case ".ico": return "image/x-icon";
                case ".bmp": return "image/bmp";
                case ".pdf": return "application/pdf";
                case ".json": return "application/json";
                case ".xml":
                case ".xaml":
                case ".csproj":
                case ".appxmanifest": return "application/xml";
                case ".txt":
                case ".log":
                case ".ini":
                case ".cfg":
                case ".env": return "text/plain";
                case ".md":
                case ".markdown": return "text/markdown";
                case ".html":
                case ".htm": return "text/html";
                case ".css": return "text/css";
                case ".csv": return "text/csv";
                case ".js":
                case ".mjs":
                case ".cjs": return "text/javascript";
                case ".ts":
                case ".tsx":
                case ".jsx":
                case ".cs":
                case ".py":
                case ".java":
                case ".c":
                case ".cpp":
                case ".h":
                case ".hpp":
                case ".rs":
                case ".go":
                case ".yml":
                case ".yaml":
                case ".toml":
                case ".sh":
                case ".ps1":
                case ".bat":
                case ".cmd": return "text/plain";
                case ".zip": return "application/zip";
                case ".gz": return "application/gzip";
                case ".7z": return "application/x-7z-compressed";
                case ".rar": return "application/vnd.rar";
                case ".mp3": return "audio/mpeg";
                case ".wav": return "audio/wav";
                case ".ogg": return "audio/ogg";
                case ".mp4": return "video/mp4";
                case ".webm": return "video/webm";
                case ".mov": return "video/quicktime";
                default:
                    return string.IsNullOrWhiteSpace(ct) ? "application/octet-stream" : ct;
            }
        }

        public static string BuildDocumentCreatedScript()
        {
            return @"
(function() {
    if (window.__klyraDropBridgeInstalled) return;
    window.__klyraDropBridgeInstalled = true;

    var sessions = Object.create(null);
    var lastHoverTarget = null;
    var lastHoverWin = null;
    var sharedHoverDt = null;

    function getHoverDataTransfer() {
        if (!sharedHoverDt) {
            try {
                sharedHoverDt = new DataTransfer();
                sharedHoverDt.items.add(new File([''], 'file', { type: 'application/octet-stream' }));
                sharedHoverDt.effectAllowed = 'all';
                sharedHoverDt.dropEffect = 'copy';
            } catch (e) {}
        }
        return sharedHoverDt;
    }

    function resolvePointTarget(normX, normY) {
        var win = window;
        var doc = document;
        var x = Math.max(1, Math.min(Math.max(1, win.innerWidth - 2), Math.round(normX * win.innerWidth)));
        var y = Math.max(1, Math.min(Math.max(1, win.innerHeight - 2), Math.round(normY * win.innerHeight)));
        var el = doc.elementFromPoint(x, y) || doc.body || doc.documentElement;

        // Descend into same-origin iframes if present under cursor
        var guard = 0;
        while (el && el.tagName === 'IFRAME' && guard++ < 4) {
            try {
                var rect = el.getBoundingClientRect();
                var subDoc = el.contentDocument;
                var subWin = el.contentWindow;
                if (!subDoc || !subWin) break;
                var subX = Math.max(1, Math.round(x - rect.left));
                var subY = Math.max(1, Math.round(y - rect.top));
                var inner = subDoc.elementFromPoint(subX, subY);
                if (!inner) break;
                win = subWin;
                doc = subDoc;
                x = subX;
                y = subY;
                el = inner;
            } catch (err) {
                break;
            }
        }

        return { win: win, doc: doc, el: el, x: x, y: y };
    }

    function makeDragEvent(type, win, x, y, dt, relatedTarget) {
        var init = {
            bubbles: true,
            cancelable: true,
            composed: true,
            view: win,
            clientX: x,
            clientY: y,
            screenX: x,
            screenY: y,
            relatedTarget: relatedTarget || null
        };
        if (dt) {
            init.dataTransfer = dt;
        }
        return new win.DragEvent(type, init);
    }

    window.__klyraFileDropHover = function(normX, normY) {
        try {
            var hit = resolvePointTarget(normX, normY);
            if (!hit || !hit.el) return;
            var dt = getHoverDataTransfer();

            if (hit.el !== lastHoverTarget) {
                var prev = lastHoverTarget;
                lastHoverTarget = hit.el;
                lastHoverWin = hit.win;
                hit.el.dispatchEvent(makeDragEvent('dragenter', hit.win, hit.x, hit.y, dt, prev));
                if (prev && prev.isConnected) {
                    try {
                        prev.dispatchEvent(makeDragEvent('dragleave', hit.win, hit.x, hit.y, dt, hit.el));
                    } catch (e) {}
                }
            }

            hit.el.dispatchEvent(makeDragEvent('dragover', hit.win, hit.x, hit.y, dt, null));
        } catch (err) {}
    };

    window.__klyraFileDropLeave = function() {
        try {
            if (lastHoverTarget) {
                var win = lastHoverWin || window;
                var dt = getHoverDataTransfer();
                var leaveEvt = makeDragEvent('dragleave', win, 0, 0, dt, null);
                lastHoverTarget.dispatchEvent(leaveEvt);
                if (win.document && win.document.documentElement) {
                    win.document.documentElement.dispatchEvent(makeDragEvent('dragleave', win, 0, 0, dt, null));
                }
            }
        } catch (err) {}
        lastHoverTarget = null;
        lastHoverWin = null;
    };

    window.__klyraDropBegin = function(cfg) {
        if (!cfg || !cfg.id) return;
        sessions[cfg.id] = {
            hasDirectories: !!cfg.hasDirectories,
            directories: Array.isArray(cfg.directories) ? cfg.directories : [],
            filesMeta: [],
            builtFiles: []
        };
    };

    window.__klyraDropStartFile = function(sessionId, idx, meta) {
        var s = sessions[sessionId];
        if (!s) return;
        s.filesMeta[idx] = {
            name: (meta && meta.name) || 'file',
            mime: (meta && meta.mime) || 'application/octet-stream',
            lastModified: (meta && meta.lastModified) || Date.now(),
            relativePath: (meta && meta.relativePath) || '',
            fullEntryPath: (meta && meta.fullEntryPath) || ('/' + ((meta && meta.name) || 'file')),
            chunks: []
        };
    };

    window.__klyraDropAppendChunk = function(sessionId, idx, b64) {
        var s = sessions[sessionId];
        if (!s || !s.filesMeta[idx] || !b64) return;
        var bin = atob(b64);
        var len = bin.length;
        var bytes = new Uint8Array(len);
        for (var i = 0; i < len; i++) {
            bytes[i] = bin.charCodeAt(i);
        }
        s.filesMeta[idx].chunks.push(bytes);
    };

    window.__klyraDropFinishFile = function(sessionId, idx) {
        var s = sessions[sessionId];
        if (!s || !s.filesMeta[idx]) return;
        var m = s.filesMeta[idx];
        var f = new File(m.chunks, m.name, {
            type: m.mime,
            lastModified: m.lastModified
        });
        if (m.relativePath) {
            try {
                Object.defineProperty(f, 'webkitRelativePath', {
                    value: m.relativePath,
                    enumerable: true,
                    configurable: true
                });
            } catch (e) {}
        }
        m.chunks = null;
        s.builtFiles[idx] = {
            file: f,
            fullEntryPath: m.fullEntryPath,
            relativePath: m.relativePath
        };
    };

    window.__klyraDropAbort = function(sessionId) {
        delete sessions[sessionId];
        window.__klyraFileDropLeave();
    };

    function buildVirtualFileSystemEntries(session) {
        var fsObj = { name: 'Isolated', root: null };
        var dirMap = Object.create(null);

        function createDirNode(name, fullPath) {
            var childEntries = [];
            var node = {
                isFile: false,
                isDirectory: true,
                name: name,
                fullPath: fullPath,
                filesystem: fsObj,
                _children: childEntries,
                createReader: function() {
                    var readDone = false;
                    return {
                        readEntries: function(successCallback, errorCallback) {
                            try {
                                if (!readDone) {
                                    readDone = true;
                                    var copy = childEntries.slice();
                                    setTimeout(function() { successCallback(copy); }, 0);
                                } else {
                                    setTimeout(function() { successCallback([]); }, 0);
                                }
                            } catch (err) {
                                if (errorCallback) errorCallback(err);
                            }
                        }
                    };
                },
                getFile: function(path, opts, successCb, errorCb) {
                    if (errorCb) errorCb(new DOMException('NotFoundError', 'NotFoundError'));
                },
                getDirectory: function(path, opts, successCb, errorCb) {
                    if (errorCb) errorCb(new DOMException('NotFoundError', 'NotFoundError'));
                }
            };
            return node;
        }

        var rootDir = createDirNode('', '/');
        fsObj.root = rootDir;
        dirMap['/'] = rootDir;

        function ensureDirectoryPath(fullDirPath) {
            if (!fullDirPath || fullDirPath === '/') return rootDir;
            var clean = fullDirPath.replace(/\/+$/, '');
            if (dirMap[clean]) return dirMap[clean];

            var parts = clean.split('/').filter(Boolean);
            var curPath = '';
            var parentNode = rootDir;
            for (var i = 0; i < parts.length; i++) {
                curPath += '/' + parts[i];
                if (!dirMap[curPath]) {
                    var nextDir = createDirNode(parts[i], curPath);
                    dirMap[curPath] = nextDir;
                    parentNode._children.push(nextDir);
                }
                parentNode = dirMap[curPath];
            }
            return parentNode;
        }

        for (var d = 0; d < session.directories.length; d++) {
            ensureDirectoryPath(session.directories[d]);
        }

        for (var fIdx = 0; fIdx < session.builtFiles.length; fIdx++) {
            var item = session.builtFiles[fIdx];
            if (!item || !item.file) continue;
            var fullPath = item.fullEntryPath || ('/' + item.file.name);
            var lastSlash = fullPath.lastIndexOf('/');
            var parentPath = lastSlash > 0 ? fullPath.substring(0, lastSlash) : '/';
            var parentDir = ensureDirectoryPath(parentPath);

            (function(capturedFile, capturedPath) {
                var fileEntry = {
                    isFile: true,
                    isDirectory: false,
                    name: capturedFile.name,
                    fullPath: capturedPath,
                    filesystem: fsObj,
                    file: function(successCallback, errorCallback) {
                        try {
                            setTimeout(function() { successCallback(capturedFile); }, 0);
                        } catch (err) {
                            if (errorCallback) errorCallback(err);
                        }
                    }
                };
                parentDir._children.push(fileEntry);
            })(item.file, fullPath);
        }

        return rootDir._children;
    }

    function buildFolderAwareDataTransfer(realDt, rootEntries, allFiles) {
        var itemList = [];
        for (var i = 0; i < rootEntries.length; i++) {
            (function(entry) {
                var backingFile = entry.isFile
                    ? (allFiles.find(function(f) { return f.name === entry.name && (!f.webkitRelativePath || f.webkitRelativePath === f.name); }) || allFiles[0] || null)
                    : new File([''], entry.name, { type: '' });

                var dtItem = {
                    kind: 'file',
                    type: entry.isFile && backingFile ? (backingFile.type || '') : '',
                    getAsFile: function() { return backingFile; },
                    webkitGetAsEntry: function() { return entry; },
                    getAsEntry: function() { return entry; }
                };
                itemList.push(dtItem);
            })(rootEntries[i]);
        }

        itemList.add = function() {};
        itemList.clear = function() {};
        itemList.remove = function() {};

        return {
            dropEffect: 'copy',
            effectAllowed: 'all',
            types: ['Files'],
            files: realDt.files,
            items: itemList,
            getData: function(format) { return realDt.getData(format); },
            setData: function() {},
            clearData: function() {},
            setDragImage: function() {}
        };
    }

    function findAssociatedFileInput(el, doc) {
        if (!el) return null;
        if (el.tagName === 'INPUT' && (el.type || '').toLowerCase() === 'file') return el;

        var label = el.closest ? el.closest('label') : null;
        if (label) {
            if (label.control && label.control.tagName === 'INPUT' && (label.control.type || '').toLowerCase() === 'file') {
                return label.control;
            }
            var forId = label.getAttribute('for');
            if (forId && doc) {
                var byId = doc.getElementById(forId);
                if (byId && byId.tagName === 'INPUT' && (byId.type || '').toLowerCase() === 'file') return byId;
            }
            var nested = label.querySelector('input[type=""file""]');
            if (nested) return nested;
        }

        var cur = el;
        for (var depth = 0; cur && depth < 3; depth++, cur = cur.parentElement) {
            if (cur.querySelectorAll) {
                var inputs = cur.querySelectorAll('input[type=""file""]');
                if (inputs && inputs.length === 1) return inputs[0];
            }
        }
        return null;
    }

    window.__klyraDropCommit = function(sessionId, normX, normY) {
        var session = sessions[sessionId];
        delete sessions[sessionId];
        if (!session) return;

        try {
            var files = [];
            for (var i = 0; i < session.builtFiles.length; i++) {
                if (session.builtFiles[i] && session.builtFiles[i].file) {
                    files.push(session.builtFiles[i].file);
                }
            }

            var realDt = new DataTransfer();
            for (var j = 0; j < files.length; j++) {
                realDt.items.add(files[j]);
            }
            realDt.effectAllowed = 'all';
            realDt.dropEffect = 'copy';

            // Ensure hover dropzones are mounted before final elementFromPoint hit-test
            var initialHit = resolvePointTarget(normX, normY);
            if (initialHit && initialHit.el) {
                initialHit.el.dispatchEvent(makeDragEvent('dragenter', initialHit.win, initialHit.x, initialHit.y, realDt, null));
                initialHit.el.dispatchEvent(makeDragEvent('dragover', initialHit.win, initialHit.x, initialHit.y, realDt, null));
            }

            var hit = resolvePointTarget(normX, normY);
            if (!hit || !hit.el) return;

            var dropEvt = makeDragEvent('drop', hit.win, hit.x, hit.y, realDt, null);

            if (session.hasDirectories) {
                var rootEntries = buildVirtualFileSystemEntries(session);
                var folderDt = buildFolderAwareDataTransfer(realDt, rootEntries, files);
                try {
                    Object.defineProperty(dropEvt, 'dataTransfer', {
                        get: function() { return folderDt; },
                        configurable: true
                    });
                } catch (e) {}
            }

            hit.el.dispatchEvent(dropEvt);

            // Standard HTML5 fallback: if no JS drop handler called preventDefault(), populate <input type='file'>
            if (!dropEvt.defaultPrevented && files.length > 0) {
                var fileInput = findAssociatedFileInput(hit.el, hit.doc);
                if (fileInput && !fileInput.disabled) {
                    try {
                        var protoDesc = Object.getOwnPropertyDescriptor(hit.win.HTMLInputElement.prototype, 'files');
                        if (protoDesc && protoDesc.set) {
                            protoDesc.set.call(fileInput, realDt.files);
                        } else {
                            fileInput.files = realDt.files;
                        }
                        fileInput.dispatchEvent(new hit.win.Event('input', { bubbles: true }));
                        fileInput.dispatchEvent(new hit.win.Event('change', { bubbles: true }));
                    } catch (inputErr) {}
                }
            }
        } finally {
            lastHoverTarget = null;
            lastHoverWin = null;
        }
    };
})();";
        }
    }
}

