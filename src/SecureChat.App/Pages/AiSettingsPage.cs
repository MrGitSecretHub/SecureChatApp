using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Настройки AI: провайдер, ключ и модель из списка доступных моделей.</summary>
public sealed class AiSettingsPage : ContentPage
{
    private readonly AiSettingsService _settings = AppServices.Get<AiSettingsService>();
    private readonly AiService _ai = AppServices.Get<AiService>();
    private readonly SearchSettingsService _search = AppServices.Get<SearchSettingsService>();
    private readonly Picker _provider = new() { Title = Loc.T("ai_provider", "Провайдер") };
    private readonly Entry _baseUrl = new() { Placeholder = Loc.T("ai_base_url", "Адрес API"), IsSpellCheckEnabled = false };
    private readonly Entry _apiKey = new() { Placeholder = "sk-…", IsPassword = true };
    private readonly Picker _model = new() { Title = Loc.T("ai_model", "Модель") };
    private readonly Entry _modelEntry = new() { Placeholder = Loc.T("ai_model_manual", "Модель (можно ввести вручную)"), IsSpellCheckEnabled = false };
    private readonly Entry _gigaId = new() { Placeholder = "Client ID", IsSpellCheckEnabled = false };
    private readonly Entry _gigaSecret = new() { Placeholder = "Client Secret", IsPassword = true };
    private readonly Picker _gigaScope = new() { Title = Loc.T("ai_gigachat_scope", "Тип доступа") };
    private readonly VerticalStackLayout _gigaBox;
    private readonly Entry _yaLogin = new() { Placeholder = Loc.T("search_yandex_login", "Логин Яндекс Поиск API"), IsSpellCheckEnabled = false };
    private readonly Entry _yaKey = new() { Placeholder = Loc.T("search_yandex_key", "Ключ Яндекс Поиск API"), IsPassword = true };
    private readonly Entry _yaEndpoint = new() { Placeholder = "https://yandex.com/search/xml", IsSpellCheckEnabled = false };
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

        _gigaScope.Items.Add("GIGACHAT_API_PERS");
        _gigaScope.Items.Add("GIGACHAT_API_CORP");
        _gigaScope.SelectedIndex = 0;
        _gigaBox = new VerticalStackLayout
        {
            IsVisible = false,
            Spacing = 6,
            Children =
            {
                new Label { Text = Loc.T("ai_gigachat_credentials", "GigaChat (Сбер): OAuth-доступ"), FontAttributes = FontAttributes.Bold },
                new Label
                {
                    Text = Loc.T("ai_gigachat_scope_hint", "Требуется корневой сертификат Минцифры РФ. Тип доступа: PERS для физических лиц, CORP для организации."),
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap,
                    TextColor = (Color)Application.Current!.Resources["TextMuted"]
                },
                _gigaId,
                _gigaSecret,
                _gigaScope
            }
        };
        var yaBox = new VerticalStackLayout
        {
            Spacing = 6,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                new Label { Text = Loc.T("search_yandex_title", "Яндекс Поиск API (веб-поиск ИИ)"), FontAttributes = FontAttributes.Bold },
                new Label
                {
                    Text = Loc.T("search_yandex_hint", "Необязательно: официальный XML API Яндекса. Без ключа используется поиск Яндекс HTML и Википедия."),
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap,
                    TextColor = (Color)Application.Current!.Resources["TextMuted"]
                },
                _yaLogin,
                _yaKey,
                _yaEndpoint
            }
        };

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
                    _gigaBox,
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
                    yaBox,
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
        var isGiga = _settings.Provider.Code == "gigachat";
        _gigaBox.IsVisible = isGiga;
        _apiKey.IsVisible = !isGiga && _settings.Provider.NeedsKey;
        if (isGiga)
        {
            _gigaId.Text = await _settings.GetGigaClientIdAsync() ?? string.Empty;
            _gigaSecret.Text = await _settings.GetGigaClientSecretAsync() ?? string.Empty;
            _gigaScope.SelectedIndex = _settings.GigaChatScope == "GIGACHAT_API_CORP" ? 1 : 0;
        }
        _yaLogin.Text = _search.Login;
        _yaKey.Text = await _search.GetApiKeyAsync() ?? string.Empty;
        _yaEndpoint.Text = _search.Endpoint;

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
        var isGiga = selected.Code == "gigachat";
        _gigaBox.IsVisible = isGiga;
        _apiKey.IsVisible = !isGiga && selected.NeedsKey;
        _apiKey.Text = await _settings.GetApiKeyAsync(selected.Code) ?? string.Empty;
        if (isGiga)
        {
            _gigaId.Text = await _settings.GetGigaClientIdAsync() ?? string.Empty;
            _gigaSecret.Text = await _settings.GetGigaClientSecretAsync() ?? string.Empty;
            _gigaScope.SelectedIndex = _settings.GigaChatScope == "GIGACHAT_API_CORP" ? 1 : 0;
        }
        _baseUrl.Text = _settings.BaseUrl;
        _model.Items.Clear();
        _model.SelectedIndex = -1;
        _modelEntry.Text = selected.DefaultModel;
    }


    private async Task SaveCredentialsAsync(string providerCode)
    {
        if (providerCode == "gigachat")
        {
            await _settings.SetGigaClientIdAsync(_gigaId.Text);
            await _settings.SetGigaClientSecretAsync(_gigaSecret.Text);
            _settings.GigaChatScope = _gigaScope.SelectedIndex == 1 ? "GIGACHAT_API_CORP" : "GIGACHAT_API_PERS";
            await _settings.ClearGigaTokenAsync();
        }
        else
        {
            await _settings.SetApiKeyAsync(_apiKey.Text ?? string.Empty, providerCode);
        }

        _search.Login = _yaLogin.Text ?? string.Empty;
        _search.Endpoint = _yaEndpoint.Text ?? string.Empty;
        await _search.SetApiKeyAsync(_yaKey.Text);
    }

    private async void OnLoadModelsClicked(object? sender, EventArgs e)
    {
        var selected = AiProviders.All[_provider.SelectedIndex];
        _settings.ProviderCode = selected.Code;
        await SaveCredentialsAsync(selected.Code);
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
        await SaveCredentialsAsync(selected.Code);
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
