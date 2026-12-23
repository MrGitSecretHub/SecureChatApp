namespace SecureChat.App.Services;

/// <summary>Настройки Яндекс Поиск API для веб-поиска ИИ-ассистента.</summary>
public sealed class SearchSettingsService
{
    private const string LoginKey = "search.yandex.login";
    private const string KeyKey = "search.yandex.key";
    private const string EndpointKey = "search.yandex.endpoint";
    private const string DefaultEndpoint = "https://yandex.com/search/xml";

    private readonly SecretStore _secrets;

    public SearchSettingsService(SecretStore secrets) => _secrets = secrets;

    public string Login
    {
        get => Preferences.Get(LoginKey, string.Empty);
        set => Preferences.Set(LoginKey, value?.Trim() ?? string.Empty);
    }

    public string Endpoint
    {
        get
        {
            var value = Preferences.Get(EndpointKey, DefaultEndpoint);
            return string.IsNullOrWhiteSpace(value) ? DefaultEndpoint : value.Trim();
        }
        set => Preferences.Set(EndpointKey, string.IsNullOrWhiteSpace(value) ? DefaultEndpoint : value.Trim());
    }

    public Task<string?> GetApiKeyAsync() => _secrets.GetAsync(KeyKey);
    public Task SetApiKeyAsync(string? value) =>
        _secrets.SetAsync(KeyKey, value?.Trim() ?? string.Empty);

    public async Task<(string Login, string Key, string Endpoint)?> GetYandexCredentialsAsync()
    {
        var login = Login;
        var key = await GetApiKeyAsync();
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(key))
        {
            return null;
        }
        return (login, key, Endpoint);
    }
}
