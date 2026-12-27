using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SecureChat.App.Services;

public sealed record WebSearchResult(string Title, string Url, string Snippet);

public sealed record AiArticle(string Title, string Text, string Url);

/// <summary>
/// Поиск для ИИ-ассистента в российском сегменте: сначала Яндекс,
/// при недоступности/отсутствии результатов — Википедия (ru.wikipedia.org).
/// Сервер не участвует, запрос уходит напрямую с устройства.
/// </summary>
public sealed class WebSearchService
{
    private static readonly HttpClient Http = CreateClient();
    private readonly SearchSettingsService? _searchSettings;

    public WebSearchService(SearchSettingsService? searchSettings = null) =>
        _searchSettings = searchSettings;

    private static readonly Regex YandexLinkRegex = new(
        "<a[^>]+href=\"(?<href>https?://[^\"]+)\"[^>]*>(?<title>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex TagRegex = new(
        "<[^>]+>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/122.0 Safari/537.36 RTCH/3.20.3");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9,en;q=0.5");
        return client;
    }

    public async Task<IReadOnlyList<WebSearchResult>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<WebSearchResult>();
        }

        if (_searchSettings is not null)
        {
            var creds = await _searchSettings.GetYandexCredentialsAsync();
            if (creds is not null)
            {
                var api = await SearchYandexApiAsync(query.Trim(), creds.Value, cancellationToken);
                if (api.Count > 0)
                {
                    return api;
                }
            }
        }

        var yandex = await SearchYandexAsync(query.Trim(), cancellationToken);
        if (yandex.Count > 0)
        {
            return yandex;
        }

        return await SearchWikipediaRuAsync(query.Trim(), cancellationToken);
    }


    private static async Task<IReadOnlyList<WebSearchResult>> SearchYandexApiAsync(
        string query,
        (string Login, string Key, string Endpoint) creds,
        CancellationToken cancellationToken)
    {
        try
        {
            var separator = creds.Endpoint.Contains('?') ? '&' : '?';
            var url = creds.Endpoint + separator +
                      "user=" + Uri.EscapeDataString(creds.Login) +
                      "&key=" + Uri.EscapeDataString(creds.Key) +
                      "&query=" + Uri.EscapeDataString(query) +
                      "&l10n=ru&lr=213&maxpassages=2";
            var xml = await Http.GetStringAsync(url, cancellationToken);
            var doc = XDocument.Parse(xml);
            var results = new List<WebSearchResult>();
            foreach (var element in doc.Descendants())
            {
                if (element.Name.LocalName != "doc") continue;
                var title = Clean(TextOf(element, "title"));
                var link = TextOf(element, "url") ?? string.Empty;
                var snippet = Clean(TextOf(element, "snippet") ?? TextOf(element, "passage"));
                if (string.IsNullOrWhiteSpace(title) ||
                    !Uri.TryCreate(link, UriKind.Absolute, out var uri)) continue;
                results.Add(new WebSearchResult(title, uri.AbsoluteUri, snippet));
                if (results.Count >= 5) break;
            }
            return results;
        }
        catch
        {
            return Array.Empty<WebSearchResult>();
        }
    }

    private static string? TextOf(XElement element, string localName) =>
        element.Elements().FirstOrDefault(item => item.Name.LocalName == localName)?.Value;

    private static async Task<IReadOnlyList<WebSearchResult>> SearchYandexAsync(
        string query,
        CancellationToken cancellationToken)
    {
        try
        {
            var url = "https://yandex.ru/search/?text=" + Uri.EscapeDataString(query) + "&lr=213";
            var html = await Http.GetStringAsync(url, cancellationToken);
            var results = new List<WebSearchResult>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match match in YandexLinkRegex.Matches(html))
            {
                var href = WebUtility.HtmlDecode(match.Groups["href"].Value);
                if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) ||
                    (uri.Host.EndsWith("yandex.ru", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.EndsWith("yandex.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.EndsWith("yastatic.net", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var title = Clean(match.Groups["title"].Value);
                if (string.IsNullOrWhiteSpace(title) || !seen.Add(uri.AbsoluteUri))
                {
                    continue;
                }

                results.Add(new WebSearchResult(title, uri.AbsoluteUri, "Яндекс: " + uri.Host));
                if (results.Count >= 5) break;
            }

            return results;
        }
        catch
        {
            return Array.Empty<WebSearchResult>();
        }
    }

    private static async Task<IReadOnlyList<WebSearchResult>> SearchWikipediaRuAsync(
        string query,
        CancellationToken cancellationToken)
    {
        try
        {
            var url = "https://ru.wikipedia.org/w/api.php?action=query&generator=search" +
                      "&gsrsearch=" + Uri.EscapeDataString(query) +
                      "&gsrlimit=5&prop=extracts&exintro=1&explaintext=1&exsentences=2" +
                      "&format=json&utf8=1";
            var json = await Http.GetStringAsync(url, cancellationToken);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var q) ||
                !q.TryGetProperty("pages", out var pages) ||
                pages.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<WebSearchResult>();
            }

            var list = new List<(int Index, WebSearchResult Result)>();
            foreach (var page in pages.EnumerateObject())
            {
                var value = page.Value;
                var title = value.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(title)) continue;
                var index = value.TryGetProperty("index", out var idx) && idx.TryGetInt32(out var n) ? n : int.MaxValue;
                var extract = value.TryGetProperty("extract", out var ex) ? ex.GetString() ?? string.Empty : string.Empty;
                var snippet = Clean(extract);
                var pageUrl = "https://ru.wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_'));
                list.Add((index, new WebSearchResult(Clean(title), pageUrl, snippet)));
            }

            return list.OrderBy(item => item.Index).Select(item => item.Result).Take(5).ToList();
        }
        catch
        {
            return Array.Empty<WebSearchResult>();
        }
    }

    private static string Clean(string value)
    {
        var decoded = WebUtility.HtmlDecode(value ?? string.Empty);
        decoded = TagRegex.Replace(decoded, string.Empty);
        decoded = decoded.Replace("\r", " ").Replace("\n", " ").Trim();
        return decoded.Length > 320 ? decoded[..320] + "." : decoded;
    }

    /// <summary>Загружает текст статьи по ссылке и очищает HTML для передачи модели.</summary>
    public async Task<AiArticle?> FetchArticleAsync(
        string url,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        try
        {
            using var response = await Http.GetAsync(uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            if (html.Length > 4 * 1024 * 1024) html = html[..(4 * 1024 * 1024)];

            var titleMatch = Regex.Match(html, @"<title[^>]*>(?<title>.*?)</title>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var title = CleanArticle(titleMatch.Success ? titleMatch.Groups["title"].Value : uri.Host);
            if (title.Length > 160) title = title[..160] + "…";

            var text = Regex.Replace(html, @"<(script|style|noscript|svg)[^>]*>[\s\S]*?</\1>",
                " ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<br\s*/?>|</(p|div|h[1-6]|li|tr|section|article|blockquote)>",
                "\n", RegexOptions.IgnoreCase);
            text = CleanArticle(text);
            if (text.Length > 24_000) text = text[..24_000] + "…";
            return string.IsNullOrWhiteSpace(text) ? null : new AiArticle(title, text, uri.ToString());
        }
        catch
        {
            return null;
        }
    }

    private static string CleanArticle(string value)
    {
        var decoded = WebUtility.HtmlDecode(value);
        decoded = Regex.Replace(decoded, @"<[^>]+>", " ");
        var lines = decoded.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(line => Regex.Replace(line, "[ \t\u00A0]+", " ").Trim())
            .Where(line => line.Length > 0);
        return string.Join("\n", lines);
    }
}
