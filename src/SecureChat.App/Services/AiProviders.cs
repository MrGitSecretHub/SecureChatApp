namespace SecureChat.App.Services;

/// <summary>Предустановленный OpenAI-совместимый провайдер.</summary>
public sealed record AiProvider(
    string Code,
    string Display,
    string BaseUrl,
    bool NeedsKey,
    string DefaultModel);

public static class AiProviders
{
    public static readonly IReadOnlyList<AiProvider> All = new[]
    {
        new AiProvider("openai", "OpenAI", "https://api.openai.com/v1", true, "gpt-4o-mini"),
        new AiProvider("deepseek", "DeepSeek", "https://api.deepseek.com/v1", true, "deepseek-chat"),
        new AiProvider("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", true, "openai/gpt-4o-mini"),
        new AiProvider("groq", "Groq", "https://api.groq.com/openai/v1", true, "llama-3.3-70b-versatile"),
        new AiProvider("mistral", "Mistral", "https://api.mistral.ai/v1", true, "mistral-small-latest"),
        new AiProvider("together", "Together AI", "https://api.together.xyz/v1", true, "meta-llama/Llama-3.3-70B-Instruct-Turbo"),

        // Доступно в РФ, OpenAI-совместимый API по ключу.
        new AiProvider("proxyapi", "ProxyAPI (РФ)", "https://api.proxyapi.ru/openai/v1", true, "gpt-4o-mini"),
        new AiProvider("yandex", "YandexGPT (РФ)", "https://llm.api.cloud.yandex.net/v1", true, "yandexgpt"),

        // GigaChat требует OAuth-токен вместо обычного API-ключа;
        // оставляем пресет для продвинутых пользователей.
        new AiProvider("gigachat", "GigaChat (РФ)", "https://gigachat.devices.sberbank.ru/api/v1", true, "GigaChat"),

        new AiProvider("ollama", "Ollama (локально)", "http://localhost:11434/v1", false, "llama3.2")
    };

    public static AiProvider Get(string? code) =>
        All.FirstOrDefault(item => item.Code == code) ?? All[0];
}
