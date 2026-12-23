using QRCoder;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Экран нового устройства: показывает одноразовый QR и ждёт подтверждения
/// на уже авторизованном устройстве.
/// </summary>
public sealed class DevicePairingPage : ContentPage
{
    private readonly string _serverUrl;
    private readonly DevicePairingService _pairing = AppServices.Get<DevicePairingService>();
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();

    private readonly Image _qrImage = new()
    {
        WidthRequest = 280,
        HeightRequest = 280,
        HorizontalOptions = LayoutOptions.Center
    };
    private readonly Label _qrFallback = new()
    {
        IsVisible = false,
        FontSize = 10,
        LineBreakMode = LineBreakMode.CharacterWrap,
        HorizontalTextAlignment = TextAlignment.Center
    };
    private readonly Label _status = new()
    {
        FontSize = 14,
        HorizontalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.WordWrap
    };
    private readonly Label _countdown = new()
    {
        FontSize = 12,
        TextColor = Colors.Gray,
        HorizontalTextAlignment = TextAlignment.Center
    };
    private readonly Button _retryButton = new()
    {
        Text = Loc.T("pair_retry", "Создать новый QR"),
        IsVisible = false,
        HorizontalOptions = LayoutOptions.Center
    };
    private readonly Button _copyButton = new()
    {
        Text = Loc.T("qr_copy", "Копировать код"),
        HorizontalOptions = LayoutOptions.Center
    };
    private readonly ActivityIndicator _busy = new()
    {
        IsVisible = false,
        IsRunning = false,
        HorizontalOptions = LayoutOptions.Center
    };

    private DevicePairingSession? _pairSession;
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _completed;
    private bool _completing;

