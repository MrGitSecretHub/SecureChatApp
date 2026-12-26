namespace SecureChat.App.Services;

/// <summary>Цель глубокой ссылки securechat://</summary>
/// <summary>Параметры звонка по ссылке. Ключ E2EE передаётся в fragment и не попадает на сервер.</summary>
public sealed record CallLinkInfo(string CallId, string Key, bool Video);

/// <summary>Цель глубокой ссылки securechat://</summary>
public sealed class DeepLinkTarget
{
    /// <summary>"11" — личный чат, "space" — пространство.</summary>
    public required string ChatKind { get; init; }
    public required string ChatId { get; init; }
    public string? TopicId { get; init; }
    public string? MessageId { get; init; }
}

/// <summary>
/// Сборка и разбор глубоких ссылок securechat://.
/// Форматы:
///   securechat://11/<username>                     — открыть личный чат
///   securechat://11/<username>/<messageId>         — открыть чат и прокрутить к сообщению
///   securechat://space/<spaceId>                   — открыть пространство
///   securechat://space/<spaceId>/<topicId>         — открыть тему форума
///   securechat://space/<spaceId>/<topicId>/<msgId> — открыть тему и прокрутить к сообщению
/// </summary>
public static class DeepLink
{
    private const string Scheme = "securechat";

    /// <summary>Публичная ссылка-приглашение в пространство.</summary>
    public static string BuildInviteLink(string serverUrl, string token) =>
        $"{serverUrl.TrimEnd('/')}/invite/{Uri.EscapeDataString(token)}";

    /// <summary>Публичная ссылка на личный чат с пользователем.</summary>
    public static string BuildUserLink(string serverUrl, string username) =>
        $"{serverUrl.TrimEnd('/')}/u/{Uri.EscapeDataString(username)}";

    /// <summary>Ссылка на групповой E2EE-звонок. Ключ хранится во fragment (#k=...).</summary>
    public static string BuildCallLink(string callId, string key, bool video)
    {
        if (string.IsNullOrWhiteSpace(callId) || !IsValidCallKey(key))
        {
            throw new ArgumentException("Некорректные параметры ссылки на звонок.");
        }

        var fragment = "k=" + Uri.EscapeDataString(key) + (video ? "&v=1" : string.Empty);
        return $"{Scheme}://call/{Uri.EscapeDataString(callId)}#{fragment}";
    }

    public static bool TryParseCallLink(string? raw, out CallLinkInfo? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        var prefix = $"{Scheme}://call/";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hash = text.IndexOf('#');
        if (hash < 0)
        {
            return false;
        }

        var beforeHash = text[..hash];
        var fragment = text[(hash + 1)..];
        var callId = beforeHash[prefix.Length..].Trim('/');
        var cut = callId.IndexOfAny(new[] { '?', '/' });
        if (cut >= 0)
        {
            callId = callId[..cut];
        }
        callId = Uri.UnescapeDataString(callId);
        if (callId.Length is < 16 or > 64 ||
            !callId.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
        {
            return false;
        }

        string? key = null;
        var video = false;
        foreach (var part in fragment.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2)
            {
                continue;
            }
            var name = Uri.UnescapeDataString(kv[0]);
            var value = Uri.UnescapeDataString(kv[1]);
            if (string.Equals(name, "k", StringComparison.Ordinal))
            {
                key = value;
            }
            else if (string.Equals(name, "v", StringComparison.Ordinal))
            {
                video = value is "1" or "true" or "True";
            }
        }

        if (!IsValidCallKey(key))
        {
            return false;
        }

        link = new CallLinkInfo(callId, key!, video);
        return true;
    }

    /// <summary>Ссылка для приглашения нового пользователя в приложение.</summary>
    public const string AppInviteLink =
        "https://github.com/MrGitSecretHub/SecureChatApp/releases/latest";

