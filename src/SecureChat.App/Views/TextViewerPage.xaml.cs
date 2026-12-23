using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>
/// Просмотр одноразового текстового сообщения. Текст живёт только на этой
/// странице в памяти; после открытия сообщение удаляется у обеих сторон.
/// </summary>
public partial class TextViewerPage : ContentPage
{
    private bool _screenshotProtection;
    private bool _closing;

    public TextViewerPage(string messageText)
    {
        InitializeComponent();
        MessageText = messageText;
        Title = Loc.T("view_once_text_title", "Одноразовое сообщение");
        BindingContext = this;
    }

    public string MessageText { get; }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_screenshotProtection)
        {
            _screenshotProtection = true;
            ScreenshotProtection.Enable();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_screenshotProtection)
        {
            _screenshotProtection = false;
            ScreenshotProtection.Disable();
        }
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        await Navigation.PopAsync();
    }
}
