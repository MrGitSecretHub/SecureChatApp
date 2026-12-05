namespace SecureChat.App.Services;

/// <summary>Настройки переводчика сообщений (аналог Telegram).</summary>
public sealed class TranslationSettingsService
{
    private const string AutoKey = "translate.auto";
    private const string TargetKey = "translate.target";
    private const string NeverKey = "translate.never";
    private const string ShowOriginalKey = "translate.showOriginal";

    public bool AutoTranslate
    {
        get => Preferences.Get(AutoKey, false);
        set => Preferences.Set(AutoKey, value);
    }

    /// <summary>Код языка перевода; пусто — язык интерфейса.</summary>
    public string TargetLanguage
    {
        get => Preferences.Get(TargetKey, string.Empty);
        set => Preferences.Set(TargetKey, value ?? string.Empty);
    }

    /// <summary>Коды языков через запятую, которые переводить не нужно.</summary>
    public string NeverTranslate
    {
        get => Preferences.Get(NeverKey, string.Empty);
        set => Preferences.Set(NeverKey, value ?? string.Empty);
    }

    public bool ShowOriginal
    {
        get => Preferences.Get(ShowOriginalKey, true);
        set => Preferences.Set(ShowOriginalKey, value);
    }

    public string[] NeverCodes => NeverTranslate
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToArray();

    public string ResolveTarget(string uiLanguageCode) =>
        string.IsNullOrWhiteSpace(TargetLanguage) ? uiLanguageCode : TargetLanguage;
}
