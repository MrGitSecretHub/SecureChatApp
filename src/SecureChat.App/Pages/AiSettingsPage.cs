using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Настройки AI-ассистента: OpenAI-совместимый адрес, модель и ключ.</summary>
public sealed class AiSettingsPage : ContentPage
{
    private readonly AiSettingsService _settings = AppServices.Get<AiSettingsService>();
    private readonly Entry _baseUrl = new() { Placeholder = "https://api.openai.com/v1", Keyboard = Keyboard.Url };
    private readonly Entry _model = new() { Placeholder = "gpt-4o-mini" };
    private readonly Entry _apiKey = new() { Placeholder = "sk-…", IsPassword = true };

    public AiSettingsPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");

        var save = new Button { Text = Loc.T("common_save", "Сохранить") };
        save.Clicked += OnSaveClicked;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Padding = 20,
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("ai_settings_hint", "Укажите ключ OpenAI-совместимого API. Он хранится только на этом устройстве и не отправляется на сервер SecureChat."),
                        LineBreakMode = LineBreakMode.WordWrap
                    },
                    new Label { Text = Loc.T("ai_base_url", "Адрес API") },
                    _baseUrl,
                    new Label { Text = Loc.T("ai_model", "Модель") },
                    _model,
                    new Label { Text = Loc.T("ai_api_key", "API-ключ") },
                    _apiKey,
                    save
                }
            }
        };

        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _baseUrl.Text = _settings.BaseUrl;
        _model.Text = _settings.Model;
        _apiKey.Text = await _settings.GetApiKeyAsync() ?? string.Empty;
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        _settings.BaseUrl = _baseUrl.Text ?? string.Empty;
        _settings.Model = _model.Text ?? string.Empty;
        await _settings.SetApiKeyAsync(_apiKey.Text ?? string.Empty);
        await DisplayAlert(Loc.T("common_ok", "OK"),
            Loc.T("ai_saved", "Настройки ИИ сохранены."), "OK");
    }
}