    public static bool TryParseInviteToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        if (text.StartsWith($"{Scheme}://invite/", StringComparison.OrdinalIgnoreCase))
        {
            return Accept(text[$"{Scheme}://invite/".Length..], out token);
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .ToArray();
        return segments.Length >= 2 &&
               string.Equals(segments[0], "invite", StringComparison.OrdinalIgnoreCase) &&
               Accept(segments[1], out token);
    }

    public static bool TryParseUserLink(string? raw, out string username)
    {
        username = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        if (text.StartsWith($"{Scheme}://u/", StringComparison.OrdinalIgnoreCase))
        {
            username = CleanSegment(text[$"{Scheme}://u/".Length..]);
            return username.Length > 0;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .ToArray();
        if (segments.Length < 2 ||
            !string.Equals(segments[0], "u", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        username = segments[1].Trim().TrimStart('@');
        return username.Length is > 0 and <= 64;
    }

    private static bool IsValidCallKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) &&
        key.Length is >= 32 and <= 128 &&
        key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '=');

    private static bool Accept(string raw, out string token)
    {
        token = CleanSegment(raw);
        return token.Length is >= 8 and <= 96 &&
               token.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');
    }

    private static string CleanSegment(string raw)
    {
        var cut = raw.IndexOfAny(new[] { '?', '#', '/' });
        return (cut >= 0 ? raw[..cut] : raw).Trim().TrimEnd('/');
    }

    public static string BuildMessageLink(string chatKind, string chatId, string messageId,
        string? topicId = null)
    {
        var path = chatKind switch
        {
            "11" => $"11/{Uri.EscapeDataString(chatId)}/{Uri.EscapeDataString(messageId)}",
            "space" => topicId is not null
                ? $"space/{Uri.EscapeDataString(chatId)}/{Uri.EscapeDataString(topicId)}/{Uri.EscapeDataString(messageId)}"
                : $"space/{Uri.EscapeDataString(chatId)}/{Uri.EscapeDataString(messageId)}",
            _ => throw new ArgumentOutOfRangeException(nameof(chatKind), chatKind, null)
        };

        return $"{Scheme}://{path}";
    }

    public static string BuildChatLink(string chatKind, string chatId, string? topicId = null)
    {
        var path = chatKind switch
        {
            "11" => $"11/{Uri.EscapeDataString(chatId)}",
            "space" => topicId is not null
                ? $"space/{Uri.EscapeDataString(chatId)}/{Uri.EscapeDataString(topicId)}"
                : $"space/{Uri.EscapeDataString(chatId)}",
            _ => throw new ArgumentOutOfRangeException(nameof(chatKind), chatKind, null)
        };

        return $"{Scheme}://{path}";
    }

    public static bool TryParse(Uri? uri, out DeepLinkTarget? target)
    {
        target = null;
        if (uri is null || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Для securechat://11/... хост URI — это первый сегмент пути ("11" или "space").
        var segments = new List<string>();
        if (!string.IsNullOrWhiteSpace(uri.Host))
        {
            segments.Add(Uri.UnescapeDataString(uri.Host));
        }
        segments.AddRange(uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .Where(s => s.Length > 0));

        if (segments.Count < 2)
        {
            return false;
        }

        var chatKind = segments[0];
        var chatId = segments[1];

        if (chatKind != "11" && chatKind != "space")
        {
            return false;
        }

        // space/<id>/<msgId> без topicId: третий сегмент — messageId, а не topicId.
        string? topicId = null;
        string? messageId = null;
        if (chatKind == "11" && segments.Count >= 3)
        {
            messageId = segments[2];
        }
        else if (segments.Count >= 3)
        {
            if (chatKind == "space" && segments.Count == 3)
            {
                messageId = segments[2];
            }
            else
            {
                topicId = segments[2];
                if (segments.Count >= 4)
                {
                    messageId = segments[3];
                }
            }
        }

        target = new DeepLinkTarget
        {
            ChatKind = chatKind,
            ChatId = chatId,
            TopicId = topicId,
            MessageId = messageId
        };

        return true;
    }
}
