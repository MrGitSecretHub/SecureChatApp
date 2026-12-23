namespace SecureChat.App.Services;

/// <summary>Настройки AI-ассистента (ключ в SecretStore, провайдер/модель в Preferences).</summary>
public sealed class AiSettingsService
{
    private const string ApiKeyEntry = "ai.apiKey";
    private const string ProviderKey = "ai.provider";
    private const string ModelKey = "ai.model";
    private const string BaseUrlPrefix = "ai.baseUrl.";

    private readonly SecretStore _secrets;

    public AiSettingsService(SecretStore secrets) => _secrets = secrets;

    public string ProviderCode
    {
        get => Preferences.Get(ProviderKey, AiProviders.All[0].Code);
        set => Preferences.Set(ProviderKey, AiProviders.Get(value).Code);
    }

    public AiProvider Provider => AiProviders.Get(ProviderCode);

    public string BaseUrl
    {
        get
        {
            var custom = Preferences.Get(BaseUrlPrefix + Provider.Code, string.Empty);
            return string.IsNullOrWhiteSpace(custom) ? Provider.BaseUrl : custom.Trim();
        }
    }

    public Task SetBaseUrlAsync(string? value, string? providerCode = null)
    {
        var code = AiProviders.Get(providerCode ?? ProviderCode).Code;
        var key = BaseUrlPrefix + code;
        var normalized = value?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalized))
        {
            Preferences.Remove(key);
        }
        else
        {
            Preferences.Set(key, normalized);
        }
        return Task.CompletedTask;
    }

    public string Model
    {
        get
        {
            var saved = Preferences.Get(ModelKey, string.Empty);
            return string.IsNullOrWhiteSpace(saved) ? Provider.DefaultModel : saved.Trim();
        }
        set => Preferences.Set(ModelKey, value?.Trim() ?? string.Empty);
    }

    // Ключ от старых версий (до разделения по провайдерам).
    private const string LegacyApiKeyEntry = "ai.apiKey";

    /// <summary>Переносит ключ старой версии в хранилище текущего провайдера.</summary>
    public async Task MigrateLegacyAsync()
    {
        var legacy = await _secrets.GetAsync(LegacyApiKeyEntry);
        if (string.IsNullOrWhiteSpace(legacy)) return;

        var hasAny = false;
        foreach (var provider in AiProviders.All)
        {
            if (!string.IsNullOrWhiteSpace(await _secrets.GetAsync(ApiKeyEntry + "." + provider.Code)))
            {
                hasAny = true;
                break;
            }
        }

        if (!hasAny)
        {
            await _secrets.SetAsync(ApiKeyEntry + "." + AiProviders.All[0].Code, legacy);
        }
        await _secrets.RemoveAsync(LegacyApiKeyEntry);
    }

    public Task<string?> GetApiKeyAsync(string? providerCode = null) =>
        _secrets.GetAsync(ApiKeyEntry + "." + (providerCode ?? ProviderCode));

    public Task SetApiKeyAsync(string key, string? providerCode = null) =>
        _secrets.SetAsync(ApiKeyEntry + "." + (providerCode ?? ProviderCode), key.Trim());
}
