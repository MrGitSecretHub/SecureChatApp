namespace SecureChat.App.Services;

/// <summary>Провайдер OpenAI-совместимого API для ИИ-ассистента.</summary>
public sealed record AiProvider(
    string Code,
    string Display,
    string BaseUrl,
    bool NeedsKey,
    string DefaultModel);

public static class AiProviders
{
    /// <summary>
    /// РТЧ ориентирован на российский сегмент и локальный запуск: по умолчанию
    /// используется Ollama, дополнительно доступны LM Studio, собственный
    /// OpenAI-совместимый сервер и YandexGPT (Яндекс Облако).
    /// </summary>
    public static readonly IReadOnlyList<AiProvider> All = new[]
    {
        new AiProvider("ollama", "Ollama (локально)", "http://localhost:11434/v1", false, "llama3.2"),
        new AiProvider("lmstudio", "LM Studio (локально)", "http://localhost:1234/v1", false, "local-model"),
        new AiProvider("vllm", "Свой сервер (OpenAI-совместимый)", "http://localhost:8000/v1", false, "local-model"),
        new AiProvider("yandexgpt", "YandexGPT (Яндекс Облако, РФ)", "https://llm.api.cloud.yandex.net/v1", true, "gpt://<folder_id>/yandexgpt-lite/latest"),
        new AiProvider("gigachat", "GigaChat (Сбер, РФ)", "https://gigachat.devices.sberbank.ru/api/v1", true, "GigaChat")
    };

    public static AiProvider Get(string? code)
    {
        var found = All.FirstOrDefault(item => item.Code == code);
        return found ?? All[0];
    }
}
