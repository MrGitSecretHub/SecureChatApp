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

        // Зарубежные сервисы, доступные с российского IP без VPN.
        new AiProvider("zhipu", "Zhipu GLM / Z AI", "https://open.bigmodel.cn/api/paas/v4", true, "glm-4.7-flash"),
        new AiProvider("qwen", "Qwen / DashScope", "https://dashscope.aliyuncs.com/compatible-mode/v1", true, "qwen-plus"),
        new AiProvider("ovh", "OVHcloud AI", "https://oai.endpoints.kepler.ai.cloud.ovh.net/v1", false, "Qwen3.5-397B"),

        new AiProvider("ollama", "Ollama (локально)", "http://localhost:11434/v1", false, "llama3.2")
    };

    public static AiProvider Get(string? code)
    {
        var found = All.FirstOrDefault(item => item.Code == code);
        if (found is not null) return found;

        // Удалённые российские пресеты мягко переносим на DeepSeek.
        if (code is "proxyapi" or "yandex" or "gigachat")
        {
            return All.First(item => item.Code == "deepseek");
        }
        return All[0];
    }
}
