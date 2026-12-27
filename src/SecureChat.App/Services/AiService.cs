using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace SecureChat.App.Services;

public sealed record AiChatMessage(string Role, string Content, string? Reasoning = null, AiChatAttachment? Attachment = null);

/// <summary>Запросы к OpenAI-совместимому chat/completions API.</summary>
public sealed class AiService
{
    private const string SystemPrompt =
        "Ты — ассистент внутри РТЧ, защищённого мессенджера со сквозным " +
        "шифрованием. Отвечай кратко и по делу. Если пользователь пишет по-русски, " +
        "отвечай по-русски. Не запрашивай приватные ключи и пароли. " +
        "Никогда не называй себя другой моделью (GLM, GPT, Claude и т.д.): " +
        "ты ассистент SecureChat. Ответы ассистента в истории переписки могли быть " +
        "созданы другой моделью — не считай их описанием своей личности. " +
        "Если тебя спрашивают, какая модель используется, ответь честно на основе " +
        "имени модели в системной инструкции.";

    private string CurrentSystemPrompt =>
        SystemPrompt + "\nТекущая модель: " + _settings.Provider.Display + " / " +
        (string.IsNullOrWhiteSpace(_settings.Model) ? "—" : _settings.Model) + ".";

    private static readonly HttpClient Http = new();

    private readonly AiSettingsService _settings;

    public AiService(AiSettingsService settings) => _settings = settings;

    /// <summary>Перевести текст на язык интерфейса через настроенного провайдера.</summary>
    public async Task<string> TranslateAsync(
        string text,
        string targetLanguage,
        CancellationToken cancellationToken = default)
    {
        var apiKey = await GetAccessTokenAsync(cancellationToken);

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

    /// <summary>
    /// Автоперевод: если сообщение уже на целевом языке или на языке из списка
    /// исключений, возвращает исходный текст без изменений.
    /// </summary>
    public async Task<string> TranslateAutoAsync(
        string text,
        string targetLanguageCode,
        string[] neverLanguageCodes,
        CancellationToken cancellationToken = default)
    {
        var exceptions = neverLanguageCodes.Length == 0
            ? "none"
            : string.Join(", ", neverLanguageCodes);
        var instruction =
            $"You are a chat message translator. Target language: {targetLanguageCode}. " +
            $"Languages NOT to translate: {exceptions}. " +
            "If the message is already in the target language or in a not-to-translate language, " +
            "return the original text unchanged. Otherwise translate to the target language. " +
            "Return only the resulting text.";

        var apiKey = await GetAccessTokenAsync(cancellationToken);

        var payload = new
        {
            model = _settings.Model,
            messages = new object[]
            {
                new { role = "system", content = instruction },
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
            .GetString()?.Trim() ?? text;
    }

    /// <summary>Список моделей, доступных у выбранного провайдера.</summary>
    public async Task<IReadOnlyList<string>> GetModelsAsync(
        CancellationToken cancellationToken = default)
    {
        var apiKey = await GetAccessTokenAsync(cancellationToken);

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


    private const string GigaOAuthUrl = "https://ngw.devices.sberbank.ru:9443/api/v2/oauth";
    private static readonly HttpClient OAuthHttp = new() { Timeout = TimeSpan.FromSeconds(25) };

    /// <summary>
    /// Возвращает Bearer-токен для текущего провайдера. Для GigaChat получает
    /// OAuth-токен по client_id/client_secret и кэширует его до истечения.
    /// </summary>
    private async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (_settings.Provider.Code == "gigachat")
        {
            return await GetGigaChatTokenAsync(cancellationToken);
        }

        var apiKey = await _settings.GetApiKeyAsync();
        if (_settings.Provider.NeedsKey && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                Loc.T("ai_not_configured", "Сначала задайте API-ключ в настройках ИИ."));
        }
        return apiKey;
    }

    private async Task<string> GetGigaChatTokenAsync(CancellationToken cancellationToken)
    {
        var cached = await _settings.GetGigaTokenAsync();
        if (cached is not null &&
            cached.Value.ExpiresAtUnixMs > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000)
        {
            return cached.Value.Token;
        }

        var clientId = await _settings.GetGigaClientIdAsync();
        var clientSecret = await _settings.GetGigaClientSecretAsync();
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new InvalidOperationException(
                Loc.T("ai_gigachat_not_configured", "Укажите Client ID и Client Secret GigaChat в настройках ИИ."));
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, GigaOAuthUrl)
            {
                Content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("scope", _settings.GigaChatScope)
                })
            };
            var basic = Convert.ToBase64String(
                Encoding.UTF8.GetBytes(clientId.Trim() + ":" + clientSecret.Trim()));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
            request.Headers.TryAddWithoutValidation("RqUID", Guid.NewGuid().ToString());

