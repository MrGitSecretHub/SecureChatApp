namespace SecureChat.App.Services;

/// <summary>Предустановленный OpenAI-совместимый провайдер.</summary>
public sealed record AiProvider(string Code, string Display, string BaseUrl, bool NeedsKey);

public static class AiProviders
{
    public static readonly IReadOnlyList<AiProvider> All = new[]
    {
        new AiProvider("openai", "OpenAI", "https://api.openai.com/v1", true),
        new AiProvider("deepseek", "DeepSeek", "https://api.deepseek.com/v1", true),
        new AiProvider("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", true),
        new AiProvider("groq", "Groq", "https://api.groq.com/openai/v1", true),
        new AiProvider("mistral", "Mistral", "https://api.mistral.ai/v1", true),
        new AiProvider("together", "Together AI", "https://api.together.xyz/v1", true),
        new AiProvider("ollama", "Ollama (локально)", "http://localhost:11434/v1", false)
    };

    public static AiProvider Get(string? code) =>
        All.FirstOrDefault(item => item.Code == code) ?? All[0];
}
