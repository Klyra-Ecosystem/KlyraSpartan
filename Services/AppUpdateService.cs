using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Storage;
using Windows.System;

namespace Klyra_Remastered.Services
{
    public enum AppUpdateCheckStatus
    {
        UpToDate = 0,
        UpdateAvailable = 1,
        NoReleasesPublished = 2,
        NetworkError = 3
    }

    public enum UpdateInstallerKind
    {
        MsixOrBundle = 0,
        AppInstaller = 1,
        Win32Executable = 2,
        WebReleasePageFallback = 3
    }

    public sealed class AppReleaseAsset
    {
        public string Name { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public ulong SizeBytes { get; set; }
        public UpdateInstallerKind Kind { get; set; }
    }

    public sealed class AppReleaseInfo
    {
        public string TagName { get; set; } = string.Empty;
        public Version ParsedVersion { get; set; } = new Version(1, 0, 0, 0);
        public string VersionString { get; set; } = "1.0.0.0";
        public string ReleaseTitle { get; set; } = string.Empty;
        public string HtmlUrl { get; set; } = AppUpdateService.ReleasesPageUrl;
        public List<AppReleaseAsset> Assets { get; } = new List<AppReleaseAsset>();
    }

    public sealed class AppUpdateCheckOutcome
    {
        public AppUpdateCheckStatus Status { get; set; }
        public Version CurrentVersion { get; set; }
        public string CurrentVersionString { get; set; }
        public AppReleaseInfo LatestRelease { get; set; }
        public string ErrorDetail { get; set; }
    }

    public struct AppUpdateDownloadProgress
    {
        public ulong BytesReceived;
        public ulong TotalBytes;

        public double Percentage => TotalBytes > 0
            ? Math.Min(100.0, (BytesReceived * 100.0) / TotalBytes)
            : 0.0;
    }

    /// <summary>
    /// Checks GitHub Releases (REST API + HTML redirect/expanded_assets fallback) for Klyra Spartan updates,
    /// selects the optimal architecture-matched MSIX/MSIXBundle/AppInstaller/Setup.exe asset, and streams updates.
    /// </summary>
    public sealed class AppUpdateService
    {
        public static AppUpdateService Instance { get; } = new AppUpdateService();

        public const string LatestReleaseApiUrl = "https://api.github.com/repos/Klyra-Ecosystem/KlyraSpartan/releases/latest";
        public const string LatestReleaseHtmlUrl = "https://github.com/Klyra-Ecosystem/KlyraSpartan/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/Klyra-Ecosystem/KlyraSpartan/releases";
        private const string ExpandedAssetsUrlFormat = "https://github.com/Klyra-Ecosystem/KlyraSpartan/releases/expanded_assets/{0}";
        private const string RequiredUserAgent = "KlyraSpartan-Browser";

        private readonly HttpClient _http;
        private readonly SemaphoreSlim _checkGate = new SemaphoreSlim(1, 1);

        private AppUpdateService()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = true
            };

            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", RequiredUserAgent);
        }

