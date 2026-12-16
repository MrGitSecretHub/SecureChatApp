using Microsoft.Maui.ApplicationModel.DataTransfer;
using QRCoder;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>QR-код с публичным ключом и отпечатком текущего пользователя.</summary>
public sealed class ContactQrPage : ContentPage
{
    private readonly AppSession _session = AppServices.Get<AppSession>();

    public ContactQrPage()
    {
        Title = "QR";
        var user = _session.User;
        var payload = new ContactQrPayload(
            _session.Username,
            user?.Id ?? string.Empty,
            user?.EncryptionPublicKey ?? string.Empty,
            user?.SigningPublicKey ?? string.Empty,
            _session.Fingerprint,
            _session.ServerUrl);

        var encoded = payload.Encode();
        View qrImage;
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(encoded, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data).GetGraphic(14);
            qrImage = new Image
            {
                Source = SafeImageSource.FromStream(() => new MemoryStream(png)),
                WidthRequest = 280,
                HeightRequest = 280,
                HorizontalOptions = LayoutOptions.Center
            };
        }
        catch
        {
            qrImage = new Label { Text = encoded, LineBreakMode = LineBreakMode.CharacterWrap };
        }

        var copy = new Button { Text = Loc.T("qr_copy", "Копировать код") };
        copy.Clicked += async (_, _) =>
        {
            await Clipboard.Default.SetTextAsync(encoded);
            await DisplayAlert(Loc.T("common_ok", "OK"),
                Loc.T("qr_copied", "QR-код скопирован текстом."), "OK");
        };

        var share = new Button { Text = Loc.T("qr_share", "Поделиться") };
        share.Clicked += async (_, _) =>
        {
            try
            {
                await Share.Default.RequestAsync(new ShareTextRequest
                {
                    Title = "SecureChat",
                    Text = encoded
                });
            }
            catch { }
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 14,
                Padding = 24,
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("qr_my_hint", "Покажите этот код собеседнику — он добавит вас в контакты и сверит отпечаток ключа."),
                        LineBreakMode = LineBreakMode.WordWrap
                    },
                    qrImage,
                    new Label
                    {
                        Text = _session.Username,
                        FontSize = 18,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalTextAlignment = TextAlignment.Center
                    },
                    new Label
                    {
                        Text = _session.Fingerprint,
                        FontSize = 11,
                        LineBreakMode = LineBreakMode.CharacterWrap,
                        HorizontalTextAlignment = TextAlignment.Center
                    },
                    copy,
                    share
                }
            }
        };
    }
}
