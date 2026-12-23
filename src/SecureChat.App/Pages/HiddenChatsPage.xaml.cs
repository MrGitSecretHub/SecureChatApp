using Microsoft.Maui.Dispatching;
using SecureChat.App.Services;
using SecureChat.App.Views;

namespace SecureChat.App.Pages;

/// <summary>
/// Скрытые чаты: список открывается только после ввода PIN-кода.
/// </summary>
public partial class HiddenChatsPage : ContentPage
{
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly SecretStore _secrets = AppServices.Get<SecretStore>();
    private readonly Func<string, Task>? _openChatAsync;

    private string _pin = string.Empty;
    private bool _busy;
    private bool _lockedOut;
    private bool _unlocked;
    private bool _screenshotProtection;
    private IDispatcherTimer? _lockoutTimer;

    public HiddenChatsPage(Func<string, Task>? openChatAsync = null)
    {
        _openChatAsync = openChatAsync;
        InitializeComponent();
        Dots.SetCount(0);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_screenshotProtection)
        {
            _screenshotProtection = true;
            ScreenshotProtection.Enable();
        }

        try
        {
            if (!await PrivacyStore.HasPasscodeAsync(_secrets))
            {
                // PIN выключен — скрытые чаты больше не могут быть скрытыми.
                await _chatManager.UnhideAllConversationsAsync();
                if (Navigation.NavigationStack.Count > 1)
                {
                    await Navigation.PopAsync();
                }

                return;
            }
        }
        catch
        {
            // Если проверка не удалась, покажем обычный PIN-запрос.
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
        _lockoutTimer?.Stop();
        if (_screenshotProtection)
        {
            _screenshotProtection = false;
            ScreenshotProtection.Disable();
        }
    }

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
                await UnlockGateAsync();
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
                await UnlockGateAsync();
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

    private async Task UnlockGateAsync()
    {
        _unlocked = true;
        _pin = string.Empty;
        Dots.SetCount(0);
        _lockoutTimer?.Stop();
        GatePanel.IsVisible = false;
        ListPanel.IsVisible = true;
        await LoadListAsync();
    }

    private async Task LoadListAsync()
    {
        var hidden = await _chatManager.GetHiddenConversationsAsync();
        var items = hidden.Select(ConversationVm.From).ToList();
        HiddenListView.ItemsSource = items;
        EmptyLabel.IsVisible = items.Count == 0;
    }

    private async void OnHiddenChatSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not ConversationVm vm)
        {
            return;
        }

        HiddenListView.SelectedItem = null;
        try
        {
            if (_openChatAsync is not null)
            {
                await _openChatAsync(vm.Username);
                return;
            }

            if (Navigation.NavigationStack.Count > 1)
            {
                await Navigation.PopAsync();
            }

            await Navigation.PushAsync(new ChatPage(vm.Username));
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnUnhideClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string username } ||
            string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        await _chatManager.SetConversationHiddenAsync(username, false);
        await LoadListAsync();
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
}
