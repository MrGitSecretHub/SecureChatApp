using Microsoft.Maui.ApplicationModel;

namespace SecureChat.App.Services;

/// <summary>
/// Фактическая версия приложения для проверки обновлений, заголовка
/// User-Agent и предупреждений о совместимости с сервером.
/// Берётся из ApplicationDisplayVersion (AppInfo), а не из константы.
/// </summary>
public static class AppVersion
{
    private static readonly Lazy<string> DisplayLazy = new(ResolveDisplay);
    private static readonly Lazy<Version> ParsedLazy = new(
        () => Normalize(ParseVersion(DisplayLazy.Value) ?? new Version(0, 0, 0)));

    public static string Display => DisplayLazy.Value;

    public static Version Parsed => ParsedLazy.Value;

    /// <summary>Разбирает «3.17.1», «v3.17.1», «3.17.1-beta» в трёхкомпонентную версию.</summary>
    public static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = raw.Trim().TrimStart('v', 'V');
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            text = text[..dash];
        }

        if (!text.Contains('.'))
        {
            text += ".0";
        }

        return Version.TryParse(text, out var version) ? Normalize(version) : null;
    }

    /// <summary>true, если текущий клиент старее указанной минимальной версии.</summary>
    public static bool IsOlderThan(string? minimumVersion)
    {
        var minimum = ParseVersion(minimumVersion);
        return minimum is not null && Parsed < minimum;
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build));

    private static string ResolveDisplay()
    {
        try
        {
            var platformVersion = AppInfo.Current.VersionString?.Trim();
            var parsed = ParseVersion(platformVersion);
            if (parsed is not null && parsed > new Version(0, 0, 0))
            {
                return parsed.ToString(3);
            }
        }
        catch
        {
            // До инициализации MAUI платформенная информация может быть недоступна.
        }

        try
        {
            var assemblyVersion = typeof(AppVersion).Assembly.GetName().Version;
            if (assemblyVersion is not null &&
                Normalize(assemblyVersion) > new Version(0, 0, 0))
            {
                return Normalize(assemblyVersion).ToString(3);
            }
        }
        catch
        {
            // ignore
        }

        return "0.0.0";
    }
}