    public DevicePairingPage(string serverUrl)
    {
        _serverUrl = serverUrl;
        Title = Loc.T("pair_title", "Вход по QR");
        _copyButton.Clicked += OnCopyClicked;
        _retryButton.Clicked += OnRetryClicked;
        _status.Text = Loc.T("pair_creating", "Создание QR-кода…");

        var resources = Application.Current!.Resources;
        var cardStyle = resources["Card"] as Style;
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20, 28),
                Spacing = 12,
                MaximumWidthRequest = 520,
                HorizontalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("pair_new_device_hint",
                            "Откройте SecureChat на доверенном устройстве: Настройки → Устройства и сеансы → Привязать новое устройство. Отсканируйте этот QR-код."),
                        FontSize = 13,
                        LineBreakMode = LineBreakMode.WordWrap
                    },
                    new Border
                    {
                        Style = cardStyle,
                        Content = new VerticalStackLayout
                        {
                            Spacing = 10,
                            Children =
                            {
                                _qrImage,
                                _qrFallback,
                                _status,
                                _countdown,
                                _busy,
                                _retryButton,
                                _copyButton
                            }
                        }
                    },
                    new Label
                    {
                        Text = Loc.T("pair_security_note",
                            "Ключи и токен передаются только в зашифрованном виде (ECDH + AES-GCM). Сервер не может их прочитать. Никому не пересылайте QR-код."),
                        FontSize = 12,
                        TextColor = resources["TextMuted"] as Color ?? Colors.Gray,
                        LineBreakMode = LineBreakMode.WordWrap
                    }
                }
            }
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_started)
        {
            _started = true;
            _ = StartAsync();
        }
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        if (_completed || _completing)
        {
            return;
        }
        _cts?.Cancel();
        var session = _pairSession;
        _pairSession = null;
        if (session is not null)
        {
            await _pairing.CancelAsync(session);
        }
    }

    private async Task StartAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _completed = false;
        _completing = false;
        _qrImage.IsVisible = false;
        _qrFallback.IsVisible = false;
        _retryButton.IsVisible = false;
        _copyButton.IsVisible = false;
        _countdown.Text = string.Empty;
        _status.TextColor = Application.Current!.Resources["TextPrimary"] as Color ?? Colors.White;
        _status.Text = Loc.T("pair_creating", "Создание QR-кода…");
        _busy.IsVisible = true;
        _busy.IsRunning = true;

        try
        {
            var session = await _pairing.CreateNewDeviceSessionAsync(_serverUrl, _cts.Token);
            _pairSession = session;
            ShowQr(session.QrText);
            _qrImage.IsVisible = true;
            _copyButton.IsVisible = true;
            _status.Text = Loc.T("pair_waiting", "Ожидание подтверждения на доверенном устройстве…");
            _busy.IsRunning = false;
            _busy.IsVisible = false;
            await PollLoopAsync(session, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Страница закрыта.
        }
        catch (Exception ex)
        {
            _busy.IsRunning = false;
            _busy.IsVisible = false;
            ShowError(ex is ApiException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? Loc.T("pair_unsupported",
                    "Сервер не поддерживает вход по QR. Войдите по логину и паролю.")
                : ex.Message);
            _retryButton.IsVisible = true;
        }
    }

    private void ShowQr(string text)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data).GetGraphic(12);
            _qrImage.Source = SafeImageSource.FromStream(() => new MemoryStream(png));
            _qrFallback.IsVisible = false;
        }
        catch
        {
            _qrImage.IsVisible = false;
            _qrFallback.Text = text;
            _qrFallback.IsVisible = true;
        }
    }

    private async Task PollLoopAsync(DevicePairingSession session, CancellationToken token)
    {
        while (!token.IsCancellationRequested && !_completed)
        {
            UpdateCountdown(session.ExpiresAtUnixMs);
            var remaining = session.ExpiresAtUnixMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (remaining <= 0)
            {
                ShowExpired();
                return;
            }

            try
            {
                await Task.Delay(1000, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                var result = await _pairing.PollAsync(session, token);
                if (result.Status == DevicePairingPollStatus.Expired)
                {
                    ShowExpired();
                    return;
                }
                if (result.Status == DevicePairingPollStatus.Ready && result.Bundle is not null)
                {
                    await CompleteAsync(session, result);
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ApiException)
            {
                ShowExpired();
                return;
            }
            catch (Exception ex)
            {
                // Временный сетевой сбой — продолжаем опрос до истечения QR.
                _status.Text = string.Format(
                    Loc.T("pair_poll_retry", "Повторная проверка… {0}"), ex.Message);
            }
        }
    }

    private void UpdateCountdown(long expiresAtUnixMs)
    {
        var seconds = Math.Max(0,
            (int)Math.Ceiling((expiresAtUnixMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000d));
        _countdown.Text = string.Format(
            Loc.T("pair_expires_in", "QR действует ещё {0} с"), seconds);
    }

    private void ShowExpired()
    {
        if (_completed)
        {
            return;
        }
        _status.TextColor = Application.Current!.Resources["Danger"] as Color ?? Colors.IndianRed;
        _status.Text = Loc.T("pair_expired", "Срок действия QR истёк. Создайте новый код.");
        _countdown.Text = string.Empty;
        _copyButton.IsVisible = false;
        _retryButton.IsVisible = true;
        _qrImage.Opacity = 0.35;
    }

    private void ShowError(string message)
    {
        _status.TextColor = Application.Current!.Resources["Danger"] as Color ?? Colors.IndianRed;
        _status.Text = message;
    }

    private async Task CompleteAsync(DevicePairingSession session, DevicePairingPollResult result)
    {
        if (_completing || _completed || result.Bundle is null)
        {
            return;
        }
        _completing = true;
        _status.TextColor = Application.Current!.Resources["TextPrimary"] as Color ?? Colors.White;
        _status.Text = Loc.T("pair_completing", "Подтверждение получено. Завершаем вход…");
        _busy.IsVisible = true;
        _busy.IsRunning = true;
        try
        {
            await _pairing.CompleteNewDeviceAsync(session, result.Bundle, CancellationToken.None);
            _completed = true;
            _busy.IsRunning = false;
            _busy.IsVisible = false;

            if (!string.IsNullOrWhiteSpace(result.SasCode))
            {
                await DisplayAlert(
                    Loc.T("pair_success_title", "Устройство привязано"),
                    string.Format(Loc.T("pair_sas_fmt",
                        "Код сверки: {0}. Он должен совпадать с кодом на доверенном устройстве."),
                        result.SasCode),
                    "OK");
            }

            AppServices.Get<NotificationService>().Initialize();
            await _chatManager.StartAsync();
            if (await PrivacyStore.HasPasscodeAsync(AppServices.Get<SecretStore>()))
            {
                AppLockService.MarkLocked();
                App.SetRoot(new LockPage());
            }
            else
            {
                AppLockService.MarkUnlocked();
                App.SetRoot(App.CreateMainPage());
                _ = MessageNotificationActionService.TryFlushPendingAsync();
            }
            AppServices.Get<NotificationService>().EnsurePermission();
        }
        catch (Exception ex)
        {
            _completing = false;
            _busy.IsRunning = false;
            _busy.IsVisible = false;
            ShowError(ex.Message);
            _retryButton.IsVisible = true;
        }
    }

    private async void OnCopyClicked(object? sender, EventArgs e)
    {
        if (_pairSession is null)
        {
            return;
        }
        try
        {
            await Clipboard.Default.SetTextAsync(_pairSession.QrText);
            await DisplayAlert(
                Loc.T("qr_copy", "Копировать код"),
                Loc.T("qr_copied", "QR-код скопирован текстом."),
                "OK");
        }
        catch
        {
            // Буфер обмена недоступен.
        }
    }

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        _qrImage.Opacity = 1;
        await StartAsync();
    }
}
