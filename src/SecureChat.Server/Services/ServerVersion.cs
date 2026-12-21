namespace SecureChat.Server.Services;

/// <summary>
/// Версия серверной сборки и минимальная поддерживаемая версия клиента.
/// Значения отдаются в /api/health, чтобы клиент мог показать пользователю
/// актуальность его приложения и предупредить об устаревшем клиенте.
/// </summary>
public static class ServerVersion
{
    /// <summary>Минимальная версия клиента с исправленной проверкой версии и фоновыми звонками.</summary>
    public const string MinClientVersion = "3.17.4";

    public static string Current { get; } = ResolveCurrent();

    public static bool IsClientVersionSupported(string? clientVersion)
    {
        var client = ParseVersion(clientVersion);
        var minimum = ParseVersion(MinClientVersion);
        return client is not null && minimum is not null && client >= minimum;
    }

    private static string ResolveCurrent()
    {
        var version = typeof(ServerVersion).Assembly.GetName().Version;
        return version is null
            ? "0.0.0"
            : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    private static Version? ParseVersion(string? raw)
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

        return Version.TryParse(text, out var parsed)
            ? new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build))
            : null;
    }
}
