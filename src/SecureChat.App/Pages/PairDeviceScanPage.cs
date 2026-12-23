using Microsoft.Maui.ApplicationModel;
using SecureChat.App.Services;
using SecureChat.Core.Contracts;
#if ANDROID
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;
#endif

namespace SecureChat.App.Pages;

/// <summary>
/// Доверенное (уже авторизованное) устройство: сканирует QR нового устройства,
/// шифрует ключи идентичности и токен новой сессии.
/// </summary>
public sealed class PairDeviceScanPage : ContentPage
{
    private readonly DevicePairingService _pairing = AppServices.Get<DevicePairingService>();
    private readonly Entry _codeEntry = new()
    {
        Placeholder = "securechat:pair:...",
        IsSpellCheckEnabled = false,
        FontSize = 11
    };
    private readonly Label _status = new()
    {
        FontSize = 13,
        LineBreakMode = LineBreakMode.WordWrap,
        IsVisible = false
    };
    private readonly ActivityIndicator _busy = new()
    {
        IsRunning = false,
        IsVisible = false,
        HorizontalOptions = LayoutOptions.Center
    };
#if ANDROID
    private readonly CameraBarcodeReaderView? _camera;
#endif
    private bool _handled;

    public PairDeviceScanPage()
    {
        Title = Loc.T("pair_scan_title", "Привязать новое устройство");
        var confirmButton = new Button
        {
            Text = Loc.T("pair_scan_confirm", "Подтвердить код"),
            HorizontalOptions = LayoutOptions.Center
        };
        confirmButton.Clicked += async (_, _) => await HandleRawAsync(_codeEntry.Text ?? string.Empty);
        var resources = Application.Current!.Resources;
        var cardStyle = resources["Card"] as Style;
        var content = new VerticalStackLayout
        {
            Padding = new Thickness(18, 14, 18, 28),
            Spacing = 12,
            MaximumWidthRequest = 620,
            HorizontalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = Loc.T("pair_scan_hint",
                        "На новом устройстве откройте экран «Войти по QR» и отсканируйте показанный код. Проверьте название устройства перед подтверждением."),
                    FontSize = 13,
                    LineBreakMode = LineBreakMode.WordWrap
                }
            }
        };

#if ANDROID
        _camera = new CameraBarcodeReaderView
        {
            HeightRequest = 300,
            HorizontalOptions = LayoutOptions.Fill
        };
        _camera.Options = new BarcodeReaderOptions
        {
            Formats = BarcodeFormats.TwoDimensional,
            AutoRotate = true
        };
        _camera.BarcodesDetected += OnBarcodesDetected;
        content.Children.Add(new Border
        {
            Style = cardStyle,
            Padding = 0,
            Content = _camera
        });
        content.Children.Add(new Label
        {
            Text = Loc.T("pair_scan_or_paste", "Или вставьте код из QR-кода вручную:"),
            FontSize = 12,
            TextColor = resources["TextMuted"] as Color ?? Colors.Gray
        });
#endif
        content.Children.Add(_codeEntry);
        content.Children.Add(confirmButton);
        content.Children.Add(_busy);
        content.Children.Add(_status);
        Content = new ScrollView { Content = content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        try
        {
            await Permissions.RequestAsync<Permissions.Camera>();
        }
        catch
        {
            // Ручной ввод остаётся доступным.
        }
#endif
    }

#if ANDROID
    private void OnBarcodesDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        if (_handled)
        {
            return;
        }
        var raw = e.Results.FirstOrDefault()?.Value;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }
        _handled = true;
        _ = HandleRawAsync(raw);
    }
#endif

    private async Task HandleRawAsync(string raw)
    {
        if (_busy.IsRunning)
        {
            return;
        }
        _handled = true;
        _status.IsVisible = false;
        _busy.IsVisible = true;
        _busy.IsRunning = true;
        try
        {
            var payload = DevicePairingQrPayload.TryDecode(raw.Trim());
            if (payload is null)
            {
                await ShowErrorAsync(Loc.T("pair_invalid_qr",
                    "Это не QR-код привязки SecureChat."));
                return;
            }

            var info = await _pairing.LoadScanInfoAsync(payload);
            if (!string.Equals(info.Status, "pending", StringComparison.OrdinalIgnoreCase))
            {
                await ShowErrorAsync(Loc.T("pair_not_pending",
                    "Этот запрос уже обработан или устарел. Покажите новый QR на новом устройстве."));
                return;
            }
            if (info.ExpiresAtUnixMs > 0 &&
                info.ExpiresAtUnixMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            {
                await ShowErrorAsync(Loc.T("pair_expired", "Срок действия QR истёк. Создайте новый код."));
                return;
            }

            var deviceName = string.IsNullOrWhiteSpace(info.DeviceName)
                ? Loc.T("sessions_unknown_device", "Неизвестное устройство")
                : info.DeviceName;
            var details = string.Join(" • ", new[]
            {
                deviceName,
                info.Platform,
                string.IsNullOrWhiteSpace(info.AppVersion) ? null : "v" + info.AppVersion.TrimStart('v', 'V')
            }.Where(part => !string.IsNullOrWhiteSpace(part)));

            var confirmed = await DisplayAlert(
                Loc.T("pair_approve_title", "Подключить новое устройство?"),
                string.Format(Loc.T("pair_approve_body",
                    "Новое устройство: {0}.\n\nОно получит ваши ключи шифрования и доступ к аккаунту {1}. Подтверждайте только если это ваше устройство."),
                    details, AppServices.Get<AppSession>().Username),
                Loc.T("pair_approve_button", "Подтвердить"),
                Loc.T("common_cancel", "Отмена"));
            if (!confirmed)
            {
                _handled = false;
                return;
            }

            _busy.IsVisible = true;
            _busy.IsRunning = true;
            var result = await _pairing.ApproveAsync(payload);
            _busy.IsRunning = false;
            _busy.IsVisible = false;
            _codeEntry.Text = string.Empty;
            await DisplayAlert(
                Loc.T("pair_success_title", "Устройство привязано"),
                string.Format(Loc.T("pair_sas_fmt",
                    "Код сверки: {0}. Он должен совпадать с кодом на доверенном устройстве."),
                    result.SasCode),
                "OK");
            await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
        }
        finally
        {
            _busy.IsRunning = false;
            _busy.IsVisible = false;
        }
    }

    private async Task ShowErrorAsync(string message)
    {
        _status.Text = message;
        _status.TextColor = Application.Current!.Resources["Danger"] as Color ?? Colors.IndianRed;
        _status.IsVisible = true;
        _handled = false;
        await Task.CompletedTask;
    }
}
