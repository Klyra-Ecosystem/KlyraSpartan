using System;
using System.Net;
using Windows.Data.Json;

namespace Klyra_Remastered.Services
{
    public enum ReadingViewThemeKind
    {
        Light = 0,
        Paper = 1,
        Dark = 2
    }

    public static class ReadingViewHelper
    {
        public static string GetArticleExtractionScript()
        {
            string fallbackMsg = WebUtility.HtmlEncode(L.T("Rv_ExtractError")).Replace("'", "&#39;");
            return @"
(function() {
    try {
        var title = document.title || '';
        var h1 = document.querySelector('article h1, main h1, h1');
        if (h1 && h1.innerText && h1.innerText.trim().length > 4) {
            title = h1.innerText.trim();
        }
        var bylineEl = document.querySelector('[rel=""author""], .author, .byline, [itemprop=""author""]');
        var author = bylineEl ? bylineEl.innerText.trim() : '';

        var root = document.querySelector('article') || document.querySelector('main') || document.querySelector('[role=""main""]') || document.body;
        var clone = root.cloneNode(true);
        var removeSelectors = 'script, style, noscript, nav, header, footer, aside, iframe, form, button, svg, .ad, .ads, .sidebar, .comments, .social, [role=""navigation""], [role=""banner""]';
        var junk = clone.querySelectorAll(removeSelectors);
        for (var i = 0; i < junk.length; i++) {
            if (junk[i].parentNode) junk[i].parentNode.removeChild(junk[i]);
        }

        var blocks = clone.querySelectorAll('p, h2, h3, h4, blockquote, ul, ol, pre, figure');
        var htmlParts = [];
        for (var j = 0; j < blocks.length; j++) {
            var el = blocks[j];
            var tag = el.tagName.toLowerCase();
            var txt = (el.innerText || '').trim();
            if (tag === 'p' && txt.length < 25) continue;
            if (txt.length === 0 && !el.querySelector('img')) continue;
            htmlParts.push('<' + tag + '>' + el.innerHTML + '</' + tag + '>');
        }

        var bodyHtml = htmlParts.length > 0 ? htmlParts.join('\n') : '<p>' + (document.body ? document.body.innerText.substring(0, 15000).replace(/\n\n+/g, '</p><p>') : '') + '</p>';
        return JSON.stringify({
            title: title,
            author: author,
            domain: location.hostname || '',
            url: location.href || '',
            content: bodyHtml
        });
    } catch (e) {
        return JSON.stringify({ title: document.title || '', author: '', domain: location.hostname || '', url: location.href || '', content: '<p>" + fallbackMsg + @"</p>' });
    }
})();";
        }

        public static string BuildReadingViewHtml(string rawScriptResultJson, ReadingViewThemeKind styleKind, int fontSizePx)
        {
            string title = L.T("Rv_TitleFallback");
            string author = string.Empty;
            string domain = string.Empty;
            string content = string.Empty;

            try
            {
                // ExecuteScriptAsync returns a JSON-encoded string literal
                string unwrapped = rawScriptResultJson;
                if (!string.IsNullOrEmpty(unwrapped) && unwrapped.StartsWith("\""))
                {
                    if (JsonValue.TryParse(unwrapped, out JsonValue strVal) && strVal.ValueType == JsonValueType.String)
                    {
                        unwrapped = strVal.GetString();
                    }
                }
                if (!string.IsNullOrEmpty(unwrapped) && JsonObject.TryParse(unwrapped, out JsonObject obj))
                {
                    if (obj.TryGetValue("title", out var t) && t.ValueType == JsonValueType.String) title = t.GetString();
                    if (obj.TryGetValue("author", out var a) && a.ValueType == JsonValueType.String) author = a.GetString();
                    if (obj.TryGetValue("domain", out var d) && d.ValueType == JsonValueType.String) domain = d.GetString();
                    if (obj.TryGetValue("content", out var c) && c.ValueType == JsonValueType.String) content = c.GetString();
                }
            }
            catch
            {
                content = "<p>" + WebUtility.HtmlEncode(L.T("Rv_RenderError")) + "</p>";
            }

            // Colors directly modeled after EdgeLegacyFiles\Assets\ReadingView\css\StyleLight.css, StylePaper.css, StyleDark.css
            string bg = "#FFFFFF";
            string fg = "#333333";
            string sub = "#666666";
            string link = "#114DA4";
            string hr = "#E0E0E0";

            if (styleKind == ReadingViewThemeKind.Paper)
            {
                bg = "#F9F5E8";
                fg = "#333333";
                sub = "#666666";
                link = "#114DA4";
                hr = "#E2DCC8";
            }
            else if (styleKind == ReadingViewThemeKind.Dark)
            {
                bg = "#121212";
                fg = "#EDEDED";
                sub = "#A6A6A6";
                link = "#54B2FF";
                hr = "#333333";
            }

            string authorMeta = string.IsNullOrWhiteSpace(author)
                ? WebUtility.HtmlEncode(domain)
                : $"{WebUtility.HtmlEncode(domain)}  •  {WebUtility.HtmlEncode(author)}";

            string htmlLang = WebUtility.HtmlEncode(LocalizationService.Instance.CurrentLanguage ?? "en-US");
            return $@"<!DOCTYPE html>
<html lang=""{htmlLang}"">
<head>
<meta charset=""utf-8"" />
<title>{WebUtility.HtmlEncode(title)}</title>
<style>
    html, body {{
        margin: 0;
        padding: 0;
        background: {bg};
        color: {fg};
        font-family: Georgia, 'Segoe UI', serif;
        font-size: {fontSizePx}px;
        line-height: 1.68;
        transition: background 0.2s ease, color 0.2s ease;
    }}
    .rv-container {{
        max-width: 680px;
        margin: 0 auto;
        padding: 48px 28px 96px 28px;
    }}
    .rv-meta {{
        font-family: 'Segoe UI', sans-serif;
        font-size: 13px;
        color: {sub};
        text-transform: uppercase;
        letter-spacing: 0.04em;
        margin-bottom: 10px;
    }}
    h1.rv-title {{
        font-family: 'Segoe UI Semilight', 'Segoe UI', sans-serif;
        font-weight: 300;
        font-size: 2.0em;
        line-height: 1.25;
        margin: 0 0 22px 0;
        color: {fg};
    }}
    hr.rv-divider {{
        border: 0;
        border-top: 1px solid {hr};
        margin: 0 0 28px 0;
    }}
    .contentBody p {{
        margin: 0 0 1.2em 0;
    }}
    .contentBody h2, .contentBody h3, .contentBody h4 {{
        font-family: 'Segoe UI Semibold', 'Segoe UI', sans-serif;
        margin: 1.6em 0 0.6em 0;
        line-height: 1.3;
    }}
    .contentBody a {{
        color: {link};
        text-decoration: none;
    }}
    .contentBody a:hover {{
        text-decoration: underline;
    }}
    .contentBody img {{
        max-width: 100%;
        height: auto;
        display: block;
        margin: 20px auto;
    }}
    .contentBody blockquote {{
        border-left: 3px solid #0078D7;
        margin: 1.2em 0;
        padding-left: 16px;
        color: {sub};
        font-style: italic;
    }}
</style>
</head>
<body>
    <div class=""rv-container"">
        <div class=""rv-meta"" id=""author"">{authorMeta}</div>
        <h1 class=""rv-title"">{WebUtility.HtmlEncode(title)}</h1>
        <hr class=""rv-divider"" />
        <div class=""contentBody"">
            {content}
        </div>
    </div>
</body>
</html>";
        }
    }
}