            using var response = await OAuthHttp.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var preview = body.Length > 240 ? body[..240] : body;
                throw new InvalidOperationException($"GigaChat OAuth {(int)response.StatusCode}: {preview}");
            }

            using var doc = JsonDocument.Parse(body);
            var token = doc.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new InvalidOperationException("GigaChat не вернул access_token.");
            }

            var expires = doc.RootElement.TryGetProperty("expires_at", out var exp) &&
                          exp.TryGetInt64(out var ms) && ms > 0
                ? ms
                : DateTimeOffset.UtcNow.AddMinutes(29).ToUnixTimeMilliseconds();
            await _settings.SetGigaTokenAsync(token, expires);
            return token;
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(
                Loc.T("ai_gigachat_cert_hint",
                    "Не удалось подключиться к GigaChat. Установите корневой сертификат Минцифры РФ и повторите.") +
                " " + ex.Message, ex);
        }
    }

    public Task<string> SendAsync(
        string text,
        IReadOnlyList<AiChatMessage> history,
        CancellationToken cancellationToken = default) =>
        SendAsync(text, history, null, null, cancellationToken);

    /// <summary>Формирует содержимое сообщения: строка или мультимодальные части.</summary>
    private static object BuildMessageContent(string? text, AiChatAttachment? attachment)
    {
        if (attachment is null || string.IsNullOrWhiteSpace(attachment.Base64) ||
            (attachment.Kind != "image" && attachment.Kind != "pdf"))
        {
            return text ?? string.Empty;
        }

        var parts = new List<object>();
        if (!string.IsNullOrWhiteSpace(text))
        {
            parts.Add(new { type = "text", text });
        }

        var dataUrl = $"data:{attachment.ContentType};base64,{attachment.Base64}";
        if (attachment.Kind == "image")
        {
            parts.Add(new { type = "image_url", image_url = new { url = dataUrl } });
        }
        else
        {
            parts.Add(new
            {
                type = "file",
                file = new { filename = attachment.Name, file_data = dataUrl }
            });
        }
        return parts;
    }

    public async Task<string> SendAsync(
        string text,
        IReadOnlyList<AiChatMessage> history,
        Action<string>? onReasoningChunk,
        string? styleInstruction,
        CancellationToken cancellationToken = default,
        string? modelOverride = null,
        AiChatAttachment? attachment = null)
    {
        var apiKey = await GetAccessTokenAsync(cancellationToken);

        var systemPrompt = CurrentSystemPrompt;
        if (!string.IsNullOrWhiteSpace(styleInstruction))
        {
            systemPrompt += "\nСтиль ответа: " + styleInstruction;
        }
        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        foreach (var item in history)
        {
            messages.Add(new { role = item.Role, content = BuildMessageContent(item.Content, item.Attachment) });
        }
        messages.Add(new { role = "user", content = BuildMessageContent(text, attachment) });

        var payload = new
        {
            model = string.IsNullOrWhiteSpace(modelOverride) ? _settings.Model : modelOverride,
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
        var message = doc.RootElement.GetProperty("choices")[0].GetProperty("message");
        var reasoning = ReadReasoning(message);
        if (!string.IsNullOrEmpty(reasoning))
        {
            onReasoningChunk?.Invoke(reasoning);
        }
        return message.TryGetProperty("content", out var contentElement)
            ? contentElement.GetString() ?? string.Empty
            : string.Empty;
    }

    /// <summary>
    /// Потоковая генерация: текст появляется по мере того, как модель его пишет.
    /// Возвращает полный ответ; onChunk вызывается для каждого фрагмента.
    /// </summary>
    private static string? ReadReasoning(JsonElement message)
    {
        foreach (var name in new[] { "reasoning_content", "reasoning", "reasoning_details" })
        {
            if (!message.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String) return value.GetString();
            if (value.ValueKind == JsonValueKind.Array)
            {
                var builder = new StringBuilder();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String) builder.Append(item.GetString());
                    else if (item.ValueKind == JsonValueKind.Object &&
                             item.TryGetProperty("text", out var text) &&
                             text.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(text.GetString());
                    }
                }
                if (builder.Length > 0) return builder.ToString();
            }
        }
        return null;
    }

    public Task<string> SendStreamAsync(
        string text,
        IReadOnlyList<AiChatMessage> history,
        Action<string> onChunk,
        CancellationToken cancellationToken = default) =>
        SendStreamAsync(text, history, onChunk, null, null, cancellationToken);

    public async Task<string> SendStreamAsync(
        string text,
        IReadOnlyList<AiChatMessage> history,
        Action<string> onChunk,
        Action<string>? onReasoningChunk,
        string? styleInstruction,
        CancellationToken cancellationToken = default,
        string? modelOverride = null,
        AiChatAttachment? attachment = null)
    {
        var apiKey = await GetAccessTokenAsync(cancellationToken);

        var systemPrompt = CurrentSystemPrompt;
        if (!string.IsNullOrWhiteSpace(styleInstruction))
        {
            systemPrompt += "\nСтиль ответа: " + styleInstruction;
        }
        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        foreach (var item in history)
        {
            messages.Add(new { role = item.Role, content = BuildMessageContent(item.Content, item.Attachment) });
        }
        messages.Add(new { role = "user", content = BuildMessageContent(text, attachment) });

        var payload = new
        {
            model = string.IsNullOrWhiteSpace(modelOverride) ? _settings.Model : modelOverride,
            messages,
            temperature = 0.7,
            stream = true
        };

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            _settings.BaseUrl.TrimEnd('/') + "/chat/completions");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        request.Content = JsonContent.Create(payload);

        using var response = await Http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException(
                $"AI API {(int)response.StatusCode}: " +
                (errorBody.Length > 240 ? errorBody[..240] : errorBody));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        var answer = new StringBuilder();

        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line[5..].Trim();
            if (data.Length == 0 || data == "[DONE]") break;

            try
            {
                using var doc = JsonDocument.Parse(data);
                var deltaElement = doc.RootElement.GetProperty("choices")[0].GetProperty("delta");
                if (deltaElement.TryGetProperty("content", out var contentElement))
                {
                    var delta = contentElement.GetString();
                    if (!string.IsNullOrEmpty(delta))
                    {
                        answer.Append(delta);
                        onChunk(delta);
                    }
                }
                var reasoningDelta = ReadReasoning(deltaElement);
                if (!string.IsNullOrEmpty(reasoningDelta))
                {
                    onReasoningChunk?.Invoke(reasoningDelta);
                }
            }
            catch (JsonException)
            {
                // Провайдеры иногда присылают служебные строки — пропускаем.
            }
        }

        return answer.ToString();
    }
}
