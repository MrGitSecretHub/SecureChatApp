using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SecureChat.Server.Services;

/// <summary>
/// Кэширует публичное число звёзд репозитория из GitHub (без данных пользователей).
/// Один запрос в час с сервера, чтобы не упираться в лимит unauthenticated GitHub API.
/// При исчерпании лимита API число берётся со страницы репозитория.
/// </summary>
public sealed partial class GitHubStarProxy
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly string _repository;
    private readonly object _gate = new();
    private long? _cachedStars;
    private DateTimeOffset _cachedAt;

    public GitHubStarProxy(string repository)
    {
        _repository = repository;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SecureChat/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public string Repository => _repository;

    public async Task<long?> GetStarsAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!force && _cachedStars is not null &&
                DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromHours(1))
            {
                return _cachedStars;
            }
        }

        var stars = await FetchFromApiAsync(cancellationToken)
                    ?? await FetchFromPageAsync(cancellationToken);
        if (stars is null)
        {
            lock (_gate) return _cachedStars;
        }

        lock (_gate)
        {
            _cachedStars = stars;
            _cachedAt = DateTimeOffset.UtcNow;
        }
        return stars;
    }

    private async Task<long?> FetchFromApiAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(
                $"https://api.github.com/repos/{_repository}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return doc.RootElement.TryGetProperty("stargazers_count", out var count) &&
                   count.TryGetInt64(out var stars) && stars >= 0
                ? stars
                : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<long?> FetchFromPageAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{_repository}");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0");
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            var match = StargazerCountRegex().Match(html);
            if (!match.Success)
            {
                match = StarsStrongRegex().Match(html);
            }
            if (!match.Success)
            {
                return null;
            }

            var digits = match.Groups[1].Value.Replace(",", string.Empty).Replace(".", string.Empty);
            return long.TryParse(digits, out var stars) && stars >= 0 ? stars : null;
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex("\"stargazerCount\"\\s*:\\s*(\\d+)")]
    private static partial Regex StargazerCountRegex();

    [GeneratedRegex("<strong>([\\d,]+)</strong>\\s*stars")]
    private static partial Regex StarsStrongRegex();
}
