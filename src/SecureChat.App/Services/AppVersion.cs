namespace SecureChat.App.Services;

/// <summary>
/// Версия приложения для сравнения с GitHub Releases.
/// Обновляется при каждом повышении ApplicationDisplayVersion в csproj.
/// </summary>
public static class AppVersion
{
    public const string Display = "2.22.14";

    public static Version Parsed
    {
        get
        {
            var raw = Display.TrimStart('v', 'V');
            var dash = raw.IndexOf('-');
            if (dash >= 0) raw = raw[..dash];
            if (!raw.Contains('.')) raw += ".0";
            return Version.TryParse(raw, out var version) ? version : new Version(1, 0, 0, 0);
        }
    }
}
