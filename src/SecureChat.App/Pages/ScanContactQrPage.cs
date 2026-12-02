using Microsoft.Maui.ApplicationModel;
using SecureChat.App.Services;
using SecureChat.Core.Crypto;
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;

namespace SecureChat.App.Pages;

/// <summary>Сканирование QR-кода контакта с проверкой отпечатка ключа.</summary>
public sealed class ScanContactQrPage : ContentPage
{
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly CameraBarcodeReaderView _camera = new();
    private bool _handled;

    // Сканирование камерой поддерживается только на Android;
    // на Windows доступна только генерация QR.
    private static bool ScanningSupported =>
#if ANDROID
        true;
#else
        false;
#endif

    public ScanContactQrPage()
    {
        Title = Loc.T("qr_scan", "Сканировать QR");

        if (!ScanningSupported)
        {
            Content = new VerticalStackLayout
            {
                Padding = 24,
                Spacing = 12,
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("qr_unsupported", "Сканирование QR доступно только на устройствах с камерой."),
                        LineBreakMode = LineBreakMode.WordWrap
                    }
                }
            };
            return;
        }

        _camera.Options = new BarcodeReaderOptions
        {
            Formats = BarcodeFormats.TwoDimensional,
            AutoRotate = true
        };
        _camera.BarcodesDetected += OnBarcodesDetected;

        Content = new Grid
        {
            Children =
            {
                _camera,
                new Label
                {
                    Text = Loc.T("qr_scan_hint", "Наведите камеру на QR-код собеседника"),
                    TextColor = Colors.White,
                    BackgroundColor = Color.FromArgb("#99000000"),
                    Padding = new Thickness(10, 6),
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Start,
                    Margin = new Thickness(0, 16, 0, 0)
                }
            }
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!ScanningSupported) return;
        try
        {
            await Permissions.RequestAsync<Permissions.Camera>();
        }
        catch { }
    }

    private void OnBarcodesDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        if (_handled) return;
        var raw = e.Results.FirstOrDefault()?.Value;
        if (string.IsNullOrWhiteSpace(raw)) return;
        _handled = true;
        _ = HandleAsync(raw);
    }

    private async Task HandleAsync(string raw)
    {
        if (!ContactQrPayload.TryDecode(raw, out var data))
        {
            await DisplayAlert(Loc.T("update_title", "Ошибка"),
                Loc.T("qr_invalid", "Это не QR-код контакта SecureChat."), "OK");
            await Navigation.PopAsync();
            return;
        }

        try
        {
            var profile = await AppServices.Get<ApiClient>().GetUserAsync(
                _session.ServerUrl, _session.Token!, data.Username);

            var actual = Fingerprint.Compute(profile.SigningPublicKey);
            if (!string.Equals(actual, data.Fingerprint, StringComparison.OrdinalIgnoreCase))
            {
                await DisplayAlert(Loc.T("update_title", "Ошибка"),
                    Loc.T("qr_mismatch", "Отпечаток ключа не совпадает. Не добавляйте такой контакт."),
                    "OK");
                await Navigation.PopAsync();
                return;
            }

            await AppServices.Get<ChatManager>().AddContactAsync(data.Username);
            await DisplayAlert(Loc.T("common_ok", "OK"),
                string.Format(Loc.T("qr_added_fmt", "Контакт {0} добавлен."), data.Username),
                "OK");
            await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("update_title", "Ошибка"), ex.Message, "OK");
            _handled = false;
        }
    }
}