        public static Version GetCurrentInstalledVersion()
        {
            try
            {
                PackageVersion v = Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build, v.Revision);
            }
            catch
            {
                return new Version(1, 0, 0, 0);
            }
        }

        public static string GetCurrentInstalledVersionString()
        {
            return FormatVersionFourParts(GetCurrentInstalledVersion());
        }

        public static string FormatVersionFourParts(Version v)
        {
            if (v == null) return "1.0.0.0";
            int major = Math.Max(0, v.Major);
            int minor = Math.Max(0, v.Minor);
            int build = Math.Max(0, v.Build);
            int rev = Math.Max(0, v.Revision);
            return $"{major}.{minor}.{build}.{rev}";
        }

        public static bool TryParseNormalizedVersion(string rawTag, out Version normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(rawTag)) return false;

            string s = rawTag.Trim();
            if (s.StartsWith("refs/tags/", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring("refs/tags/".Length);
            }

            // Strip common prefixes such as "v", "V", "release-"
            s = Regex.Replace(s, @"^(?:release[-_]?|[vV])+", string.Empty);

            // Strip pre-release or build metadata suffixes (-beta.1, +sha, etc.)
            int dashIdx = s.IndexOfAny(new[] { '-', '+', ' ' });
            if (dashIdx > 0)
            {
                s = s.Substring(0, dashIdx);
            }

            string[] rawParts = s.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (rawParts.Length == 0 || rawParts.Length > 4) return false;

            int[] nums = new int[4];
            for (int i = 0; i < rawParts.Length; i++)
            {
                if (!int.TryParse(rawParts[i], out int n) || n < 0)
                {
                    return false;
                }
                nums[i] = n;
            }

            normalized = new Version(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        public async Task<AppUpdateCheckOutcome> CheckForUpdateAsync()
        {
            Version currentVer = GetCurrentInstalledVersion();
            string currentStr = FormatVersionFourParts(currentVer);

            await _checkGate.WaitAsync();
            try
            {
                // 1. Primary check via GitHub REST API (/releases/latest with mandatory User-Agent)
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl))
                    {
                        req.Headers.TryAddWithoutValidation("User-Agent", RequiredUserAgent);
                        req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                        using (HttpResponseMessage resp = await _http.SendAsync(req))
                        {
                            if (resp.StatusCode == HttpStatusCode.NotFound)
                            {
                                // Repository exists without published releases yet (or no latest release)
                                return new AppUpdateCheckOutcome
                                {
                                    Status = AppUpdateCheckStatus.NoReleasesPublished,
                                    CurrentVersion = currentVer,
                                    CurrentVersionString = currentStr
                                };
                            }

                            if (resp.IsSuccessStatusCode)
                            {
                                string jsonText = await resp.Content.ReadAsStringAsync();
                                if (!string.IsNullOrWhiteSpace(jsonText) &&
                                    JsonObject.TryParse(jsonText, out JsonObject root))
                                {
                                    AppReleaseInfo release = ParseGitHubReleaseJson(root);
                                    if (release != null)
                                    {
                                        return BuildComparisonOutcome(currentVer, currentStr, release);
                                    }
                                }
                            }
                            // On 403/429 rate-limit or 5xx, fall through to HTML redirect fallback below!
                        }
                    }
                }
                catch
                {
                    // Fall through to HTML redirect fallback
                }

                // 2. Fallback: Resolve HTML /releases/latest redirect (/releases/tag/vX.X.X.X)
                return await CheckViaHtmlRedirectFallbackAsync(currentVer, currentStr);
            }
            finally
            {
                _checkGate.Release();
            }
        }

        private async Task<AppUpdateCheckOutcome> CheckViaHtmlRedirectFallbackAsync(Version currentVer, string currentStr)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseHtmlUrl))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", RequiredUserAgent);
                    req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");

                    using (HttpResponseMessage resp = await _http.SendAsync(req))
                    {
                        if (resp.StatusCode == HttpStatusCode.NotFound)
                        {
                            return new AppUpdateCheckOutcome
                            {
                                Status = AppUpdateCheckStatus.NoReleasesPublished,
                                CurrentVersion = currentVer,
                                CurrentVersionString = currentStr
                            };
                        }

                        if (!resp.IsSuccessStatusCode)
                        {
                            return new AppUpdateCheckOutcome
                            {
                                Status = AppUpdateCheckStatus.NetworkError,
                                CurrentVersion = currentVer,
                                CurrentVersionString = currentStr,
                                ErrorDetail = $"HTTP {(int)resp.StatusCode}"
                            };
                        }

                        string finalUrl = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? string.Empty;
                        string html = await resp.Content.ReadAsStringAsync() ?? string.Empty;

                        string extractedTag = ExtractTagFromUrlOrHtml(finalUrl, html);
                        if (string.IsNullOrWhiteSpace(extractedTag))
                        {
                            return new AppUpdateCheckOutcome
                            {
                                Status = AppUpdateCheckStatus.NoReleasesPublished,
                                CurrentVersion = currentVer,
                                CurrentVersionString = currentStr
                            };
                        }

                        if (!TryParseNormalizedVersion(extractedTag, out Version parsedVer))
                        {
                            return new AppUpdateCheckOutcome
                            {
                                Status = AppUpdateCheckStatus.NoReleasesPublished,
                                CurrentVersion = currentVer,
                                CurrentVersionString = currentStr
                            };
                        }

                        var release = new AppReleaseInfo
                        {
                            TagName = extractedTag,
                            ParsedVersion = parsedVer,
                            VersionString = FormatVersionFourParts(parsedVer),
                            ReleaseTitle = extractedTag,
                            HtmlUrl = !string.IsNullOrWhiteSpace(finalUrl) && finalUrl.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase) >= 0
                                ? finalUrl
                                : $"https://github.com/Klyra-Ecosystem/KlyraSpartan/releases/tag/{Uri.EscapeDataString(extractedTag)}"
                        };

                        PopulateAssetsFromHtml(release, html);

                        // GitHub lazy-loads release assets in /releases/expanded_assets/{tag}
                        if (release.Assets.Count == 0 && parsedVer > currentVer)
                        {
                            try
                            {
                                string expandedUrl = string.Format(ExpandedAssetsUrlFormat, Uri.EscapeDataString(extractedTag));
                                using (var assetsReq = new HttpRequestMessage(HttpMethod.Get, expandedUrl))
                                {
                                    assetsReq.Headers.TryAddWithoutValidation("User-Agent", RequiredUserAgent);
                                    using (HttpResponseMessage assetsResp = await _http.SendAsync(assetsReq))
                                    {
                                        if (assetsResp.IsSuccessStatusCode)
                                        {
                                            string assetsHtml = await assetsResp.Content.ReadAsStringAsync();
                                            PopulateAssetsFromHtml(release, assetsHtml);
                                        }
                                    }
                                }
                            }
                            catch { }
                        }

                        return BuildComparisonOutcome(currentVer, currentStr, release);
                    }
                }
            }
            catch (Exception ex)
            {
                return new AppUpdateCheckOutcome
                {
                    Status = AppUpdateCheckStatus.NetworkError,
                    CurrentVersion = currentVer,
                    CurrentVersionString = currentStr,
                    ErrorDetail = ex.Message
                };
            }
        }

        private static AppUpdateCheckOutcome BuildComparisonOutcome(Version currentVer, string currentStr, AppReleaseInfo release)
        {
            bool newer = release != null && release.ParsedVersion != null && release.ParsedVersion > currentVer;
            return new AppUpdateCheckOutcome
            {
                Status = newer ? AppUpdateCheckStatus.UpdateAvailable : AppUpdateCheckStatus.UpToDate,
                CurrentVersion = currentVer,
                CurrentVersionString = currentStr,
                LatestRelease = release
            };
        }

        private static AppReleaseInfo ParseGitHubReleaseJson(JsonObject root)
        {
            if (root == null) return null;

            bool isDraft = KlyraAccountService.GetOptionalBool(root, "draft");
            if (isDraft) return null;

            string tagName = KlyraAccountService.GetOptionalString(root, "tag_name");
            if (!TryParseNormalizedVersion(tagName, out Version parsedVer))
            {
                return null;
            }

            string htmlUrl = KlyraAccountService.GetOptionalString(root, "html_url");
            string name = KlyraAccountService.GetOptionalString(root, "name");

            var info = new AppReleaseInfo
            {
                TagName = tagName,
                ParsedVersion = parsedVer,
                VersionString = FormatVersionFourParts(parsedVer),
                ReleaseTitle = !string.IsNullOrWhiteSpace(name) ? name : tagName,
                HtmlUrl = !string.IsNullOrWhiteSpace(htmlUrl) ? htmlUrl : ReleasesPageUrl
            };

            JsonArray assetsArr = KlyraAccountService.GetOptionalArray(root, "assets");
            if (assetsArr != null)
            {
                foreach (IJsonValue val in assetsArr)
                {
                    if (val.ValueType != JsonValueType.Object) continue;
                    JsonObject aObj = val.GetObject();
                    string assetName = KlyraAccountService.GetOptionalString(aObj, "name");
                    string downloadUrl = KlyraAccountService.GetOptionalString(aObj, "browser_download_url");
                    if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl))
                        continue;

                    ulong size = 0;
                    if (aObj.TryGetValue("size", out IJsonValue szVal) && szVal.ValueType == JsonValueType.Number)
                    {
                        double num = szVal.GetNumber();
                        if (num > 0) size = (ulong)num;
                    }

                    UpdateInstallerKind? kind = ClassifyAssetByName(assetName);
                    if (kind.HasValue)
                    {
                        info.Assets.Add(new AppReleaseAsset
                        {
                            Name = assetName,
                            DownloadUrl = downloadUrl,
                            SizeBytes = size,
                            Kind = kind.Value
                        });
                    }
                }
            }

            return info;
        }

        private static string ExtractTagFromUrlOrHtml(string finalUrl, string html)
        {
            if (!string.IsNullOrWhiteSpace(finalUrl))
            {
                Match urlMatch = Regex.Match(finalUrl, @"/releases/tag/([^""'/?#\s<>]+)", RegexOptions.IgnoreCase);
                if (urlMatch.Success)
                {
                    return Uri.UnescapeDataString(urlMatch.Groups[1].Value);
                }
            }

            if (!string.IsNullOrWhiteSpace(html))
            {
                Match htmlMatch = Regex.Match(html, @"/Klyra-Ecosystem/KlyraSpartan/releases/tag/([^""'/?#\s<>]+)", RegexOptions.IgnoreCase);
                if (htmlMatch.Success)
                {
                    return Uri.UnescapeDataString(htmlMatch.Groups[1].Value);
                }
            }

            return null;
        }

        private static void PopulateAssetsFromHtml(AppReleaseInfo release, string html)
        {
            if (release == null || string.IsNullOrWhiteSpace(html)) return;

            var regex = new Regex(@"href=""(/Klyra-Ecosystem/KlyraSpartan/releases/download/[^""?#\s<>]+)""", RegexOptions.IgnoreCase);
            foreach (Match m in regex.Matches(html))
            {
                string relPath = WebUtility.HtmlDecode(m.Groups[1].Value);
                string fullUrl = "https://github.com" + relPath;
                string fileName = Uri.UnescapeDataString(Path.GetFileName(relPath));
                UpdateInstallerKind? kind = ClassifyAssetByName(fileName);
                if (kind.HasValue && !release.Assets.Any(a => string.Equals(a.DownloadUrl, fullUrl, StringComparison.OrdinalIgnoreCase)))
                {
                    release.Assets.Add(new AppReleaseAsset
                    {
                        Name = fileName,
                        DownloadUrl = fullUrl,
                        Kind = kind.Value
                    });
                }
            }
        }

        private static UpdateInstallerKind? ClassifyAssetByName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            string lower = fileName.Trim().ToLowerInvariant();

            // Skip debug symbol packages (.appxsym) or certificate-only files
            if (lower.EndsWith(".appxsym", StringComparison.Ordinal) ||
                lower.EndsWith(".cer", StringComparison.Ordinal) ||
                lower.EndsWith(".pdb", StringComparison.Ordinal) ||
                lower.EndsWith(".sha256", StringComparison.Ordinal) ||
                lower.EndsWith(".txt", StringComparison.Ordinal))
            {
                return null;
            }

            if (lower.EndsWith(".msixbundle", StringComparison.Ordinal) ||
                lower.EndsWith(".appxbundle", StringComparison.Ordinal) ||
                lower.EndsWith(".msix", StringComparison.Ordinal) ||
                lower.EndsWith(".appx", StringComparison.Ordinal))
            {
                return UpdateInstallerKind.MsixOrBundle;
            }

            if (lower.EndsWith(".appinstaller", StringComparison.Ordinal))
            {
                return UpdateInstallerKind.AppInstaller;
            }

            if (lower.EndsWith(".exe", StringComparison.Ordinal) ||
                lower.EndsWith(".msi", StringComparison.Ordinal))
            {
                return UpdateInstallerKind.Win32Executable;
            }

            return null;
        }

        /// <summary>
        /// Selects the best release asset matching Package.Current.Id.Architecture:
        ///   1. .msixbundle / .appxbundle
        ///   2. Architecture-matched (or neutral) .msix / .appx
        ///   3. .appinstaller
        ///   4. Architecture-matched (or neutral) .exe / .msi
        /// </summary>
        public AppReleaseAsset SelectBestAsset(AppReleaseInfo release)
        {
            if (release == null || release.Assets.Count == 0) return null;

            ProcessorArchitecture currentArch = ProcessorArchitecture.X64;
            try
            {
                currentArch = Package.Current.Id.Architecture;
            }
            catch { }

            return release.Assets
                .Where(a => IsAssetCompatibleWithArchitecture(a.Name, currentArch))
                .OrderByDescending(a => ScoreAsset(a, currentArch))
                .FirstOrDefault()
                ?? release.Assets.OrderByDescending(a => ScoreAsset(a, currentArch)).FirstOrDefault();
        }

        private static bool IsAssetCompatibleWithArchitecture(string fileName, ProcessorArchitecture arch)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            string lower = fileName.ToLowerInvariant();

            if (lower.EndsWith(".msixbundle", StringComparison.Ordinal) ||
                lower.EndsWith(".appxbundle", StringComparison.Ordinal))
            {
                return true;
            }

            bool hasX64 = lower.Contains("x64") || lower.Contains("amd64") || lower.Contains("win64");
            bool hasX86 = lower.Contains("x86") || lower.Contains("win32");
            bool hasArm64 = lower.Contains("arm64") || lower.Contains("aarch64");
            bool hasArm32 = !hasArm64 && Regex.IsMatch(lower, @"(^|[_\-\.])arm([_\-\.]|$)");

            bool hasAnyExplicitArch = hasX64 || hasX86 || hasArm64 || hasArm32;
            if (!hasAnyExplicitArch)
            {
                return true;
            }

            switch (arch)
            {
                case ProcessorArchitecture.X64:
                    return hasX64 || hasX86;
                case ProcessorArchitecture.X86:
                    return hasX86;
                case ProcessorArchitecture.Arm64:
                    return hasArm64 || hasArm32 || hasX64 || hasX86;
                case ProcessorArchitecture.Arm:
                    return hasArm32;
                default:
                    return true;
            }
        }

        private static int ScoreAsset(AppReleaseAsset asset, ProcessorArchitecture arch)
        {
            string lower = (asset.Name ?? string.Empty).ToLowerInvariant();
            int score = 0;

            if (lower.EndsWith(".msixbundle", StringComparison.Ordinal) ||
                lower.EndsWith(".appxbundle", StringComparison.Ordinal))
            {
                score += 1000;
            }
            else if (asset.Kind == UpdateInstallerKind.MsixOrBundle)
            {
                score += 800;
            }
            else if (asset.Kind == UpdateInstallerKind.AppInstaller)
            {
                score += 600;
            }
            else if (asset.Kind == UpdateInstallerKind.Win32Executable)
            {
                score += 400;
            }

            switch (arch)
            {
                case ProcessorArchitecture.X64:
                    if (lower.Contains("x64") || lower.Contains("amd64")) score += 120;
                    else if (lower.Contains("x86")) score += 30;
                    break;
                case ProcessorArchitecture.X86:
                    if (lower.Contains("x86") || lower.Contains("win32")) score += 120;
                    break;
                case ProcessorArchitecture.Arm64:
                    if (lower.Contains("arm64") || lower.Contains("aarch64")) score += 120;
                    break;
                case ProcessorArchitecture.Arm:
                    if (Regex.IsMatch(lower, @"(^|[_\-\.])arm([_\-\.]|$)")) score += 120;
                    break;
            }

            return score;
        }

        public async Task<StorageFile> DownloadAssetToFolderAsync(
            AppReleaseAsset asset,
            StorageFolder targetFolder,
            IProgress<AppUpdateDownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (asset == null || string.IsNullOrWhiteSpace(asset.DownloadUrl) || targetFolder == null)
            {
                throw new InvalidOperationException("Invalid update asset.");
            }

            string safeName = SanitizeFileName(asset.Name);
            StorageFile destFile = await targetFolder.CreateFileAsync(safeName, CreationCollisionOption.ReplaceExisting);

            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", RequiredUserAgent);
                    req.Headers.TryAddWithoutValidation("Accept", "application/octet-stream,*/*");

                    using (HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                    {
                        resp.EnsureSuccessStatusCode();

                        ulong totalBytes = asset.SizeBytes;
                        if (resp.Content.Headers?.ContentLength != null && resp.Content.Headers.ContentLength.Value > 0)
                        {
                            totalBytes = (ulong)resp.Content.Headers.ContentLength.Value;
                        }

                        using (Stream netStream = await resp.Content.ReadAsStreamAsync())
                        using (Stream fileStream = await destFile.OpenStreamForWriteAsync())
                        {
                            fileStream.SetLength(0);
                            byte[] buffer = new byte[65536];
                            ulong received = 0;
                            DateTime lastReportUtc = DateTime.MinValue;

                            while (true)
                            {
                                int read = await netStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                                if (read <= 0) break;

                                await fileStream.WriteAsync(buffer, 0, read, cancellationToken);
                                received += (ulong)read;

                                DateTime now = DateTime.UtcNow;
                                if ((now - lastReportUtc).TotalMilliseconds >= 65 || (totalBytes > 0 && received >= totalBytes))
                                {
                                    lastReportUtc = now;
                                    progress?.Report(new AppUpdateDownloadProgress
                                    {
                                        BytesReceived = received,
                                        TotalBytes = totalBytes
                                    });
                                }
                            }

                            await fileStream.FlushAsync(cancellationToken);
                            progress?.Report(new AppUpdateDownloadProgress
                            {
                                BytesReceived = received,
                                TotalBytes = totalBytes > 0 ? totalBytes : received
                            });
                        }
                    }
                }

                return destFile;
            }
            catch
            {
                try { await destFile.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                throw;
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "KlyraSpartan_Update.msixbundle";
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }
            return string.IsNullOrWhiteSpace(name) ? "KlyraSpartan_Update.msixbundle" : name.Trim();
        }
    }
}

