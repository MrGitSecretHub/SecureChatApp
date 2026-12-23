namespace SecureChat.App.Services;

/// <summary>Настройки AI-ассистента (ключ в SecretStore, провайдер/модель в Preferences).</summary>
public sealed class AiSettingsService
{
    private const string ApiKeyEntry = "ai.apiKey";
    private const string ProviderKey = "ai.provider";
    private const string ModelKey = "ai.model";
    private const string BaseUrlPrefix = "ai.baseUrl.";
    private const string GigaClientIdKey = "ai.gigachat.clientId";
    private const string GigaClientSecretKey = "ai.gigachat.clientSecret";
    private const string GigaScopeKey = "ai.gigachat.scope";
    private const string GigaTokenKey = "ai.gigachat.token";
    private const string GigaTokenExpiresKey = "ai.gigachat.tokenExpires";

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

    public Task<string?> GetGigaClientIdAsync() => _secrets.GetAsync(GigaClientIdKey);
    public Task SetGigaClientIdAsync(string? value) =>
        _secrets.SetAsync(GigaClientIdKey, value?.Trim() ?? string.Empty);

    public Task<string?> GetGigaClientSecretAsync() => _secrets.GetAsync(GigaClientSecretKey);
    public Task SetGigaClientSecretAsync(string? value) =>
        _secrets.SetAsync(GigaClientSecretKey, value?.Trim() ?? string.Empty);

    public string GigaChatScope
    {
        get => Preferences.Get(GigaScopeKey, "GIGACHAT_API_PERS");
        set => Preferences.Set(GigaScopeKey, value == "GIGACHAT_API_CORP" ? value : "GIGACHAT_API_PERS");
    }

    public async Task<(string Token, long ExpiresAtUnixMs)?> GetGigaTokenAsync()
    {
        var token = await _secrets.GetAsync(GigaTokenKey);
        var raw = await _secrets.GetAsync(GigaTokenExpiresKey);
        if (string.IsNullOrWhiteSpace(token) ||
            !long.TryParse(raw, out var expires)) return null;
        return (token, expires);
    }

    public async Task ClearGigaTokenAsync()
    {
        await _secrets.RemoveAsync(GigaTokenKey);
        await _secrets.RemoveAsync(GigaTokenExpiresKey);
    }

    public async Task SetGigaTokenAsync(string token, long expiresAtUnixMs)
    {
        await _secrets.SetAsync(GigaTokenKey, token);
        await _secrets.SetAsync(GigaTokenExpiresKey, expiresAtUnixMs.ToString());
    }

    public async Task<bool> HasCredentialsAsync()
    {
        if (Provider.Code != "gigachat")
        {
            return !Provider.NeedsKey ||
                   !string.IsNullOrWhiteSpace(await GetApiKeyAsync());
        }
        return !string.IsNullOrWhiteSpace(await GetGigaClientIdAsync()) &&
               !string.IsNullOrWhiteSpace(await GetGigaClientSecretAsync());
    }

    public Task<string?> GetApiKeyAsync(string? providerCode = null) =>
        _secrets.GetAsync(ApiKeyEntry + "." + (providerCode ?? ProviderCode));

    public Task SetApiKeyAsync(string key, string? providerCode = null) =>
        _secrets.SetAsync(ApiKeyEntry + "." + (providerCode ?? ProviderCode), key.Trim());
}
