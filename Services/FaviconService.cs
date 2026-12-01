using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Klyra_Remastered.Models;

namespace Klyra_Remastered.Services
{
    /// <summary>
    /// Universal 4-level favicon pipeline for UWP + WebView2:
    ///   Level 1: Chromium native decoded PNG stream via CoreWebView2.GetFaviconAsync(Png)
    ///   Level 2: Live DOM <link rel="icon" / "apple-touch-icon"> or /favicon.ico byte fetch & decode
    ///   Level 3: Public domain PNG fallback (excluding localhost, IPs, and private/intranet hosts)
    ///   Level 4: Crisp Segoe MDL2 Assets fallback glyph on BrowserTabItem + instant in-memory domain cache
    /// </summary>
    public sealed class FaviconService
    {
        public static FaviconService Instance { get; } = new FaviconService();

        private const int MaxCachedDomains = 256;
        private const int MaxFaviconBytes = 512 * 1024;

        private const string DomFaviconExtractionScript =
            "(() => {" +
            "  try {" +
            "    const sels = [" +
            "      \"link[rel='icon'][type='image/png']\"," +
            "      \"link[rel='shortcut icon']\"," +
            "      \"link[rel*='icon']:not([type='image/svg+xml']):not([href$='.svg'])\"," +
            "      \"link[rel='apple-touch-icon']\"," +
            "      \"link[rel='apple-touch-icon-precomposed']\"," +
            "      \"link[rel*='icon']\"" +
            "    ];" +
            "    const out = [];" +
            "    for (let i = 0; i < sels.length; i++) {" +
            "      const nodes = document.querySelectorAll(sels[i]);" +
            "      for (let j = 0; j < nodes.length; j++) {" +
            "        const href = nodes[j] && nodes[j].href ? String(nodes[j].href).trim() : '';" +
            "        if (href && out.indexOf(href) === -1) out.push(href);" +
            "      }" +
            "    }" +
            "    if (location.origin && location.origin !== 'null' && (location.protocol === 'https:' || location.protocol === 'http:')) {" +
            "      const defIco = location.origin + '/favicon.ico';" +
            "      if (out.indexOf(defIco) === -1) out.push(defIco);" +
            "    }" +
            "    return JSON.stringify(out.slice(0, 5));" +
            "  } catch (e) { return '[]'; }" +
            "})();";

        private readonly Dictionary<string, ImageSource> _domainIconCache =
            new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _domainFaviconUrlCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, int> _tabResolutionVersion =
            new Dictionary<string, int>(StringComparer.Ordinal);

        private readonly HttpClient _http;

