using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SecureChat.Core.Notifications;

/// <summary>
/// Чистые помощники для действий из системных уведомлений (ответ, «прочитано»,
/// «без звука»). Не зависят от UI и платформы, поэтому покрываются юнит-тестами.
/// </summary>
public static class MessageNotificationActions
{
    public const string ActionReply = "reply";
    public const string ActionMarkRead = "mark-read";
    public const string ActionMute = "mute";
    public const string ActionOpenChat = "open-chat";
    public const string ActionSnooze = "snooze";

    public const int MaxReplyLength = 4096;
    public const int MinUsernameLength = 3;
    public const int MaxUsernameLength = 32;
    public const int MaxNonceLength = 64;
    public const int MaxPendingActions = 32;

    public static readonly TimeSpan PendingActionLifetime = TimeSpan.FromMinutes(10);

    /// <summary>Единственные действия, которые разрешено выполнять из уведомления.</summary>
    public static IReadOnlyList<string> AllowedActions { get; } =
        new[] { ActionReply, ActionMarkRead, ActionMute };

    /// <summary>
    /// Нормализует текст ответа: приводит переводы строк к \n, заменяет табуляцию
    /// пробелом, удаляет управляющие символы (кроме перевода строки), обрезает
    /// пробелы по краям и ограничивает длину <see cref="MaxReplyLength"/>.
    /// </summary>
    public static string NormalizeReplyText(string? raw)
    {
        var sanitized = SanitizeReplyText(raw);
        if (sanitized.Length <= MaxReplyLength)
        {
            return sanitized;
        }

        var cut = MaxReplyLength;
        if (cut > 0 && char.IsHighSurrogate(sanitized[cut - 1]))
        {
            cut--;
        }

        return sanitized[..cut].TrimEnd();
    }

    /// <summary>
    /// Строгая проверка текста ответа: пустой или слишком длинный текст
    /// отклоняется, а не обрезается.
    /// </summary>
    public static bool TryNormalizeReplyText(string? raw, out string normalized)
    {
        var sanitized = SanitizeReplyText(raw);
        if (sanitized.Length == 0 || sanitized.Length > MaxReplyLength)
        {
            normalized = string.Empty;
            return false;
        }

        normalized = sanitized;
        return true;
    }

