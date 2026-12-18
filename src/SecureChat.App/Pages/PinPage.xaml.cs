using Microsoft.Maui.Dispatching;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

public enum PinPageMode
{
    Setup,
    Change,
    Disable
}

/// <summary>Установка, смена и выключение 4-значного PIN-кода.</summary>
public partial class PinPage : ContentPage
{
    private enum PinStep
    {
        Current,
        New,
        Confirm
    }

    private readonly PinPageMode _mode;
    private readonly SecretStore _secrets = AppServices.Get<SecretStore>();

    private PinStep _step;
    private string _newPin = string.Empty;
    private string _entered = string.Empty;
    private bool _busy;
    private bool _lockedOut;
    private bool _done;
    private bool _legacyMode;
    private bool _legacyAvailable;
    private bool _screenshotProtection;
    private IDispatcherTimer? _lockoutTimer;

    public PinPage(PinPageMode mode)
    {
        _mode = mode;
        InitializeComponent();
        BindingContext = this;
        Title = Loc.T("set_060", "Код-пароль");
        _step = mode == PinPageMode.Setup ? PinStep.New : PinStep.Current;
        UpdateStepUi();
        Dots.SetCount(0);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_screenshotProtection)
        {
            _screenshotProtection = true;
            ScreenshotProtection.Enable();
        }

