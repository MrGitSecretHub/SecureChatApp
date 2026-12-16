using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SecureChat.App.Services;

/// <summary>
/// Генерирует превью ссылок (Open Graph) на стороне клиента.
/// Сервер SecureChat не участвует — владелец сайта увидит IP устройства,
/// которое открыло чат. По умолчанию функция включена, тумблер — в настройках.
/// </summary>
public sealed class LinkPreviewService
{
    // <meta ...>: ключ og:/twitter: в любом порядке атрибутов.
    private static readonly Regex MetaTag =
        new(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PropertyAttr =
        new(@"(?:property|name)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ContentAttr =
        new(@"content\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TitleRegex =
        new(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex YouTubeId =
        new(@"(?:youtube\.com/watch\?(?:[^#\s]*&)?v=|youtu\.be/|youtube\.com/shorts/|youtube\.com/embed/)([A-Za-z0-9_-]{6,12})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const int MaxReadBytes = 256 * 1024;
    private readonly HttpClient _http = CreateClient();
    private readonly Dictionary<string, LinkPreview?> _cache = new(StringComparer.OrdinalIgnoreCase);

    // Запросы сериализуются: словарь-кэш не потокобезопасен, и одновременных
    // обращений к сайтам лучше не создавать.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LinkPreviewService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (compatible; SecureChat/1.0; +https://secure.chat/bot)");
    }

    /// <summary>
    /// Клиент для превью не ходит на localhost/приватные IP и не следует
    /// редиректам автоматически — это закрывает SSRF через ссылки в сообщениях.
    /// </summary>
    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = ConnectPublicAsync
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
    }

    private static async ValueTask<Stream> ConnectPublicAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(
            context.DnsEndPoint.Host,
            cancellationToken);
        foreach (var address in addresses)
        {
            if (!IsPublicAddress(address))
            {
                continue;
            }

            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
            }
        }

        throw new HttpRequestException("Запрос к локальному или приватному адресу заблокирован.");
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] == 0 || bytes[0] == 10 || bytes[0] == 127 || bytes[0] >= 224)
            {
                return false;
            }

            if (bytes[0] == 169 && bytes[1] == 254)
            {
                return false;
            }

