using System.Collections.Concurrent;

namespace SecureChat.Server.Services;

/// <summary>
/// Реестр живых соединений (SignalR и TCP), привязанных к серверной сессии (sid)
/// и пользователю. Позволяет мгновенно обрывать соединения при отзыве сессии,
/// выходе со всех устройств или удалении аккаунта.
/// </summary>
public sealed class LiveConnectionRegistry
{
    private sealed record SignalRConnection(string UserId, string? SessionId, Action Abort);

    private readonly ConcurrentDictionary<string, SignalRConnection> _signalR =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, TcpSession> _tcp = new();

    // Недавно отозванные sid: закрывают гонку «токен проверен, соединение
    // регистрируется уже после отзыва».
    private readonly ConcurrentDictionary<string, long> _recentlyRevoked =
        new(StringComparer.Ordinal);

    private const int TombstoneLimit = 4096;
    private const long TombstoneTtlMs = 10 * 60 * 1000;

    /// <summary>Регистрирует SignalR-подключение. False — сессия уже отозвана (соединение прервано).</summary>
    public bool RegisterSignalR(string userId, string? sessionId, string connectionId, Action abort)
    {
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(connectionId))
        {
            return false;
        }

        var sid = NormalizeSessionId(sessionId);
        if (sid is not null && IsRecentlyRevoked(sid))
        {
            SafeAbort(abort);
            return false;
        }

        _signalR[connectionId] = new SignalRConnection(userId, sid, abort);
        return true;
    }

    public void UnregisterSignalR(string connectionId)
    {
        if (!string.IsNullOrEmpty(connectionId))
        {
            _signalR.TryRemove(connectionId, out _);
        }
    }

    /// <summary>Регистрирует TCP-сессию. False — сессия уже отозвана (соединение закрыто).</summary>
    public bool RegisterTcp(string userId, string? sessionId, TcpSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var sid = NormalizeSessionId(sessionId);
        session.UserId = userId;
        session.SessionId = sid;
        if (sid is not null && IsRecentlyRevoked(sid))
        {
            session.Abort();
            return false;
        }

        _tcp[session.Id] = session;
        return true;
    }

    public void UnregisterTcp(Guid sessionId)
    {
        _tcp.TryRemove(sessionId, out _);
    }

    /// <summary>Обрывает все живые соединения конкретной серверной сессии.</summary>
    public void AbortSession(string? sessionId)
    {
        var sid = NormalizeSessionId(sessionId);
        if (sid is null)
        {
            return;
        }

        MarkRevoked(sid);

        foreach (var pair in _signalR)
        {
            if (string.Equals(pair.Value.SessionId, sid, StringComparison.Ordinal) &&
                _signalR.TryRemove(pair.Key, out var entry))
            {
                SafeAbort(entry.Abort);
            }
        }

        foreach (var pair in _tcp)
        {
            if (string.Equals(pair.Value.SessionId, sid, StringComparison.Ordinal) &&
                _tcp.TryRemove(pair.Key, out var session))
            {
                SafeAbort(session.Abort);
            }
        }
    }

    public void AbortSessions(IEnumerable<string>? sessionIds)
    {
        if (sessionIds is null)
        {
            return;
        }

        foreach (var sid in sessionIds.Distinct(StringComparer.Ordinal))
        {
            AbortSession(sid);
        }
    }

    /// <summary>Обрывает все живые соединения пользователя (включая легаси-токены без sid).</summary>
    public void AbortUser(string? userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        foreach (var pair in _signalR)
        {
            if (string.Equals(pair.Value.UserId, userId, StringComparison.Ordinal) &&
                _signalR.TryRemove(pair.Key, out var entry))
            {
                if (entry.SessionId is not null)
                {
                    MarkRevoked(entry.SessionId);
                }

                SafeAbort(entry.Abort);
            }
        }

        foreach (var pair in _tcp)
        {
            if (string.Equals(pair.Value.UserId, userId, StringComparison.Ordinal) &&
                _tcp.TryRemove(pair.Key, out var session))
            {
                if (session.SessionId is not null)
                {
                    MarkRevoked(session.SessionId);
                }

                SafeAbort(session.Abort);
            }
        }
    }

    private static string? NormalizeSessionId(string? sessionId) =>
        string.IsNullOrWhiteSpace(sessionId) ? null : sessionId.Trim();

    private bool IsRecentlyRevoked(string sessionId)
    {
        if (!_recentlyRevoked.TryGetValue(sessionId, out var revokedAt))
        {
            return false;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - revokedAt <= TombstoneTtlMs)
        {
            return true;
        }

        _recentlyRevoked.TryRemove(sessionId, out _);
        return false;
    }

    private void MarkRevoked(string sessionId)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_recentlyRevoked.Count >= TombstoneLimit)
        {
            foreach (var pair in _recentlyRevoked)
            {
                if (now - pair.Value > TombstoneTtlMs)
                {
                    _recentlyRevoked.TryRemove(pair.Key, out _);
                }
            }
        }

        _recentlyRevoked[sessionId] = now;
    }

    private static void SafeAbort(Action abort)
    {
        try
        {
            abort();
        }
        catch
        {
            // Соединение могло уже закрыться.
        }
    }
}
