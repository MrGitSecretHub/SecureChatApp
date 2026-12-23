using System.Collections.ObjectModel;
using Microsoft.Maui.Dispatching;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Локальный сейф: заметки, пароли и файлы под PIN-кодом.</summary>
public partial class VaultPage : ContentPage
{
    private const int MaxFileBytes = 10 * 1024 * 1024;

    private readonly VaultService _vault = AppServices.Get<VaultService>();
    private readonly SecretStore _secrets = AppServices.Get<SecretStore>();
    private readonly ObservableCollection<VaultItemVm> _items = new();

    private string _pin = string.Empty;
    private bool _busy;
    private bool _lockedOut;
    private bool _unlocked;
    private bool _screenshotProtection;
    private bool _backgroundSubscribed;
    private IDispatcherTimer? _lockoutTimer;

    public VaultPage()
    {
        InitializeComponent();
        ItemsView.ItemsSource = _items;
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

        if (!_backgroundSubscribed)
        {
            _backgroundSubscribed = true;
            AppLifecycle.EnteredBackground += OnEnteredBackground;
        }

        if (_unlocked)
        {
            await ShowListAsync();
            return;
        }

        try
        {
            if (!await PrivacyStore.HasPasscodeAsync(_secrets))
            {
                ShowNoPin();
                return;
            }
        }
        catch
        {
            ShowNoPin();
            return;
        }

        ShowGate();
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

        _vault.ClearCache();
        if (_backgroundSubscribed)
        {
            _backgroundSubscribed = false;
            AppLifecycle.EnteredBackground -= OnEnteredBackground;
        }
    }

    private void OnEnteredBackground()
    {
        MainThread.BeginInvokeOnMainThread(LockVault);
    }

    private void LockVault()
    {
        _unlocked = false;
        _pin = string.Empty;
        Dots.SetCount(0);
        _vault.ClearCache();
        _items.Clear();
        if (!_backgroundSubscribed)
        {
            return;
        }

        _ = CheckPinAndShowGateAsync();
    }

    private async Task CheckPinAndShowGateAsync()
    {
        try
        {
            if (!await PrivacyStore.HasPasscodeAsync(_secrets))
            {
                ShowNoPin();
                return;
            }
        }
        catch
        {
            ShowNoPin();
            return;
        }

        ShowGate();
    }

    private void ShowNoPin()
    {
        NoPinPanel.IsVisible = true;
        GatePanel.IsVisible = false;
        ListPanel.IsVisible = false;
    }

    private void ShowGate()
    {
        NoPinPanel.IsVisible = false;
        ListPanel.IsVisible = false;
        GatePanel.IsVisible = true;
        _pin = string.Empty;
        Dots.SetCount(0);
        ErrorLabel.IsVisible = false;
        LegacyEntry.Text = string.Empty;
        Keypad.IsVisible = true;
        LegacyStack.IsVisible = false;
        _ = RefreshLegacyButtonAsync();
        RefreshLockoutState();
    }

    private async Task ShowListAsync()
    {
        NoPinPanel.IsVisible = false;
        GatePanel.IsVisible = false;
        ListPanel.IsVisible = true;
        await RefreshListAsync();
    }

    private async void OnSetPinClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new PinPage(PinPageMode.Setup));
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
                await UnlockVaultAsync();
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
                await UnlockVaultAsync();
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

    private async Task UnlockVaultAsync()
    {
        _unlocked = true;
        _pin = string.Empty;
        Dots.SetCount(0);
        _lockoutTimer?.Stop();
        await ShowListAsync();
    }

    private async Task RefreshListAsync()
    {
        try
        {
            var items = await _vault.GetItemsAsync();
            _items.Clear();
            foreach (var item in items)
            {
                _items.Add(VaultItemVm.From(item));
            }

            EmptyLabel.IsVisible = _items.Count == 0;
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnAddNoteClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new VaultItemPage(
            VaultItemTypes.Note,
            onBackgroundLock: () => _unlocked = false));

    private async void OnAddPasswordClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new VaultItemPage(
            VaultItemTypes.Password,
            onBackgroundLock: () => _unlocked = false));

    private async void OnAddFileClicked(object? sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = Loc.T("vault_add_file", "Файл")
            });
            if (file is null)
            {
                return;
            }

            await using var stream = await file.OpenReadAsync();
            var bytes = await ReadLimitedAsync(stream, MaxFileBytes);
            if (bytes is null)
            {
                await DisplayAlert(
                    Loc.T("vault_title", "Сейф"),
                    Loc.T("vault_file_too_large", "Файл больше 10 МБ."),
                    "OK");
                return;
            }

            await _vault.SaveItemAsync(new VaultItem
            {
                Type = VaultItemTypes.File,
                Title = file.FileName,
                FileName = file.FileName,
                ContentType = file.ContentType ?? "application/octet-stream",
                FileBase64 = Convert.ToBase64String(bytes),
                Size = bytes.LongLength
            });
            await RefreshListAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private static async Task<byte[]?> ReadLimitedAsync(Stream stream, int limit)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
            {
                break;
            }

            if (memory.Length + read > limit)
            {
                return null;
            }

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    private async void OnItemSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not VaultItemVm vm)
        {
            return;
        }

        ItemsView.SelectedItem = null;
        await Navigation.PushAsync(new VaultItemPage(
            vm.Item.Type,
            vm.Item.Id,
            onBackgroundLock: () => _unlocked = false));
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

public sealed class VaultItemVm
{
    public required VaultItem Item { get; init; }
    public string Icon => Item.Type switch
    {
        VaultItemTypes.Password => "🔑",
        VaultItemTypes.File => "📎",
        _ => "📝"
    };

    public string IconSource => Item.Type switch
    {
        VaultItemTypes.Password => "set_key.png",
        VaultItemTypes.File => "icon_file_light.png",
        _ => "icon_note_light.png"
    };

    public string Title => string.IsNullOrWhiteSpace(Item.Title)
        ? Loc.T("vault_untitled", "Без названия")
        : Item.Title;

    public string Subtitle => Item.Type switch
    {
        VaultItemTypes.Password => string.IsNullOrWhiteSpace(Item.Login)
            ? (string.IsNullOrWhiteSpace(Item.Url) ? "••••••••" : Item.Url)
            : Item.Login,
        VaultItemTypes.File => $"{Item.FileName} · {FormatSize(Item.Size)}",
        _ => FirstLine(Item.Text)
    };

    public static VaultItemVm From(VaultItem item) => new() { Item = item };

    private static string FirstLine(string text)
    {
        var line = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return line.Length <= 80 ? line : line[..80] + "…";
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} КБ",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} МБ"
    };
}