            if (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            {
                return false;
            }

            if (bytes[0] == 192 && bytes[1] == 168)
            {
                return false;
            }

            if (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
            {
                return false;
            }

            if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0)
            {
                return false;
            }

            if (bytes[0] == 198 && bytes[1] is 18 or 19)
            {
                return false;
            }

            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback))
            {
                return false;
            }

            var bytes = address.GetAddressBytes();
            if ((bytes[0] & 0xfe) == 0xfc)
            {
                return false; // fc00::/7 — unique local
            }

            if (bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80)
            {
                return false; // fe80::/10 — link-local
            }

            return bytes[0] != 0xff; // multicast
        }

        return false;
    }

    private static bool IsPublicHttpUri(Uri? uri)
    {
        if (uri is null ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        if (uri.IsLoopback ||
            string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !IPAddress.TryParse(uri.DnsSafeHost, out var ip) || IsPublicAddress(ip);
    }

    /// <summary>Возвращает кэшированное превью или загружает его с сайта.</summary>
    public async Task<LinkPreview?> GetPreviewAsync(string url, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(url, out var cached))
            {
                return cached;
            }

            return _cache[url] = await FetchPreviewAsync(url, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<LinkPreview?> FetchPreviewAsync(string url, CancellationToken ct)
    {
        LinkPreview? result = null;
        try
        {
            // YouTube и похожие сайты не отдают og-теги ботам, но у них есть
            // открытая oEmbed-выдача: заголовок, канал и обложка.
            var youTube = YouTubeId.Match(url);
            if (youTube.Success)
            {
                result = await FetchYouTubePreviewAsync(url, youTube.Groups[1].Value, ct);
            }

            result ??= await FetchHtmlPreviewAsync(url, ct);
        }
        catch
        {
            // Сайт недоступен или некорректен — превью просто не будет.
        }

        return result;
    }

    private async Task<LinkPreview?> FetchHtmlPreviewAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var currentUri) ||
            !IsPublicHttpUri(currentUri))
        {
            CrashLog.Security("link_preview", "unsafe_url_blocked");
            return null;
        }

        for (var redirects = 0; redirects <= 3; redirects++)
        {
            using var response = await _http.GetAsync(
                currentUri,
                HttpCompletionOption.ResponseHeadersRead,
                ct);

            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                if (redirects == 3 || location is null)
                {
                    return null;
                }

                var next = location.IsAbsoluteUri
                    ? location
                    : new Uri(currentUri, location);
                if (!IsPublicHttpUri(next))
                {
                    CrashLog.Security("link_preview", "unsafe_redirect_blocked");
                    return null;
                }

                currentUri = next;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (!contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            using var stream = await response.Content.ReadAsStreamAsync(ct);
            var html = await ReadHeadAsync(stream, ct);
            var meta = ParseMetaTags(html);

            var title = meta.GetValueOrDefault("title");
            if (string.IsNullOrWhiteSpace(title))
            {
                var m = TitleRegex.Match(html);
                title = m.Success ? m.Groups[1].Value.Trim() : null;
            }

            var description = meta.GetValueOrDefault("description");
            var siteName = meta.GetValueOrDefault("site_name");
            if (!string.IsNullOrWhiteSpace(siteName) && string.IsNullOrWhiteSpace(title))
            {
                title = siteName;
            }

            var imageUrl = ResolveImageUrl(currentUri.ToString(), meta.GetValueOrDefault("image"));

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(description) &&
                imageUrl is null)
            {
                return null;
            }

            return new LinkPreview
            {
                Url = url,
                Title = title?.Trim(),
                Description = description?.Trim(),
                ImageUrl = imageUrl,
                Domain = currentUri.Host,
            };
        }

        return null;
    }

    private async Task<LinkPreview?> FetchYouTubePreviewAsync(string pageUrl, string videoId, CancellationToken ct)
    {
        try
        {
            var watch = Uri.EscapeDataString($"https://www.youtube.com/watch?v={videoId}");
            using var response = await _http.GetAsync(
                $"https://www.youtube.com/oembed?url={watch}&format=json", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = json.RootElement;
            var title = root.TryGetProperty("title", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var channel = root.TryGetProperty("author_name", out var a) ? a.GetString() : null;
            var image = root.TryGetProperty("thumbnail_url", out var th) &&
                        Uri.TryCreate(th.GetString(), UriKind.Absolute, out _)
                ? th.GetString()
                : $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg";

            return new LinkPreview
            {
                Url = pageUrl,
                Title = title.Trim(),
                Description = string.IsNullOrWhiteSpace(channel) ? null : $"Канал: {channel}",
                ImageUrl = image,
                Domain = new Uri(pageUrl).Host,
            };
        }
        catch
        {
            // oEmbed недоступен — попробуем обычный разбор страницы.
            return null;
        }
    }

    /// <summary>Читает ответ до </head> или до лимита: крупные SPA-страницы
    /// одним куском не прочитать, а мета-теги живут в голове.</summary>
    private static async Task<string> ReadHeadAsync(Stream stream, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new byte[16 * 1024];
        while (sb.Length < MaxReadBytes)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
            {
                break;
            }

            sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
            if (sb.ToString().IndexOf("</head>", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                break;
            }
        }

        return sb.ToString();
    }

    /// <summary>og:* и twitter:* собираются в один словарь по коротким именам
    /// (title, description, image, site_name); первая встреча важнее повторов.</summary>
    private static Dictionary<string, string> ParseMetaTags(string html)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in MetaTag.Matches(html))
        {
            var key = PropertyAttr.Match(tag.Value);
            if (!key.Success)
            {
                continue;
            }

            var name = key.Groups[1].Value;
            if (name.StartsWith("og:", StringComparison.OrdinalIgnoreCase))
            {
                name = name[3..];
            }
            else if (name.StartsWith("twitter:", StringComparison.OrdinalIgnoreCase))
            {
                name = name["twitter:".Length..];
            }
            else
            {
                continue;
            }

            // og: обычно стоит раньше twitter:, первая встреча важна: не перезаписываем.
            var content = ContentAttr.Match(tag.Value);
            if (content.Success && !values.ContainsKey(name))
            {
                values[name] = content.Groups[1].Value;
            }
        }

        return values;
    }

    private static string? ResolveImageUrl(string pageUrl, string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            return null;
        }

        if (Uri.TryCreate(imageUrl, UriKind.Absolute, out var absolute))
        {
            return IsPublicHttpUri(absolute) ? absolute.ToString() : null;
        }

        if (imageUrl.StartsWith("//", StringComparison.Ordinal))
        {
            var pageUri = new Uri(pageUrl);
            var resolved = new Uri($"{pageUri.Scheme}:{imageUrl}");
            return IsPublicHttpUri(resolved) ? resolved.ToString() : null;
        }

        try
        {
            var baseUri = new Uri(pageUrl);
            if (Uri.TryCreate(baseUri, imageUrl, out var resolved) &&
                IsPublicHttpUri(resolved))
            {
                return resolved.ToString();
            }
        }
        catch
        {
            // Игнорируем некорректную ссылку на изображение.
        }

        return null;
    }
}
