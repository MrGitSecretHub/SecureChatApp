using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Настройки AI: провайдер, ключ и модель из списка доступных моделей.</summary>
public sealed class AiSettingsPage : ContentPage
{
    private readonly AiSettingsService _settings = AppServices.Get<AiSettingsService>();
    private readonly AiService _ai = AppServices.Get<AiService>();
    private readonly Picker _provider = new() { Title = Loc.T("ai_provider", "Провайдер") };
    private readonly Entry _baseUrl = new() { Placeholder = Loc.T("ai_base_url", "Адрес API"), IsSpellCheckEnabled = false };
    private readonly Entry _apiKey = new() { Placeholder = "sk-…", IsPassword = true };
    private readonly Picker _model = new() { Title = Loc.T("ai_model", "Модель") };
    private readonly Entry _modelEntry = new() { Placeholder = Loc.T("ai_model_manual", "Модель (можно ввести вручную)"), IsSpellCheckEnabled = false };
    private readonly Button _loadModels = new() { Text = Loc.T("ai_load_models", "Загрузить модели") };
    private readonly Button _save = new() { Text = Loc.T("common_save", "Сохранить") };

    public AiSettingsPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");

        foreach (var provider in AiProviders.All)
        {
            _provider.Items.Add(provider.Display);
        }
        _provider.SelectedIndex = Math.Max(0,
            AiProviders.All.ToList().FindIndex(item => item.Code == _settings.ProviderCode));
        _provider.SelectedIndexChanged += OnProviderChanged;
        _model.SelectedIndexChanged += (_, _) =>
        {
            if (_model.SelectedItem is string picked && !string.IsNullOrWhiteSpace(picked))
            {
                _modelEntry.Text = picked;
            }
        };

        _loadModels.Clicked += OnLoadModelsClicked;
        _save.Clicked += OnSaveClicked;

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
                        Text = Loc.T("ai_settings_hint", "Выберите провайдера, введите ключ и загрузите список моделей. Ключ хранится только на устройстве."),
                        LineBreakMode = LineBreakMode.WordWrap
                    },
                    new Label { Text = Loc.T("ai_provider", "Провайдер") },
                    _provider,
                    new Label { Text = Loc.T("ai_base_url", "Адрес API") },
                    _baseUrl,
                    new Label { Text = Loc.T("ai_api_key", "API-ключ") },
                    _apiKey,
                    new Label
                    {
                        Text = Loc.T("ai_keys_per_provider", "Ключ сохраняется отдельно для каждого провайдера и не теряется при переключении."),
                        FontSize = 12,
                        LineBreakMode = LineBreakMode.WordWrap,
                        TextColor = (Color)Application.Current!.Resources["TextMuted"]
                    },
                    _loadModels,
                    new Label { Text = Loc.T("ai_model", "Модель") },
                    _model,
                    _modelEntry,
                    _save
                }
            }
        };

        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var key = await _settings.GetApiKeyAsync() ?? string.Empty;
        _apiKey.Text = key;
        _apiKey.IsVisible = _settings.Provider.NeedsKey;
        _baseUrl.Text = _settings.BaseUrl;

        var saved = _settings.Model;
        _modelEntry.Text = saved;
        if (!string.IsNullOrWhiteSpace(saved) && !_model.Items.Contains(saved))
        {
            _model.Items.Add(saved);
        }
        if (_model.Items.Contains(saved))
        {
            _model.SelectedItem = saved;
        }
    }

    private async void OnProviderChanged(object? sender, EventArgs e)
    {
        if (_provider.SelectedIndex < 0 || _provider.SelectedIndex >= AiProviders.All.Count) return;
        var selected = AiProviders.All[_provider.SelectedIndex];
        _settings.ProviderCode = selected.Code;
        _apiKey.IsVisible = selected.NeedsKey;
        _apiKey.Text = await _settings.GetApiKeyAsync(selected.Code) ?? string.Empty;
        _baseUrl.Text = _settings.BaseUrl;
        _model.Items.Clear();
        _model.SelectedIndex = -1;
        _modelEntry.Text = selected.DefaultModel;
    }

    private async void OnLoadModelsClicked(object? sender, EventArgs e)
    {
        var selected = AiProviders.All[_provider.SelectedIndex];
        _settings.ProviderCode = selected.Code;
        await _settings.SetApiKeyAsync(_apiKey.Text ?? string.Empty, selected.Code);
        await _settings.SetBaseUrlAsync(_baseUrl.Text, selected.Code);

        _loadModels.IsEnabled = false;
        try
        {
            var models = await _ai.GetModelsAsync();
            _model.Items.Clear();
            foreach (var model in models.Take(300)) _model.Items.Add(model);
            if (_model.Items.Count > 0)
            {
                var saved = _settings.Model;
                _model.SelectedIndex = _model.Items.Contains(saved)
                    ? _model.Items.IndexOf(saved)
                    : 0;
                _settings.Model = (string)_model.SelectedItem;
                _modelEntry.Text = _settings.Model;
            }
            await DisplayAlert(Loc.T("common_ok", "OK"),
                string.Format(Loc.T("ai_models_loaded_fmt", "Загружено моделей: {0}"), models.Count),
                "OK");
        }
        catch (Exception ex)
        {
            // Некоторые провайдеры не поддерживают /models — используем
            // предустановленную модель вместо ручного ввода.
            _model.Items.Clear();
            var fallback = selected.DefaultModel;
            _model.Items.Add(fallback);
            _model.SelectedIndex = 0;
            _settings.Model = fallback;
            _modelEntry.Text = fallback;
            await DisplayAlert(Loc.T("common_error", "Ошибка"),
                ex.Message + Environment.NewLine +
                string.Format(Loc.T("ai_default_model_used", "Использована модель по умолчанию: {0}"), fallback),
                "OK");
        }
        finally
        {
            _loadModels.IsEnabled = true;
        }
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        var selected = AiProviders.All[_provider.SelectedIndex];
        _settings.ProviderCode = selected.Code;
        await _settings.SetApiKeyAsync(_apiKey.Text ?? string.Empty, selected.Code);
        await _settings.SetBaseUrlAsync(_baseUrl.Text, selected.Code);
        var model = _modelEntry.Text?.Trim();
        if (string.IsNullOrWhiteSpace(model) && _model.SelectedItem is string picked)
        {
            model = picked;
        }
        if (!string.IsNullOrWhiteSpace(model))
        {
            _settings.Model = model;
        }
        await DisplayAlert(Loc.T("common_ok", "OK"),
            Loc.T("ai_saved", "Настройки ИИ сохранены."), "OK");
    }
}
