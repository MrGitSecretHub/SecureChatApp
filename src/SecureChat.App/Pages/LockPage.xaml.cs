using Microsoft.Maui.Dispatching;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Экран блокировки: 4-значный PIN-код, лимит попыток и выход из аккаунта.</summary>
public partial class LockPage : ContentPage
{
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly SecretStore _secrets = AppServices.Get<SecretStore>();

    private string _pin = string.Empty;
    private bool _busy;
    private bool _lockedOut;
    private bool _unlocked;
    private bool _screenshotProtection;
    private IDispatcherTimer? _lockoutTimer;

    public LockPage()
    {
        InitializeComponent();
        Dots.SetCount(0);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        AppLockService.MarkLocked();
        if (!_screenshotProtection)
        {
            _screenshotProtection = true;
            ScreenshotProtection.Enable();
        }

        _pin = string.Empty;
        Dots.SetCount(0);
        ErrorLabel.IsVisible = false;
        LegacyEntry.Text = string.Empty;
        Keypad.IsVisible = true;
        LegacyStack.IsVisible = false;
        _ = RefreshLegacyButtonAsync();
        RefreshLockoutState();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        StopLockoutTimer();
        if (_screenshotProtection)
        {
            _screenshotProtection = false;
            ScreenshotProtection.Disable();
        }
    }

    protected override bool OnBackButtonPressed() => true;

    private async Task RefreshLegacyButtonAsync()
    {
        try
        {
            LegacyButton.IsVisible = await PrivacyStore.IsLegacyPasscodeAsync(_secrets);
        }
        catch
        {
            LegacyButton.IsVisible = false;
        }
    }

    private void OnDigitEntered(string digit)
    {
        if (_busy || _lockedOut || _unlocked || _pin.Length >= 4)
        {
            return;
        }

        _pin += digit;
        Dots.SetCount(_pin.Length);
        if (ErrorLabel.IsVisible && !_lockedOut)
        {
            ErrorLabel.IsVisible = false;
        }

        if (_pin.Length == 4)
        {
            _ = SubmitPinAsync();
        }
    }

    private void OnBackspacePressed()
    {
        if (_busy || _lockedOut || _unlocked || _pin.Length == 0)
        {
            return;
        }

        _pin = _pin[..^1];
        Dots.SetCount(_pin.Length);
        if (ErrorLabel.IsVisible && !_lockedOut)
        {
            ErrorLabel.IsVisible = false;
        }
    }

    private async Task SubmitPinAsync()
    {
        if (_busy || _lockedOut || _unlocked)
        {
            return;
        }

        var pin = _pin;
        _pin = string.Empty;
        _busy = true;
        Keypad.SetInputEnabled(false);
        LegacyButton.IsEnabled = false;
        LegacySubmitButton.IsEnabled = false;
        try
        {
            var result = await AppLockService.VerifyPinAsync(_secrets, pin);
            if (result.Status == PinVerifyStatus.Success)
            {
                Unlock();
                return;
            }

            Dots.SetCount(0);
            await Dots.ShakeAsync();
            if (result.Status == PinVerifyStatus.LockedOut)
            {
                RefreshLockoutState();
                return;
            }

            ErrorLabel.Text = result.RemainingAttempts > 0
                ? string.Format(
                    Loc.T("pin_wrong_attempts", "Неверный PIN-код. Осталось попыток: {0}"),
                    result.RemainingAttempts)
                : Loc.T("ui_081", "Неверный код-пароль");
            ErrorLabel.IsVisible = true;
        }
        finally
        {
            _busy = false;
            if (!_unlocked && !_lockedOut)
            {
                RefreshLockoutState();
            }
        }
    }

    private async void OnLegacyClicked(object? sender, EventArgs e)
    {
        if (_busy || _lockedOut || _unlocked)
        {
            return;
        }

        LegacyButton.IsVisible = false;
        Keypad.IsVisible = false;
        LegacyStack.IsVisible = true;
        await Task.Yield();
        LegacyEntry.Focus();
    }