        private FaviconService()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = true
            };

            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(6)
            };
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "Accept",
                "image/png,image/webp,image/apng,image/x-icon,image/*,*/*;q=0.8");
        }

        public static string ExtractNormalizedHost(string rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return null;
            if (Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri uri))
            {
                if ((uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                     uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) &&
                    !string.IsNullOrWhiteSpace(uri.Host))
                {
                    return uri.Host.Trim().ToLowerInvariant();
                }
            }
            return null;
        }

        public bool TryGetCachedFavicon(string pageUrl, out ImageSource icon, out string faviconUrl)
        {
            icon = null;
            faviconUrl = null;

            string host = ExtractNormalizedHost(pageUrl);
            if (string.IsNullOrEmpty(host)) return false;

            if (_domainIconCache.TryGetValue(host, out ImageSource cached) && cached != null)
            {
                icon = cached;
                _domainFaviconUrlCache.TryGetValue(host, out faviconUrl);
                return true;
            }
            return false;
        }

        public void ApplyImmediateCacheOrReset(BrowserTabItem tab, string targetUrl)
        {
            if (tab == null) return;

            if (tab.IsNewTab || string.IsNullOrWhiteSpace(targetUrl) ||
                targetUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                targetUrl.StartsWith("klyra://", StringComparison.OrdinalIgnoreCase))
            {
                tab.FaviconSource = null;
                tab.FaviconUrl = null;
                return;
            }

            if (TryGetCachedFavicon(targetUrl, out ImageSource cachedIcon, out string cachedFavUrl))
            {
                tab.FaviconSource = cachedIcon;
                if (!string.IsNullOrWhiteSpace(cachedFavUrl))
                {
                    tab.FaviconUrl = cachedFavUrl;
                }
                return;
            }

            // Clear stale icon only if the tab moved to a different host
            string prevHost = ExtractNormalizedHost(tab.FaviconUrl) ?? ExtractNormalizedHost(tab.LastCommittedUrl);
            string nextHost = ExtractNormalizedHost(targetUrl);
            if (!string.IsNullOrEmpty(prevHost) &&
                !string.IsNullOrEmpty(nextHost) &&
                !string.Equals(prevHost, nextHost, StringComparison.OrdinalIgnoreCase))
            {
                tab.FaviconSource = null;
                tab.FaviconUrl = null;
            }
        }

        public void CancelTabPendingResolutions(BrowserTabItem tab)
        {
            if (tab == null) return;
            _tabResolutionVersion.Remove(tab.Id);
        }

        /// <summary>
        /// Runs the 4-level universal favicon resolution pipeline for a live browser tab on the UI thread.
        /// </summary>
        public async Task ResolveAndApplyFaviconAsync(BrowserTabItem tab, bool allowDomAndNetworkFallbacks = true)
        {
            if (tab == null || tab.IsClosingAnimated || tab.IsNewTab) return;

            CoreWebView2 core = tab.WebView?.CoreWebView2;
            if (core == null) return;

            string liveSource = null;
            try { liveSource = core.Source; } catch { }
            string effectivePageUrl = !string.IsNullOrWhiteSpace(liveSource) &&
                                      (liveSource.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                       liveSource.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                ? liveSource
                : tab.Url;

            string targetHost = ExtractNormalizedHost(effectivePageUrl);
            if (string.IsNullOrEmpty(targetHost)) return;

            int nextVer = 1;
            if (_tabResolutionVersion.TryGetValue(tab.Id, out int existingVer))
            {
                nextVer = existingVer + 1;
            }
            _tabResolutionVersion[tab.Id] = nextVer;

            // Instant domain cache hit so tab displays icon immediately while Level 1 verifies freshest version
            if (tab.FaviconSource == null && TryGetCachedFavicon(effectivePageUrl, out ImageSource cachedImg, out string cachedUrl))
            {
                tab.FaviconSource = cachedImg;
                if (!string.IsNullOrWhiteSpace(cachedUrl))
                {
                    tab.FaviconUrl = cachedUrl;
                }
            }

            // =================================================================
            // LEVEL 1: Native Chromium PNG stream via CoreWebView2.GetFaviconAsync
            // Converts .svg, multi-layer .ico, .webp, cookies/auth icons into pure PNG!
            // =================================================================
            try
            {
                using (IRandomAccessStream nativePngStream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png))
                {
                    if (!IsStillValidForTab(tab, targetHost, nextVer)) return;

                    if (nativePngStream != null && nativePngStream.Size > 0)
                    {
                        nativePngStream.Seek(0);
                        var bmp = new BitmapImage { DecodePixelWidth = 32 };
                        await bmp.SetSourceAsync(nativePngStream);

                        if (bmp.PixelWidth > 0 && IsStillValidForTab(tab, targetHost, nextVer))
                        {
                            string favUri = null;
                            try { favUri = core.FaviconUri; } catch { }
                            if (string.IsNullOrWhiteSpace(favUri) && Uri.TryCreate(effectivePageUrl, UriKind.Absolute, out Uri pUri))
                            {
                                favUri = $"{pUri.Scheme}://{pUri.Authority}/favicon.ico";
                            }

                            StoreInCacheAndApply(tab, targetHost, bmp, favUri);
                            return;
                        }
                    }
                }
            }
            catch
            {
                // Proceed seamlessly to Level 2
            }

            if (!allowDomAndNetworkFallbacks || !IsStillValidForTab(tab, targetHost, nextVer))
            {
                return;
            }

            // =================================================================
            // LEVEL 2: Extract candidate icon URLs from live DOM (<link rel*='icon'> / apple-touch-icon / /favicon.ico)
            // =================================================================
            List<string> candidateUrls = new List<string>();
            try
            {
                string rawFavUri = core.FaviconUri;
                if (!string.IsNullOrWhiteSpace(rawFavUri))
                {
                    candidateUrls.Add(rawFavUri.Trim());
                }
            }
            catch { }

            try
            {
                if (tab.WebView != null && !tab.IsClosingAnimated)
                {
                    string scriptJsonResult = await tab.WebView.ExecuteScriptAsync(DomFaviconExtractionScript);
                    if (!string.IsNullOrWhiteSpace(scriptJsonResult) &&
                        JsonValue.TryParse(scriptJsonResult, out JsonValue outerVal) &&
                        outerVal.ValueType == JsonValueType.String)
                    {
                        string innerArrayJson = outerVal.GetString();
                        if (!string.IsNullOrWhiteSpace(innerArrayJson) &&
                            JsonArray.TryParse(innerArrayJson, out JsonArray arr))
                        {
                            foreach (IJsonValue item in arr)
                            {
                                if (item.ValueType == JsonValueType.String)
                                {
                                    string href = item.GetString();
                                    if (!string.IsNullOrWhiteSpace(href) && !candidateUrls.Contains(href))
                                    {
                                        candidateUrls.Add(href);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            if (!IsStillValidForTab(tab, targetHost, nextVer)) return;

            for (int i = 0; i < candidateUrls.Count; i++)
            {
                string candidate = candidateUrls[i];
                BitmapImage decoded = await TryFetchAndDecodeIconUrlAsync(candidate, effectivePageUrl);
                if (!IsStillValidForTab(tab, targetHost, nextVer)) return;

                if (decoded != null)
                {
                    StoreInCacheAndApply(tab, targetHost, decoded, candidate);
                    return;
                }
            }

            // =================================================================
            // LEVEL 3: Public Domain PNG Service Fallback (Google S2 Favicons 32px PNG)
            // Strictly for public domains ONLY (never localhost, raw IPs, or intranet hosts)
            // =================================================================
            if (Uri.TryCreate(effectivePageUrl, UriKind.Absolute, out Uri publicCheckUri) &&
                IsEligiblePublicWebDomain(publicCheckUri))
            {
                string origin = $"{publicCheckUri.Scheme}://{publicCheckUri.Host}";
                string s2Url = $"https://www.google.com/s2/favicons?sz=32&domain_url={Uri.EscapeDataString(origin)}";
                BitmapImage fallbackPng = await TryFetchAndDecodeIconUrlAsync(s2Url, null);

                if (!IsStillValidForTab(tab, targetHost, nextVer)) return;

                if (fallbackPng != null)
                {
                    StoreInCacheAndApply(tab, targetHost, fallbackPng, s2Url);
                    return;
                }
            }

            // =================================================================
            // LEVEL 4: Default crisp Segoe MDL2 Assets glyph (handled via HasCustomFavicon == false -> DefaultTabGlyph)
            // =================================================================
        }

        private bool IsStillValidForTab(BrowserTabItem tab, string expectedHost, int expectedVersion)
        {
            if (tab == null || tab.IsClosingAnimated || tab.IsNewTab) return false;

            if (_tabResolutionVersion.TryGetValue(tab.Id, out int currentVer) && currentVer != expectedVersion)
            {
                // Allow older pass to complete only if the tab still has no custom favicon on the same host
                if (tab.FaviconSource != null) return false;
            }

            string currentHost = ExtractNormalizedHost(tab.Url);
            return string.Equals(currentHost, expectedHost, StringComparison.OrdinalIgnoreCase);
        }

        private void StoreInCacheAndApply(BrowserTabItem tab, string host, ImageSource image, string faviconUrl)
        {
            if (image == null || string.IsNullOrEmpty(host)) return;

            if (_domainIconCache.Count >= MaxCachedDomains && !_domainIconCache.ContainsKey(host))
            {
                _domainIconCache.Clear();
                _domainFaviconUrlCache.Clear();
            }

            _domainIconCache[host] = image;
            if (!string.IsNullOrWhiteSpace(faviconUrl))
            {
                _domainFaviconUrlCache[host] = faviconUrl;
                tab.FaviconUrl = faviconUrl;
            }

            tab.FaviconSource = image;
        }

        private async Task<BitmapImage> TryFetchAndDecodeIconUrlAsync(string iconUrl, string refererPageUrl)
        {
            if (string.IsNullOrWhiteSpace(iconUrl)) return null;

            try
            {
                // Handle data:image/png;base64,... or data:image/x-icon;base64,...
                if (iconUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    if (iconUrl.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase))
                    {
                        // UWP BitmapImage cannot decode raw SVG data URLs directly
                        return null;
                    }

                    int commaIdx = iconUrl.IndexOf(',');
                    if (commaIdx <= 5 || commaIdx >= iconUrl.Length - 1) return null;

                    string meta = iconUrl.Substring(0, commaIdx);
                    if (meta.IndexOf(";base64", StringComparison.OrdinalIgnoreCase) < 0) return null;

                    byte[] rawBytes = Convert.FromBase64String(iconUrl.Substring(commaIdx + 1).Trim());
                    return await DecodeRasterBytesToBitmapAsync(rawBytes);
                }

                if (!Uri.TryCreate(iconUrl, UriKind.Absolute, out Uri uri)) return null;
                if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
                    !uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                // Skip raw .svg URLs in Level 2 so Level 3 can fetch a pre-rasterized PNG cleanly
                if (uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                using (var req = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    if (!string.IsNullOrWhiteSpace(refererPageUrl) &&
                        Uri.TryCreate(refererPageUrl, UriKind.Absolute, out Uri refUri))
                    {
                        req.Headers.Referrer = new Uri($"{refUri.Scheme}://{refUri.Authority}/");
                    }

                    using (HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                    {
                        if (!resp.IsSuccessStatusCode || resp.Content == null) return null;

                        string mediaType = resp.Content.Headers?.ContentType?.MediaType ?? string.Empty;
                        if (mediaType.IndexOf("svg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mediaType.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mediaType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return null;
                        }

                        long? contentLen = resp.Content.Headers?.ContentLength;
                        if (contentLen.HasValue && (contentLen.Value <= 0 || contentLen.Value > MaxFaviconBytes))
                        {
                            return null;
                        }

                        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
                        if (bytes == null || bytes.Length == 0 || bytes.Length > MaxFaviconBytes)
                        {
                            return null;
                        }

                        if (LooksLikeSvgOrHtmlPayload(bytes))
                        {
                            return null;
                        }

                        return await DecodeRasterBytesToBitmapAsync(bytes);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool LooksLikeSvgOrHtmlPayload(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 5) return true;

            int offset = 0;
            while (offset < bytes.Length && offset < 32 &&
                   (bytes[offset] == 0x20 || bytes[offset] == 0x09 || bytes[offset] == 0x0D || bytes[offset] == 0x0A ||
                    bytes[offset] == 0xEF || bytes[offset] == 0xBB || bytes[offset] == 0xBF))
            {
                offset++;
            }

            if (offset < bytes.Length && bytes[offset] == (byte)'<')
            {
                int sampleLen = Math.Min(128, bytes.Length - offset);
                string head = Encoding.ASCII.GetString(bytes, offset, sampleLen);
                if (head.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    head.IndexOf("<?xml", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    head.IndexOf("<!doctype", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    head.IndexOf("<html", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static async Task<BitmapImage> DecodeRasterBytesToBitmapAsync(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;

            using (var memStream = new InMemoryRandomAccessStream())
            {
                await memStream.WriteAsync(bytes.AsBuffer());
                memStream.Seek(0);

                var bmp = new BitmapImage
                {
                    DecodePixelWidth = 32
                };
                await bmp.SetSourceAsync(memStream);

                return bmp.PixelWidth > 0 ? bmp : null;
            }
        }

        private static bool IsEligiblePublicWebDomain(Uri uri)
        {
            if (uri == null) return false;
            if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
                !uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string host = uri.Host?.Trim();
            if (string.IsNullOrWhiteSpace(host)) return false;

            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                !host.Contains("."))
            {
                return false;
            }

            // Never query external service for IPv4 or IPv6 literals (127.0.0.1, 192.168.x.x, 10.x.x.x, ::1, etc.)
            if (IPAddress.TryParse(host, out _))
            {
                return false;
            }

            string lower = host.ToLowerInvariant();
            if (lower.EndsWith(".local", StringComparison.Ordinal) ||
                lower.EndsWith(".internal", StringComparison.Ordinal) ||
                lower.EndsWith(".intranet", StringComparison.Ordinal) ||
                lower.EndsWith(".lan", StringComparison.Ordinal) ||
                lower.EndsWith(".home", StringComparison.Ordinal) ||
                lower.EndsWith(".corp", StringComparison.Ordinal) ||
                lower.EndsWith(".test", StringComparison.Ordinal) ||
                lower.EndsWith(".invalid", StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }
    }
}

