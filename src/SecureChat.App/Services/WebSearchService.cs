using System.Net;
using System.Text.RegularExpressions;

namespace SecureChat.App.Services;

public sealed record WebSearchResult(string Title, string Url, string Snippet);

public sealed record AiArticle(string Title, string Text, string Url);

/// <summary>
/// Бесплатный поиск через DuckDuckGo Lite без API-ключа.
/// Результаты передаются модели как контекст — источники остаются видимыми.
/// </summary>
public sealed class WebSearchService
{
    private static readonly HttpClient Http = CreateClient();

    private static readonly Regex LinkRegex = new(
        @"class=['""]result-link['""]>(?<title>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex HrefRegex = new(
        @"href=""(?<href>[^""]+)""[^>]*class=['""]result-link['""]",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex SnippetRegex = new(
        @"class=['""]result-snippet['""]>(?<text>.*?)</td>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (compatible; SecureChatAI/1.0)");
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

        try
        {
            var url = "https://lite.duckduckgo.com/lite/?q=" + Uri.EscapeDataString(query.Trim());
            var html = await Http.GetStringAsync(url, cancellationToken);

            var hrefs = HrefRegex.Matches(html)
                .Select(match => DecodeRedirect(match.Groups["href"].Value))
                .ToList();
            var titles = LinkRegex.Matches(html)
                .Select(match => Clean(match.Groups["title"].Value))
                .ToList();
            var snippets = SnippetRegex.Matches(html)
                .Select(match => Clean(match.Groups["text"].Value))
                .ToList();

            var results = new List<WebSearchResult>();
            for (var index = 0; index < Math.Min(5, hrefs.Count); index++)
            {
                results.Add(new WebSearchResult(
                    index < titles.Count ? titles[index] : "Результат поиска",
                    hrefs[index],
                    index < snippets.Count ? snippets[index] : string.Empty));
            }
            return results;
        }
        catch
        {
            return Array.Empty<WebSearchResult>();
        }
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
            if (html.Length > 4 * 1024 * 1024)
            {
                html = html[..(4 * 1024 * 1024)];
            }

            var titleMatch = Regex.Match(
                html, @"<title[^>]*>(?<title>.*?)</title>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var title = CleanArticle(titleMatch.Success ? titleMatch.Groups["title"].Value : uri.Host);
            if (title.Length > 160) title = title[..160] + "…";

            var text = Regex.Replace(
                html,
                @"<(script|style|noscript|svg)[^>]*>[\s\S]*?</\1>",
                " ",
                RegexOptions.IgnoreCase);
            text = Regex.Replace(
                text,
                @"<br\s*/?>|</(p|div|h[1-6]|li|tr|section|article|blockquote)>",
                "\n",
                RegexOptions.IgnoreCase);
            text = CleanArticle(text);
            if (text.Length > 24_000)
            {
                text = text[..24_000] + "…";
            }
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

    private static string DecodeRedirect(string href)
    {
        var marker = "uddg=";
        var position = href.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (position < 0) return href;

        var raw = href[(position + marker.Length)..];
        var ampersand = raw.IndexOf('&');
        if (ampersand >= 0) raw = raw[..ampersand];
        try
        {
            return Uri.UnescapeDataString(raw);
        }
        catch
        {
            return href;
        }
    }

    private static string Clean(string value)
    {
        var decoded = WebUtility.HtmlDecode(value);
        decoded = Regex.Replace(decoded, "<[^>]+>", string.Empty);
        decoded = decoded.Replace("\r", " ").Replace("\n", " ").Trim();
        return decoded.Length > 320 ? decoded[..320] + "…" : decoded;
    }
}
