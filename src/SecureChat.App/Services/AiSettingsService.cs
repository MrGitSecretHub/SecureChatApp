namespace SecureChat.App.Services;

/// <summary>Настройки AI-ассистента (OpenAI-совместимый API, ключ в SecretStore).</summary>
public sealed class AiSettingsService
{
    private const string ApiKeyEntry = "ai.apiKey";
    private const string BaseUrlKey = "ai.baseUrl";
    private const string ModelKey = "ai.model";

    private readonly SecretStore _secrets;

    public AiSettingsService(SecretStore secrets) => _secrets = secrets;

    public string BaseUrl
    {
        get => Preferences.Get(BaseUrlKey, "https://api.openai.com/v1");
        set => Preferences.Set(BaseUrlKey, string.IsNullOrWhiteSpace(value)
            ? "https://api.openai.com/v1"
            : value.Trim().TrimEnd('/'));
    }

    public string Model
    {
        get => Preferences.Get(ModelKey, "gpt-4o-mini");
        set => Preferences.Set(ModelKey, string.IsNullOrWhiteSpace(value)
            ? "gpt-4o-mini"
            : value.Trim());
    }

    public Task<string?> GetApiKeyAsync() => _secrets.GetAsync(ApiKeyEntry);
    public Task SetApiKeyAsync(string key) => _secrets.SetAsync(ApiKeyEntry, key.Trim());
}