        _ = RefreshLegacyAvailabilityAsync();
        RefreshLockoutState();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_lockoutTimer is not null)
        {
            _lockoutTimer.Stop();
        }

        if (_screenshotProtection)
        {
            _screenshotProtection = false;
            ScreenshotProtection.Disable();
        }
    }

    private async Task RefreshLegacyAvailabilityAsync()
    {
        try
        {
            _legacyAvailable = _mode != PinPageMode.Setup &&
                               await PrivacyStore.IsLegacyPasscodeAsync(_secrets);
        }
        catch
        {
            _legacyAvailable = false;
        }

        LegacyButton.IsVisible = _step == PinStep.Current && _legacyAvailable && !_legacyMode;
    }

    private void UpdateStepUi()
    {
        switch (_step)
        {
            case PinStep.Current:
                HeadingLabel.Text = Loc.T("pin_current_title", "Текущий PIN-код");
                HintLabel.Text = Loc.T("pin_current_hint", "Введите текущий PIN-код для подтверждения");
                break;
            case PinStep.New:
                HeadingLabel.Text = Loc.T("pin_new_title", "Новый PIN-код");
                HintLabel.Text = Loc.T("pin_new_hint", "Придумайте 4-значный PIN-код");
                break;
            case PinStep.Confirm:
                HeadingLabel.Text = Loc.T("pin_confirm_title", "Повторите PIN-код");
                HintLabel.Text = Loc.T("pin_confirm_hint", "Введите новый PIN-код ещё раз");
                break;
        }

        ErrorLabel.IsVisible = false;
        LegacyButton.IsVisible = _step == PinStep.Current && _legacyAvailable && !_legacyMode;
        if (!_legacyMode)
        {
            Keypad.IsVisible = true;
            LegacyStack.IsVisible = false;
        }
    }

    private void OnDigitEntered(string digit)
    {
        if (_busy || _lockedOut || _done || _legacyMode || _entered.Length >= 4)
        {
            return;
        }

        _entered += digit;
        Dots.SetCount(_entered.Length);
        if (ErrorLabel.IsVisible && !_lockedOut)
        {
            ErrorLabel.IsVisible = false;
        }

        if (_entered.Length == 4)
        {
            _ = SubmitAsync();
        }
    }

    private void OnBackspacePressed()
    {
        if (_busy || _lockedOut || _done || _legacyMode || _entered.Length == 0)
        {
            return;
        }

        _entered = _entered[..^1];
        Dots.SetCount(_entered.Length);
        if (ErrorLabel.IsVisible && !_lockedOut)
        {
            ErrorLabel.IsVisible = false;
        }
    }

    private async Task SubmitAsync()
    {
        if (_busy || _lockedOut || _done)
        {
            return;
        }

        var code = _entered;
        _entered = string.Empty;
        _busy = true;
        SetInputsEnabled(false);
        try
        {
            if (_step == PinStep.Current)
            {
                await VerifyCurrentAsync(code);
                return;
            }

            if (_step == PinStep.New)
            {
                if (PrivacyStore.IsWeakPin(code))
                {
                    await ShowErrorAsync(Loc.T(
                        "pin_weak",
                        "Слишком простой PIN-код. Не используйте 0000, 1234 и подобные."));
                    return;
                }

                _newPin = code;
                _step = PinStep.Confirm;
                Dots.SetCount(0);
                UpdateStepUi();
                return;
            }

            if (_step == PinStep.Confirm)
            {
                if (!string.Equals(code, _newPin, StringComparison.Ordinal))
                {
                    _newPin = string.Empty;
                    _step = PinStep.New;
                    Dots.SetCount(0);
                    UpdateStepUi();
                    await ShowErrorAsync(Loc.T("pin_mismatch", "PIN-коды не совпадают."));
                    return;
                }

                await PrivacyStore.SetPasscodeAsync(_secrets, code);
                AppLockService.ResetAttempts();
                await FinishAsync(Loc.T("pin_saved", "PIN-код сохранён."));
            }
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
        }
        finally
        {
            _busy = false;
            if (!_done && !_lockedOut)
            {
                SetInputsEnabled(true);
            }
        }
    }

    private async Task VerifyCurrentAsync(string code)
    {
        var result = await AppLockService.VerifyPinAsync(_secrets, code);
        if (result.Status == PinVerifyStatus.Success)
        {
            if (_mode == PinPageMode.Disable)
            {
                await AppServices.Get<ChatManager>().UnhideAllConversationsAsync();
                await PrivacyStore.RemovePasscodeAsync(_secrets);
                AppLockService.ResetAttempts();
                await FinishAsync(Loc.T("pin_removed", "PIN-код выключен."));
                return;
            }

            _step = PinStep.New;
            _newPin = string.Empty;
            _legacyMode = false;
            LegacyStack.IsVisible = false;
            Dots.SetCount(0);
            UpdateStepUi();
            return;
        }

        await HandleVerifyFailureAsync(result);
    }

    private async Task HandleVerifyFailureAsync(PinVerifyResult result)
    {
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

    private async Task ShowErrorAsync(string message)
    {
        Dots.SetCount(0);
        await Dots.ShakeAsync();
        ErrorLabel.Text = message;
        ErrorLabel.IsVisible = true;
    }

    private void SetInputsEnabled(bool enabled)
    {
        Keypad.SetInputEnabled(enabled);
        LegacyButton.IsEnabled = enabled;
        LegacyEntry.IsEnabled = enabled;
        LegacySubmitButton.IsEnabled = enabled;
    }

    private async void OnLegacyClicked(object? sender, EventArgs e)
    {
        if (_busy || _lockedOut || _done)
        {
            return;
        }

        _legacyMode = true;
        LegacyButton.IsVisible = false;
        Keypad.IsVisible = false;
        LegacyStack.IsVisible = true;
        await Task.Yield();
        LegacyEntry.Focus();
    }

    private async void OnLegacySubmitClicked(object? sender, EventArgs e)
    {
        if (_busy || _lockedOut || _done)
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
        SetInputsEnabled(false);
        try
        {
            await VerifyCurrentAsync(code);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
        }
        finally
        {
            _busy = false;
            if (!_done && !_lockedOut)
            {
                SetInputsEnabled(true);
            }
        }
    }

    private async Task FinishAsync(string message)
    {
        _done = true;
        if (_lockoutTimer is not null)
        {
            _lockoutTimer.Stop();
        }

        await DisplayAlert(Loc.T("set_060", "Код-пароль"), message, Loc.T("common_ok", "OK"));
        if (Navigation.NavigationStack.Count > 1)
        {
            await Navigation.PopAsync();
        }
    }

    private void RefreshLockoutState()
    {
        var remaining = AppLockService.GetLockoutRemaining();
        if (remaining > TimeSpan.Zero)
        {
            _lockedOut = true;
            SetInputsEnabled(false);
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

        if (!_busy && !_done)
        {
            SetInputsEnabled(true);
        }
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

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        if (_busy || _done)
        {
            return;
        }

        if (Navigation.NavigationStack.Count > 1)
        {
            await Navigation.PopAsync();
        }
    }
}
