namespace SecureChat.Server.Services;

/// <summary>
/// Очищает пользовательские значения перед записью в логи:
/// убирает переводы строк и управляющие символы (защита от подделки строк лога).
/// </summary>
public static class ServerLog
{
    public static string Safe(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "<empty>";
        var cleaned = new string(value.Select(ch => char.IsControl(ch) ? '_' : ch).ToArray());
        return cleaned.Length > 96 ? cleaned[..96] + "…" : cleaned;
    }
}
