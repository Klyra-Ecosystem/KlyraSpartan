using System;
using Windows.UI;
using Windows.UI.Xaml.Media;
using Klyra_Remastered.Models;

namespace Klyra_Remastered.Helpers
{
    public static class UrlHelper
    {
        private static readonly string[] TilePalette = new[]
        {
            "#0078D7", "#107C10", "#D83B01", "#5C2D91",
            "#008272", "#C50F1F", "#0063B1", "#CA5010"
        };

        public static string ResolveInputToUrl(string rawInput, SearchEngineType searchEngine)
        {
            if (string.IsNullOrWhiteSpace(rawInput))
            {
                return "about:tabs";
            }

            string trimmed = rawInput.Trim();

            if (trimmed.Equals("about:tabs", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("about:start", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("edge://newtab", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("edge://newtab/", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("chrome://newtab", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("chrome://newtab/", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("klyra://newtab", StringComparison.OrdinalIgnoreCase))
            {
                return "about:tabs";
            }

            // Redirect or block internal Chromium / Microsoft Edge protocol schemes so Edge UI never leaks
            if (trimmed.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase))
            {
                string pathPart = trimmed.Substring(trimmed.IndexOf("://", StringComparison.Ordinal) + 3).TrimEnd('/').ToLowerInvariant();
                if (pathPart == "downloads") return "klyra://downloads";
                if (pathPart == "history") return "klyra://history";
                if (pathPart == "favorites" || pathPart == "bookmarks") return "klyra://favorites";
                if (pathPart == "settings") return "klyra://settings";
                return "klyra://blocked-internal";
            }

            if (trimmed.StartsWith("klyra://", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            // Detect localhost or domain-like input without spaces
            bool hasSpace = trimmed.Contains(" ");
            if (!hasSpace)
            {
                if (trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
                    IsIpAddressLike(trimmed))
                {
                    return "http://" + trimmed;
                }

                int dotIdx = trimmed.IndexOf('.');
                if (dotIdx > 0 && dotIdx < trimmed.Length - 1)
                {
                    return "https://" + trimmed;
                }
            }

            return BuildSearchUrl(trimmed, searchEngine);
        }

        public static string BuildSearchUrl(string query, SearchEngineType engine)
        {
            string encoded = Uri.EscapeDataString(query ?? string.Empty);
            switch (engine)
            {
                case SearchEngineType.Google:
                    return "https://www.google.com/search?q=" + encoded;
                case SearchEngineType.DuckDuckGo:
                    return "https://duckduckgo.com/?q=" + encoded;
                case SearchEngineType.Bing:
                default:
                    return "https://www.bing.com/search?q=" + encoded;
            }
        }

        public static string ExtractDomain(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && !string.IsNullOrEmpty(uri.Host))
            {
                string host = uri.Host;
                if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                {
                    host = host.Substring(4);
                }
                return host;
            }
            return url;
        }

        public static string ExtractMonogram(string title, string url)
        {
            string source = !string.IsNullOrWhiteSpace(title) ? title.Trim() : ExtractDomain(url);
            if (string.IsNullOrWhiteSpace(source)) return "K";
            foreach (char c in source)
            {
                if (char.IsLetterOrDigit(c))
                {
                    return char.ToUpperInvariant(c).ToString();
                }
            }
            return "W";
        }

        public static string GetFaviconServiceUrl(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) &&
                (uri.Scheme == "http" || uri.Scheme == "https") &&
                !string.IsNullOrEmpty(uri.Host))
            {
                return $"{uri.Scheme}://{uri.Host}/favicon.ico";
            }
            return string.Empty;
        }

        public static string PickAccentHex(string key)
        {
            if (string.IsNullOrEmpty(key)) return TilePalette[0];
            int hash = 17;
            for (int i = 0; i < key.Length; i++)
            {
                hash = unchecked(hash * 31 + char.ToLowerInvariant(key[i]));
            }
            int idx = Math.Abs(hash) % TilePalette.Length;
            return TilePalette[idx];
        }

        public static SolidColorBrush HexToBrush(string hex)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    string h = hex.TrimStart('#');
                    if (h.Length == 6)
                    {
                        byte r = Convert.ToByte(h.Substring(0, 2), 16);
                        byte g = Convert.ToByte(h.Substring(2, 2), 16);
                        byte b = Convert.ToByte(h.Substring(4, 2), 16);
                        return new SolidColorBrush(Color.FromArgb(255, r, g, b));
                    }
                    if (h.Length == 8)
                    {
                        byte a = Convert.ToByte(h.Substring(0, 2), 16);
                        byte r = Convert.ToByte(h.Substring(2, 2), 16);
                        byte g = Convert.ToByte(h.Substring(4, 2), 16);
                        byte b = Convert.ToByte(h.Substring(6, 2), 16);
                        return new SolidColorBrush(Color.FromArgb(a, r, g, b));
                    }
                }
            }
            catch
            {
                // Fallback below
            }
            return new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
        }

        public static string FormatRelativeTimePtBr(DateTimeOffset timestampUtc)
        {
            return Services.LocalizationService.Instance.FormatRelativeTime(timestampUtc);
        }

        public static string FormatBytes(ulong bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return $"{kb:F1} KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return $"{mb:F1} MB";
            double gb = mb / 1024.0;
            return $"{gb:F2} GB";
        }

        private static bool IsIpAddressLike(string text)
        {
            string hostPart = text.Split('/')[0].Split(':')[0];
            string[] parts = hostPart.Split('.');
            if (parts.Length != 4) return false;
            foreach (string p in parts)
            {
                if (!byte.TryParse(p, out _)) return false;
            }
            return true;
        }
    }
}

