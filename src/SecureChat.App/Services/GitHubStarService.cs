using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SecureChat.App.Services;

/// <summary>Честное число звёзд репозитория из публичного GitHub API (без данных пользователей).</summary>
public sealed record GitHubStarInfo(long Stars, string? Description);

public sealed partial class GitHubStarService
{
    private readonly string _repository;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private GitHubStarInfo? _cached;
    private DateTimeOffset _cachedAt;

    public string Repository => _repository;
    public string RepoUrl => $"https://github.com/{_repository}";
    public string ReleasesUrl => RepoUrl + "/releases/latest";
    public string DocsUrl => RepoUrl + "#документация";
    public string ApiUrl => $"https://api.github.com/repos/{_repository}";

    public GitHubStarService(string repository = "MrGitSecretHub/SecureChatApp")
    {
        _repository = repository;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SecureChat/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <summary>Возвращает кэш не старше часа; при ошибке сети — последний известный результат.</summary>
    public async Task<GitHubStarInfo?> GetAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!force && _cached is not null &&
            DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromHours(1))
        {
            return _cached;
        }

        var fromApi = await FetchFromApiAsync(cancellationToken);
        if (fromApi is not null)
        {
            _cached = fromApi;
            _cachedAt = DateTimeOffset.UtcNow;
            return _cached;
        }

        var fromPage = await FetchFromPageAsync(cancellationToken);
        if (fromPage is null)
        {
            return _cached;
        }

        _cached = new GitHubStarInfo(fromPage.Value, _cached?.Description);
        _cachedAt = DateTimeOffset.UtcNow;
        return _cached;
    }

    private async Task<GitHubStarInfo?> FetchFromApiAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(ApiUrl, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!doc.RootElement.TryGetProperty("stargazers_count", out var count) ||
                !count.TryGetInt64(out var stars) || stars < 0)
            {
                return null;
            }

            string? description = doc.RootElement.TryGetProperty("description", out var desc)
                ? desc.GetString()
                : null;
            return new GitHubStarInfo(stars, description);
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
            using var request = new HttpRequestMessage(HttpMethod.Get, RepoUrl);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0");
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
