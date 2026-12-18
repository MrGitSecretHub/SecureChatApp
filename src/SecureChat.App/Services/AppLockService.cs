using Microsoft.Maui.ApplicationModel;
using SecureChat.App.Pages;

namespace SecureChat.App.Services;

public enum PinVerifyStatus
{
    Success,
    Wrong,
    LockedOut
}

public readonly record struct PinVerifyResult(
    PinVerifyStatus Status,
    int RemainingAttempts,
    TimeSpan LockoutRemaining);

/// <summary>
/// Блокировка приложения PIN-кодом: лимит попыток с временной блокировкой,
/// автоблокировка после сворачивания и переключение корневого экрана на LockPage.
/// </summary>
public static class AppLockService
{
    private const string FailedAttemptsKey = "security.pin.fails";
    private const string LockoutUntilKey = "security.pin.lockoutUntil";
    private const int AttemptsPerLockout = 5;

    private static readonly TimeSpan[] LockoutDurations =
    {
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15)
    };

    private static readonly SemaphoreSlim VerifyGate = new(1, 1);
    private static bool _initialized;
    private static bool _isLocked;
    private static long _backgroundAtUnixMs;

    public static bool IsLocked => _isLocked;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        AppLifecycle.EnteredBackground += OnEnteredBackground;
        AppLifecycle.EnteredForeground += OnEnteredForeground;
    }

    public static void MarkLocked() => _isLocked = true;

    public static void MarkUnlocked()
    {
        _isLocked = false;
        _backgroundAtUnixMs = 0;
    }

    public static TimeSpan GetLockoutRemaining()
    {
        var until = Preferences.Get(LockoutUntilKey, 0L);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (until <= now)
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromMilliseconds(until - now);
    }

    public static async Task<PinVerifyResult> VerifyPinAsync(SecretStore secrets, string code)
    {
        await VerifyGate.WaitAsync();
        try
        {
            var remainingLockout = GetLockoutRemaining();
            if (remainingLockout > TimeSpan.Zero)
            {
                return new PinVerifyResult(PinVerifyStatus.LockedOut, 0, remainingLockout);
            }

            var valid = !string.IsNullOrEmpty(code) &&
                        await PrivacyStore.VerifyPasscodeAsync(secrets, code);
            if (valid)
            {
                ResetAttempts();
                return new PinVerifyResult(PinVerifyStatus.Success, AttemptsPerLockout, TimeSpan.Zero);
            }

            var failed = Preferences.Get(FailedAttemptsKey, 0) + 1;
            Preferences.Set(FailedAttemptsKey, failed);
            if (failed % AttemptsPerLockout == 0)
            {
                var duration = LockoutDuration(failed);
                var until = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)duration.TotalMilliseconds;
                Preferences.Set(LockoutUntilKey, until);
                return new PinVerifyResult(PinVerifyStatus.LockedOut, 0, duration);
            }

            var remaining = AttemptsPerLockout - (failed % AttemptsPerLockout);
            return new PinVerifyResult(PinVerifyStatus.Wrong, remaining, TimeSpan.Zero);
        }
        finally
        {
            VerifyGate.Release();
        }
    }

    public static void ResetAttempts()
    {
        Preferences.Remove(FailedAttemptsKey);
        Preferences.Remove(LockoutUntilKey);
    }

    public static void LockNow()
    {
        if (_isLocked)
        {
            return;
        }

        _isLocked = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var window = Application.Current?.Windows.FirstOrDefault();
                if (window is null || window.Page is LockPage)
                {
                    return;
                }

                App.SetRoot(new LockPage());
            }
            catch
            {
                // Блокировка — best-effort, при ошибке повторно сработает при следующем сворачивании.
            }
        });
    }

    private static void OnEnteredBackground()
    {
        var session = AppServices.Get<AppSession>();
        if (session.IsAuthenticated)
        {
            _backgroundAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    private static async void OnEnteredForeground()
    {
        try
        {
            var backgroundAt = _backgroundAtUnixMs;
            _backgroundAtUnixMs = 0;
            if (_isLocked || backgroundAt <= 0)
            {
                return;
            }

            var session = AppServices.Get<AppSession>();
            if (!session.IsAuthenticated)
            {
                return;
            }

            var secrets = AppServices.Get<SecretStore>();
            if (!await PrivacyStore.HasPasscodeAsync(secrets))
            {
                return;
            }

            var timeoutMinutes = await PrivacyStore.GetAutoLockMinutesAsync(secrets);
            if (timeoutMinutes < 0)
            {
                return;
            }

            var elapsed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - backgroundAt;
            if (timeoutMinutes == 0 || elapsed >= timeoutMinutes * 60_000L)
            {
                LockNow();
            }
        }
        catch
        {
            // Ошибка настройки блокировки не должна ронять приложение.
        }
    }

    private static TimeSpan LockoutDuration(int failedAttempts)
    {
        var level = Math.Clamp(failedAttempts / AttemptsPerLockout, 1, LockoutDurations.Length);
        return LockoutDurations[level - 1];
    }
}
