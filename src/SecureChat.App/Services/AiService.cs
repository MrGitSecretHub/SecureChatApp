using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace SecureChat.App.Services;

public sealed record AiChatMessage(string Role, string Content);

/// <summary>Запросы к OpenAI-совместимому chat/completions API.</summary>
public sealed class AiService
{
    private const string SystemPrompt =
        "Ты — ассистент внутри SecureChat, защищённого мессенджера с сквозным " +
        "шифрованием. Отвечай кратко и по делу. Если пользователь пишет по-русски, " +
        "отвечай по-русски. Не запрашивай приватные ключи и пароли.";

    private static readonly HttpClient Http = new();

    private readonly AiSettingsService _settings;

    public AiService(AiSettingsService settings) => _settings = settings;

    /// <summary>Перевести текст на язык интерфейса через настроенного провайдера.</summary>
    public async Task<string> TranslateAsync(
        string text,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        var apiKey = await _settings.GetApiKeyAsync();
        if (_settings.Provider.NeedsKey && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                Loc.T("ai_not_configured", "Сначала задайте API-ключ в настройках ИИ."));
        }

        var payload = new
        {
            model = _settings.Model,
            messages = new object[]
            {
                new { role = "system", content = $"Translate the user's message to {targetLanguage}. Return only the translation, no explanations." },
                new { role = "user", content = text }
            },
            temperature = 0.2
        };

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            _settings.BaseUrl.TrimEnd('/') + "/chat/completions");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        request.Content = JsonContent.Create(payload);

        using var response = await Http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var preview = body.Length > 240 ? body[..240] : body;
            throw new InvalidOperationException($"API {(int)response.StatusCode}: {preview}");
        }

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString()?.Trim() ?? string.Empty;
    }

    /// <summary>Список моделей, доступных у выбранного провайдера.</summary>
    public async Task<IReadOnlyList<string>> GetModelsAsync(
        CancellationToken cancellationToken = default)
    {
        var apiKey = await _settings.GetApiKeyAsync();
        if (_settings.Provider.NeedsKey && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                Loc.T("ai_not_configured", "Сначала задайте API-ключ в настройках ИИ."));
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            _settings.BaseUrl.TrimEnd('/') + "/models");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await Http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var preview = body.Length > 240 ? body[..240] : body;
            throw new InvalidOperationException($"API {(int)response.StatusCode}: {preview}");
        }

        using var doc = JsonDocument.Parse(body);
        var result = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) &&
                    id.ValueKind == JsonValueKind.String)
                {
                    var value = id.GetString();
                    if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
                }
            }
        }
        return result;
    }

    public async Task<string> SendAsync(
        string text,
        IReadOnlyList<AiChatMessage> history,
        CancellationToken cancellationToken = default)
    {
        var apiKey = await _settings.GetApiKeyAsync();
        if (_settings.Provider.NeedsKey && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                Loc.T("ai_not_configured", "Сначала задайте API-ключ в настройках ИИ."));
        }

        var messages = new List<object> { new { role = "system", content = SystemPrompt } };
        foreach (var item in history)
        {
            messages.Add(new { role = item.Role, content = item.Content });
        }
        messages.Add(new { role = "user", content = text });

        var payload = new
        {
            model = _settings.Model,
            messages,
            temperature = 0.7
        };

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            _settings.BaseUrl.TrimEnd('/') + "/chat/completions");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        request.Content = JsonContent.Create(payload);

        using var response = await Http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var preview = body.Length > 240 ? body[..240] : body;
            throw new InvalidOperationException(
                $"AI API {(int)response.StatusCode}: {preview}");
        }

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? string.Empty;
    }
}