    private async void OnLegacySubmitClicked(object? sender, EventArgs e)
    {
        if (_busy || _lockedOut || _unlocked)
        {
            return;
        }

        var code = LegacyEntry.Text ?? string.Empty;
        LegacyEntry.Text = string.Empty;
        if (string.IsNullOrEmpty(code))
        {
            return;
        }

        _busy = true;
        LegacySubmitButton.IsEnabled = false;
        LegacyEntry.IsEnabled = false;
        try
        {
            var result = await AppLockService.VerifyPinAsync(_secrets, code);
            if (result.Status == PinVerifyStatus.Success)
            {
                Unlock();
                return;
            }

            await Dots.ShakeAsync();
            if (result.Status == PinVerifyStatus.LockedOut)
            {
                RefreshLockoutState();
                return;
            }

            ErrorLabel.Text = result.RemainingAttempts > 0
                ? string.Format(
                    Loc.T("pin_wrong_attempts", "Неверный PIN-код. Осталось попыток: {0}"),
                    result.RemainingAttempts)
                : Loc.T("ui_081", "Неверный код-пароль");
            ErrorLabel.IsVisible = true;
        }
        finally
        {
            _busy = false;
            LegacyEntry.IsEnabled = true;
            if (!_unlocked && !_lockedOut)
            {
                RefreshLockoutState();
            }
        }
    }

    private void Unlock()
    {
        if (_unlocked)
        {
            return;
        }

        _unlocked = true;
        _pin = string.Empty;
        Dots.SetCount(0);
        StopLockoutTimer();
        AppLockService.MarkUnlocked();
        App.SetRoot(App.CreateMainPage());
        _ = SecureChat.App.Services.MessageNotificationActionService.TryFlushPendingAsync();
    }

    private void RefreshLockoutState()
    {
        var remaining = AppLockService.GetLockoutRemaining();
        if (remaining > TimeSpan.Zero)
        {
            _lockedOut = true;
            Keypad.SetInputEnabled(false);
            LegacyButton.IsEnabled = false;
            LegacySubmitButton.IsEnabled = false;
            LegacyEntry.IsEnabled = false;
            var seconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
            ErrorLabel.Text = string.Format(
                Loc.T("pin_locked_out", "Слишком много попыток. Повторите через {0} с."),
                seconds);
            ErrorLabel.IsVisible = true;
            EnsureLockoutTimer();
            if (!_lockoutTimer!.IsRunning)
            {
                _lockoutTimer.Start();
            }

            return;
        }

        var wasLockedOut = _lockedOut;
        _lockedOut = false;
        if (wasLockedOut)
        {
            _lockoutTimer?.Stop();
            ErrorLabel.IsVisible = false;
        }

        Keypad.SetInputEnabled(!_busy);
        LegacyButton.IsEnabled = !_busy;
        LegacySubmitButton.IsEnabled = !_busy;
        LegacyEntry.IsEnabled = !_busy;
    }

    private void EnsureLockoutTimer()
    {
        if (_lockoutTimer is not null)
        {
            return;
        }

        _lockoutTimer = Dispatcher.CreateTimer();
        _lockoutTimer.Interval = TimeSpan.FromSeconds(1);
        _lockoutTimer.Tick += (_, _) => RefreshLockoutState();
    }

    private void StopLockoutTimer() => _lockoutTimer?.Stop();

    private async void OnLogoutClicked(object sender, EventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var confirm = await DisplayAlert(
            Loc.T("pin_logout_title", "Выйти из аккаунта?"),
            Loc.T("pin_logout_text", "Для входа потребуется логин и пароль."),
            Loc.T("pin_logout_yes", "Выйти"),
            Loc.T("set_102", "Отмена"));
        if (!confirm)
        {
            return;
        }

        StopLockoutTimer();
        if (_screenshotProtection)
        {
            _screenshotProtection = false;
            ScreenshotProtection.Disable();
        }

        AppLockService.MarkUnlocked();
        await _account.LogoutAsync();
        App.SetRoot(new NavigationPage(AppServices.Get<LoginPage>()));
    }
}