    private static string SanitizeReplyText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == '\n')
            {
                builder.Append('\n');
            }
            else if (ch == '\t')
            {
                builder.Append(' ');
            }
            else if (!char.IsControl(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString().Trim();
    }

    public static string NormalizeUsername(string? value) => (value ?? string.Empty).Trim();

    public static string NormalizeAccount(string? value) => NormalizeUsername(value);

    /// <summary>Имя пользователя/аккаунта: 3–32 символа [A-Za-z0-9_].</summary>
    public static bool IsValidUsername(string? value)
    {
        var normalized = NormalizeUsername(value);
        if (normalized.Length < MinUsernameLength || normalized.Length > MaxUsernameLength)
        {
            return false;
        }

        foreach (var ch in normalized)
        {
            if (!IsAsciiLetterOrDigit(ch) && ch != '_')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Сравнение аккаунтов без учёта регистра; пустые значения не совпадают.</summary>
    public static bool AccountsMatch(string? left, string? right)
    {
        var a = NormalizeAccount(left);
        var b = NormalizeAccount(right);
        return a.Length > 0 &&
               b.Length > 0 &&
               string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryNormalizeAction(string? raw, out string action)
    {
        var candidate = (raw ?? string.Empty).Trim().ToLowerInvariant();
        switch (candidate)
        {
            case ActionReply:
            case ActionMarkRead:
            case ActionMute:
                action = candidate;
                return true;
            default:
                action = string.Empty;
                return false;
        }
    }

    public static bool IsAllowedAction(string? raw) => TryNormalizeAction(raw, out _);

    /// <summary>
    /// Стабильный короткий тег уведомления (16 hex-символов) для Windows toast.
    /// Регистр исходного значения не влияет на результат.
    /// </summary>
    public static string BuildNotificationTag(string? value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        var builder = new StringBuilder(16);
        for (var i = 0; i < 8; i++)
        {
            builder.Append(hash[i].ToString("X2"));
        }

        return builder.ToString();
    }

    public static string CreateNonce() => Guid.NewGuid().ToString("N");

    public static bool IsValidNonce(string? nonce)
    {
        if (string.IsNullOrEmpty(nonce) || nonce.Length > MaxNonceLength)
        {
            return false;
        }

        foreach (var ch in nonce)
        {
            if (!IsAsciiLetterOrDigit(ch) && ch != '-' && ch != '_')
            {
                return false;
            }
        }

        return true;
    }

    public static PendingMessageAction? CreatePendingAction(
        string? account,
        string? username,
        string? action,
        string? replyText,
        DateTimeOffset createdAt,
        string? nonce = null)
    {
        if (!TryNormalizeAction(action, out var normalizedAction))
        {
            return null;
        }

        var normalizedAccount = NormalizeAccount(account);
        var normalizedUsername = NormalizeUsername(username);
        if (!IsValidUsername(normalizedAccount) || !IsValidUsername(normalizedUsername))
        {
            return null;
        }

        var normalizedReply = string.Empty;
        if (normalizedAction == ActionReply)
        {
            if (!TryNormalizeReplyText(replyText, out normalizedReply))
            {
                return null;
            }
        }

        var normalizedNonce = string.IsNullOrWhiteSpace(nonce) ? CreateNonce() : nonce.Trim();
        if (!IsValidNonce(normalizedNonce))
        {
            return null;
        }

        return new PendingMessageAction
        {
            Account = normalizedAccount,
            Username = normalizedUsername,
            Action = normalizedAction,
            ReplyText = normalizedReply,
            CreatedAtUnixMs = createdAt.ToUnixTimeMilliseconds(),
            Nonce = normalizedNonce
        };
    }

    public static bool IsExpired(PendingMessageAction pending, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pending);
        var elapsedMs = now.ToUnixTimeMilliseconds() - pending.CreatedAtUnixMs;
        return elapsedMs >= (long)PendingActionLifetime.TotalMilliseconds;
    }

    public static bool NonceEquals(string? left, string? right) =>
        !string.IsNullOrEmpty(left) &&
        !string.IsNullOrEmpty(right) &&
        string.Equals(left, right, StringComparison.Ordinal);

    public static bool PendingActionsEqual(PendingMessageAction? left, PendingMessageAction? right) =>
        left == right;

    public static bool PendingActionMatchesAccount(PendingMessageAction pending, string? account)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return AccountsMatch(pending.Account, account);
    }

    public static bool IsValidPendingAction(PendingMessageAction? pending, DateTimeOffset now)
    {
        if (pending is null ||
            pending.CreatedAtUnixMs <= 0 ||
            IsExpired(pending, now) ||
            !IsValidUsername(pending.Account) ||
            !IsValidUsername(pending.Username) ||
            !IsValidNonce(pending.Nonce) ||
            !TryNormalizeAction(pending.Action, out var action) ||
            !string.Equals(action, pending.Action, StringComparison.Ordinal))
        {
            return false;
        }

        if (action == ActionReply)
        {
            return TryNormalizeReplyText(pending.ReplyText, out _);
        }

        return true;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static string SerializePendingAction(PendingMessageAction pending) =>
        JsonSerializer.Serialize(pending, JsonOptions);

    public static PendingMessageAction? DeserializePendingAction(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PendingMessageAction>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string SerializePendingActions(IEnumerable<PendingMessageAction> actions) =>
        JsonSerializer.Serialize(actions.ToList(), JsonOptions);

    public static IReadOnlyList<PendingMessageAction> DeserializePendingActions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<PendingMessageAction>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<PendingMessageAction>>(json, JsonOptions)
                ?? new List<PendingMessageAction>();
        }
        catch (JsonException)
        {
            return Array.Empty<PendingMessageAction>();
        }
    }

    private static bool IsAsciiLetterOrDigit(char ch) =>
        ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9';
}

/// <summary>Отложенное действие из уведомления (выполняется после входа/разблокировки).</summary>
public sealed record PendingMessageAction
{
    public string Account { get; init; } = string.Empty;

    public string Username { get; init; } = string.Empty;

    public string Action { get; init; } = string.Empty;

    public string ReplyText { get; init; } = string.Empty;

    public long CreatedAtUnixMs { get; init; }

    public string Nonce { get; init; } = string.Empty;

    [JsonIgnore]
    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeMilliseconds(CreatedAtUnixMs);
}
