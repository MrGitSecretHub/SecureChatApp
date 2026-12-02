using System.Collections.Concurrent;

namespace SecureChat.Server.Services;

/// <summary>
/// Защита от перебора паролей и кодов: временная блокировка после
/// нескольких неудачных попыток и лимит запросов кода на e-mail.
/// </summary>
public sealed class LoginGuard
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);
    public const int MaxCodeRequests = 3;
    public static readonly TimeSpan CodeRequestWindow = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, FailureState> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _codeRequests = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Возвращает true, если ключ временно заблокирован.</summary>
    public bool IsLocked(string key, out DateTimeOffset lockedUntil)
    {
        if (_failures.TryGetValue(key, out var state) &&
            state.LockedUntil > DateTimeOffset.UtcNow)
        {
            lockedUntil = state.LockedUntil;
            return true;
        }
        lockedUntil = default;
        return false;
    }

    public void RecordFailure(string key)
    {
        var now = DateTimeOffset.UtcNow;
        var state = _failures.AddOrUpdate(
            key,
            _ => new FailureState(),
            (_, previous) => previous.LockedUntil > now ? previous : new FailureState());

        lock (state)
        {
            state.Failures++;
            if (state.Failures >= MaxFailures)
            {
                state.LockedUntil = now.Add(Lockout);
            }
        }
    }

    public void Reset(string key) => _failures.TryRemove(key, out _);

    /// <summary>Ограничивает число запросов кода на один адрес.</summary>
    public bool CanRequestCode(string email)
    {
        var now = DateTimeOffset.UtcNow;
        var times = _codeRequests.GetOrAdd(email, _ => new List<DateTimeOffset>());
        lock (times)
        {
            times.RemoveAll(time => now - time > CodeRequestWindow);
            if (times.Count >= MaxCodeRequests) return false;
            times.Add(now);
            return true;
        }
    }

    private sealed class FailureState
    {
        public int Failures;
        public DateTimeOffset LockedUntil;
    }
}
