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
    /// <summary>
    /// РТЧ не использует зарубежные AI-сервисы. Единственный вариант —
    /// локальная модель Ollama; пользователь может указать свой адрес вручную.
    /// </summary>
    public static readonly IReadOnlyList<AiProvider> All = new[]
    {
        new AiProvider("ollama", "Ollama (локально)", "http://localhost:11434/v1", false, "llama3.2")
    };

    public static AiProvider Get(string? code)
    {
        var found = All.FirstOrDefault(item => item.Code == code);
        return found ?? All[0];
    }
}
