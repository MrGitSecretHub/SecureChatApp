using System.Collections.Concurrent;
using System.Text.Json;

namespace SecureChat.Server.Services;

/// <summary>
/// Защита от перебора паролей и кодов: временная блокировка после
/// нескольких неудачных попыток и лимит запросов кода на e-mail.
/// Состояние блокировок сохраняется в файл, чтобы перезапуск сервера
/// не сбрасывал защиту.
/// </summary>
public sealed class LoginGuard
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);
    public const int MaxCodeRequests = 3;
    public static readonly TimeSpan CodeRequestWindow = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, FailureState> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _codeRequests = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _persistencePath;

    public LoginGuard(string? persistencePath = null)
    {
        _persistencePath = persistencePath;
        Load();
    }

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

        Persist();
    }

    public void Reset(string key)
    {
        if (_failures.TryRemove(key, out _))
        {
            Persist();
        }
    }

    private void Load()
    {
        if (string.IsNullOrWhiteSpace(_persistencePath) || !File.Exists(_persistencePath))
        {
            return;
        }

        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, PersistedFailure>>(
                File.ReadAllText(_persistencePath));
            if (saved is null)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            foreach (var pair in saved)
            {
                if (pair.Value is null || pair.Value.LockedUntil <= now)
                {
                    continue;
                }

                _failures[pair.Key] = new FailureState
                {
                    Failures = pair.Value.Failures,
                    LockedUntil = pair.Value.LockedUntil
                };
            }
        }
        catch
        {
            // Повреждённый файл блокировок не должен мешать запуску сервера.
        }
    }

    private void Persist()
    {
        if (string.IsNullOrWhiteSpace(_persistencePath))
        {
            return;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            var snapshot = new Dictionary<string, PersistedFailure>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _failures)
            {
                var state = pair.Value;
                lock (state)
                {
                    if (state.LockedUntil > now)
                    {
                        snapshot[pair.Key] = new PersistedFailure
                        {
                            Failures = state.Failures,
                            LockedUntil = state.LockedUntil
                        };
                    }
                }
            }

            var dir = Path.GetDirectoryName(_persistencePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var temp = _persistencePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot));
            File.Move(temp, _persistencePath, overwrite: true);
        }
        catch
        {
            // Ошибка записи файла не должна ломать вход; защита продолжит работать в памяти.
        }
    }

    private sealed class PersistedFailure
    {
        public int Failures { get; set; }
        public DateTimeOffset LockedUntil { get; set; }
    }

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
