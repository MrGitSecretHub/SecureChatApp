using SecureChat.App.Services;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net;
using System.Text.RegularExpressions;

namespace SecureChat.App.Pages;

public partial class SettingsPage : ContentPage
{
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly AccountService _account = AppServices.Get<AccountService>();
    private readonly ChatManager _chatManager = AppServices.Get<ChatManager>();
    private readonly ApiClient _apiClient = AppServices.Get<ApiClient>();
    private readonly LocalStore _localStore = AppServices.Get<LocalStore>();
    private readonly KeyBackupService _keyBackup = AppServices.Get<KeyBackupService>();
    private readonly HistorySyncService _historySync = AppServices.Get<HistorySyncService>();
    private readonly WallpaperService _wallpapers = AppServices.Get<WallpaperService>();
    private readonly LocalizationService _localization = AppServices.Get<LocalizationService>();
    private readonly TranslationSettingsService _translate = AppServices.Get<TranslationSettingsService>();
    private readonly SessionStore _sessionStore = AppServices.Get<SessionStore>();
    private readonly UpdateService _updates = AppServices.Get<UpdateService>();
    private readonly GitHubStarService _stars = AppServices.Get<GitHubStarService>();
    private bool _versionSubscribed;

    private string _coverBase64 = string.Empty;

    /// <summary>Черновик аватара: уходит на сервер только по кнопке «Сохранить».</summary>
    private string _draftAvatarBase64 = string.Empty;

    private readonly SemaphoreSlim _profileSaveLock = new(1, 1);

    private static readonly (string Key, string Fallback, long Ms)[] StatusDurations =
    {
        ("profile_duration_forever", "Не истекает", 0),
        ("profile_duration_hour", "1 час", 3_600_000),
        ("profile_duration_day", "1 день", 86_400_000),
        ("profile_duration_week", "1 неделя", 604_800_000)
    };
    private bool _fullyInitialized;
    private bool _syncHasBackup;
    private static readonly ConcurrentDictionary<string, ImageSource> AvatarImageCache = new(StringComparer.Ordinal);
    private bool _showAllThemes;
    private bool _initializing;
    private bool _tcpTunnelInitialized;
    private bool _proxyInitialized;
    private readonly ObservableCollection<ThemeTileVm> _themeItems = new();
    private static readonly Regex TagPattern =
        new("^[A-Za-z0-9_]{3,32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public SettingsPage()
    {
        InitializeComponent();
        AttachPrivacyToggles();
        AttachSfuStatus();
    }

    private void AttachSfuStatus()
    {
        if (SectionServer.Content is not VerticalStackLayout stack)
        {
            return;
        }

        var button = new Button
        {
            Text = Loc.T("settings_sfu_check", "Проверить SFU"),
            HorizontalOptions = LayoutOptions.Start
        };
        try
        {
            button.Style = CheckUpdateButton.Style;
        }
        catch
        {
            // Стиль не критичен.
        }

        var status = new Label
        {
            Text = string.Empty,
            IsVisible = false,
            LineBreakMode = LineBreakMode.WordWrap
        };
        status.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        button.Clicked += async (_, _) =>
        {
            if (!button.IsEnabled)
            {
                return;
            }
            button.IsEnabled = false;
            status.IsVisible = true;
            status.Text = Loc.T("settings_sfu_checking", "Проверка SFU…");
            try
            {
                var token = _session.Token;
                if (string.IsNullOrWhiteSpace(token))
                {
                    status.Text = Loc.T("uc_052", "Нет соединения с сервером.");
                    return;
                }

                var metrics = await _apiClient.GetSfuMetricsAsync(_session.ServerUrl, token);
                if (metrics is null)
                {
                    status.Text = Loc.T("settings_sfu_not_configured", "SFU не настроен на сервере.");
                    return;
                }
                if (!metrics.Configured)
                {
                    status.Text = Loc.T("settings_sfu_not_configured", "SFU не настроен на сервере.");
                    return;
                }
                if (!metrics.Reachable)
                {
                    status.Text = string.Format(
                        Loc.T("settings_sfu_unreachable_fmt", "SFU недоступен: {0}"),
                        metrics.Error ?? Loc.T("common_error", "Ошибка"));
                    return;
                }

                status.Text = string.Format(
                    Loc.T(
                        "settings_sfu_status_fmt",
                        "SFU: доступен · комнат: {0}, участников: {1}, записей: {2} · {3} мс"),
                    metrics.ActiveRooms,
                    metrics.ActiveParticipants,
                    metrics.RecordingRooms,
                    metrics.LatencyMs);
            }
            catch (Exception ex)
            {
                status.Text = string.Format(
                    Loc.T("settings_sfu_unreachable_fmt", "SFU недоступен: {0}"),
                    ex.Message);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };

        stack.Children.Add(button);
        stack.Children.Add(status);
    }

    private void AttachPrivacyToggles()
    {
        if (SectionPrivacy.Content is not VerticalStackLayout stack) return;
        var notifications = AppServices.Get<NotificationService>();
        stack.Children.Add(BuildPrivacySwitchRow(
            Loc.T("settings_private_notifications", "Скрывать текст в уведомлениях"),
            Loc.T("settings_private_notifications_hint", "В уведомлениях будет только «Новое сообщение»."),
            NotificationService.IsPrivateNotificationMode,
            value => notifications.SetPrivateNotificationMode(value)));
        stack.Children.Add(BuildPrivacySwitchRow(
            Loc.T("settings_screen_protection", "Защита от скриншотов"),
            Loc.T("settings_screen_protection_hint", "Запрещает скриншоты и запись экрана приложения."),
            ScreenshotProtection.IsGlobalProtectionEnabled,
            value => ScreenshotProtection.SetGlobalProtectionEnabled(value)));
    }

    private static Grid BuildPrivacySwitchRow(string title, string hint, bool initial, Action<bool> changed)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Auto) },
            ColumnSpacing = 12
        };
        var text = new VerticalStackLayout { Spacing = 2 };
        text.Children.Add(new Label
        {
            Text = title,
            Style = (Style)Application.Current!.Resources["SectionTitle"],
            Margin = 0
        });
        text.Children.Add(new Label
        {
            Text = hint,
            Style = (Style)Application.Current!.Resources["Caption"]
        });
        var toggle = new Switch
        {
            IsToggled = initial,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center
        };
        toggle.Toggled += (_, e) => changed(e.Value);
        grid.Children.Add(text);
        grid.Children.Add(toggle);
        Grid.SetColumn(toggle, 1);
        return grid;
    }

    /// <summary>Телефон: показываем только один раздел настроек.</summary>
    public SettingsPage(string section) : this()
    {
        ApplySection(section);
    }

    private void ApplySection(string section)
    {
        var cards = new Dictionary<string, View>(StringComparer.OrdinalIgnoreCase)
        {
            ["profile"] = SectionProfile,
            ["privacy"] = SectionPrivacy,
            ["server"] = SectionServer,
            ["sync"] = SectionSync,
            ["diagnostics"] = SectionDiagnostics,
            ["account"] = SectionAccount,
            ["appearance"] = SectionAppearance,
            ["wallpaper"] = SectionWallpaper,
            ["media"] = SectionMedia,
            ["translator"] = SectionTranslator,
            ["about"] = SectionSupport,
        };

        foreach (var card in cards.Values) card.IsVisible = false;
        if (cards.TryGetValue(section, out var target)) target.IsVisible = true;
    }

    protected override void OnAppearing()
    {
        _initializing = true;
        base.OnAppearing();
        UsernameLabel.Text = _session.Username;
        EndpointPicker.SelectedIndex = _session.UseMirror ? 1 : 0;
        ServerLabel.Text = _session.ServerUrl;
        UpdateGiphyStatus();
        _ = RefreshSupportStarsAsync();
        _ = RefreshSyncStatusAsync();
        _ = RefreshPinStatusAsync();
        RefreshVersionUi();
        if (!_versionSubscribed)
        {
            _versionSubscribed = true;
            _updates.StateChanged += OnVersionStateChanged;
        }
        _ = RefreshVersionsAsync();
        CallRingtoneButton.Text = CallRingtones.NameOf(_session.CallRingtoneId);
        FingerprintLabel.Text = string.Format(Loc.T("set_fmt_001"), _session.Fingerprint);
        NicknameEntry.Text = _session.Nickname;
        TagEntry.Text = _session.Tag;
        BioEditor.Text = _session.Bio;
        StatusTextEntry.Text = _session.User?.StatusText ?? string.Empty;
        _coverBase64 = _session.User?.CoverBase64 ?? string.Empty;

        var avatar = _session.AvatarBase64 ?? _session.User?.AvatarBase64 ?? string.Empty;
        _draftAvatarBase64 = avatar;
        SetAvatarPreview(_draftAvatarBase64);

        HideOnlineSwitch.IsToggled = _session.HideOnlineStatus;
        HideReadSwitch.IsToggled = _session.HideReadReceipts;
        TypingSwitch.IsToggled = _session.ShowTypingStatus;
        PreviewSwitch.IsToggled = _session.ShowNotificationPreview;
        SoundsSwitch.IsToggled = _session.SoundsEnabled;
        RingtoneButton.Text = Ringtones.NameOf(_session.RingtoneId);
        ContactsOnlySwitch.IsToggled = _session.AcceptOnlyFromContacts;
        LinkPreviewSwitch.IsToggled = _session.LinkPreviewEnabled;
        UpdateLinkPreviewHint();
        RefreshBlockedList();
        LowResourceSwitch.IsToggled = _session.LowResourceMode;
        LoadDndUi();

        // Повторные открытия настроек не пересобирают все пикеры, плитки тем
        // и списки — это было главной причиной задержки при переходе.
        if (_fullyInitialized)
        {
            _initializing = false;
            _ = RefreshMediaCacheAsync();
            return;
        }

        LanguagePicker.Items.Clear();
        foreach (var (code, name) in LocalizationService.Languages)
        {
            LanguagePicker.Items.Add($"{name} ({code})");
        }
        var langIndex = LocalizationService.Languages
            .ToList().FindIndex(item => item.Code == _localization.Language);
        LanguagePicker.SelectedIndex = langIndex < 0 ? 0 : langIndex;

        ThemePicker.Items.Clear();
        foreach (var name in ThemeCatalog.Names)
        {
            ThemePicker.Items.Add(ThemeLabel(name));
        }

        ThemePicker.SelectedIndex = Array.IndexOf(ThemeCatalog.Names, _session.Theme);
        if (ThemePicker.SelectedIndex < 0)
        {
            ThemePicker.SelectedIndex = 0;
        }

        AutoDownloadPicker.Items.Clear();
        foreach (var option in MediaAutoDownload.Options)
        {
            AutoDownloadPicker.Items.Add(option);
        }

        AutoDownloadPicker.SelectedIndex = Math.Max(
            0,
            Array.IndexOf(MediaAutoDownload.Options, _session.AutoDownloadMedia));

        AvatarShapePicker.Items.Clear();
        AvatarShapePicker.Items.Add(Loc.T("avatar_circle", "Circle"));
        AvatarShapePicker.Items.Add(Loc.T("avatar_rounded", "Rounded square"));
        AvatarShapePicker.Items.Add(Loc.T("avatar_square", "Square"));
        AvatarShapePicker.SelectedIndex = _session.AvatarShape switch
        {
            "Rounded" => 1,
            "Square" => 2,
            _ => 0
        };

        _ = RefreshMediaCacheAsync();

        FontScalePicker.Items.Clear();
        FontScalePicker.Items.Add(Loc.T("set_074", "Маленький"));
        FontScalePicker.Items.Add(Loc.T("set_097", "Обычный"));
        FontScalePicker.Items.Add(Loc.T("set_070", "Крупный"));
        FontScalePicker.SelectedIndex = _session.FontScale switch
        {
            "small" or "Маленький" => 0,
            "large" or "Крупный" => 2,
            _ => 1
        };

        BubbleShapePicker.Items.Clear();
        BubbleShapePicker.Items.Add(Loc.T("set_148", "Скруглённая"));
        BubbleShapePicker.Items.Add(Loc.T("set_078", "Мягкая"));
        BubbleShapePicker.Items.Add(Loc.T("set_129", "Прямая"));
        BubbleShapePicker.SelectedIndex = _session.BubbleShape switch
        {
            "soft" or "Мягкая" => 1,
            "straight" or "Прямая" => 2,
            _ => 0
        };

        AvatarsSwitch.IsToggled = _session.ShowAvatarsInChat;

        TransportPicker.Items.Clear();
        TransportPicker.Items.Add(Loc.T("set_009", "Авто"));
        TransportPicker.Items.Add("SignalR (WebSocket)");
        TransportPicker.Items.Add("TCP");
        TransportPicker.SelectedIndex = _session.TransportMode switch
        {
            "SignalR" => 1,
            "TCP" => 2,
            _ => 0
        };
        _tcpTunnelInitialized = false;
        TcpHostEntry.Text = _session.TcpHost;
        TcpPortEntry.Text = _session.TcpPort.ToString();
        _tcpTunnelInitialized = true;

        _proxyInitialized = false;
        ProxyEntry.Text = _session.ProxyUrl;
        _proxyInitialized = true;
        TimestampsSwitch.IsToggled = _session.ShowTimestamps;
        CompactSidebarSwitch.IsToggled = _session.CompactSidebar;

        DensityPicker.Items.Clear();
        DensityPicker.Items.Add(Loc.T("set_065", "Компактная"));
        DensityPicker.Items.Add(Loc.T("set_096", "Обычная"));
        DensityPicker.Items.Add(Loc.T("set_127", "Просторная"));
        DensityPicker.SelectedIndex = _session.Density switch
        {
            "compact" or "Компактная" => 0,
            "spacious" or "Просторная" => 2,
            _ => 1
        };

        BuildAccentRow();
        AccentNameLabel.Text = string.IsNullOrEmpty(_session.Accent) || _session.Accent == App.UseThemeAccent
            ? Loc.T("set_057", "Как в теме")
            : App.AccentPresets.FirstOrDefault(item => item.Color == _session.Accent).Name is { Length: > 0 } accentName
                ? accentName
                : Loc.T("set_137", "Свой цвет");
        UpdateAccentSelection();
        UpdateThemePreview();
        UpdateCustomThemeLabel();

        BuildNameColorRow();
        UpdateNameColorSelection();

        MessageFontPicker.Items.Clear();
        MessageFontPicker.Items.Add(Loc.T("set_097", "Обычный"));
        MessageFontPicker.Items.Add(Loc.T("set_134", "С засечками"));
        MessageFontPicker.Items.Add(Loc.T("set_077", "Моноширинный"));
        MessageFontPicker.SelectedIndex = _session.MessageFont switch
        {
            "serif" or "С засечками" => 1,
            "mono" or "Моноширинный" => 2,
            _ => 0
        };

        AutoNightSwitch.IsToggled = _session.AutoNightMode;
        UpdateWallpaperUI();

        StatusTextEntry.Text = _session.User?.StatusText ?? string.Empty;
        _coverBase64 = _session.User?.CoverBase64 ?? string.Empty;
        StatusDurationPicker.Items.Clear();
        foreach (var duration in StatusDurations)
        {
            StatusDurationPicker.Items.Add(Loc.T(duration.Key, duration.Fallback));
        }
        var expires = _session.User?.StatusExpiresAtUnixMs ?? 0;
        var remaining = expires > 0
            ? expires - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            : 0;
        StatusDurationPicker.SelectedIndex = remaining <= 0 ? 0
            : remaining <= 3_600_000 ? 1
            : remaining <= 86_400_000 ? 2
            : 3;

        TranslateAutoSwitch.IsToggled = _translate.AutoTranslate;
        TranslateShowOriginalSwitch.IsToggled = _translate.ShowOriginal;
        TranslateTargetPicker.Items.Clear();
        TranslateTargetPicker.Items.Add(Loc.T("translate_as_ui", "Как в интерфейсе"));
        foreach (var (code, name) in LocalizationService.Languages)
        {
            TranslateTargetPicker.Items.Add(name);
        }
        var targetCode = _translate.TargetLanguage;
        var targetIndex = Array.FindIndex(
            LocalizationService.Languages.ToArray(), item => item.Code == targetCode);
        TranslateTargetPicker.SelectedIndex = targetIndex < 0 ? 0 : targetIndex + 1;

        _fullyInitialized = true;
        _initializing = false;
    }

    /// <summary>Показывает активную свою тему (или подсказку, что своих тем нет).</summary>
    private void UpdateCustomThemeLabel()
    {
        var active = _session.ActiveCustomTheme;
        CustomThemeLabel.Text = active is null
            ? Loc.T("set_136", "Своих тем пока нет — соберите палитру в конструкторе")
            : string.Format(Loc.T("set_fmt_002"), active.Name, active.BaseTheme);

        BuildCustomThemesRow();
    }

    /// <summary>Список своих тем в настройках: применить или отключить.</summary>
    private void BuildCustomThemesRow()
    {
        CustomThemesLayout.Children.Clear();

        foreach (var theme in _session.CustomThemes)
        {
            var isActive = string.Equals(theme.Id, _session.ActiveCustomThemeId, StringComparison.OrdinalIgnoreCase);

            var dots = new HorizontalStackLayout { Spacing = 4 };
            foreach (var key in new[] { "PageBackground", "Surface", "Accent", "MessageMe", "MessageThem" })
            {
                if (!theme.Colors.TryGetValue(key, out var hex) || !ThemeColor.TryParse(hex, out var color))
                {
                    continue;
                }

                dots.Children.Add(new Border
                {
                    BackgroundColor = color,
                    WidthRequest = 16,
                    HeightRequest = 16,
                    StrokeThickness = 1,
                    Stroke = (Color)Application.Current!.Resources["BorderColor"],
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 }
                });
            }

            var button = new Button
            {
                Text = isActive ? $"{theme.Name} ✓" : theme.Name,
                Style = (Style)Application.Current!.Resources["SecondaryButton"],
                CommandParameter = theme.Id
            };
            button.Clicked += OnCustomThemeClicked;

            CustomThemesLayout.Children.Add(new HorizontalStackLayout
            {
                Spacing = 8,
                Children = { dots, button }
            });
        }
    }

    /// <summary>Применяет свою тему или снимает её (повторное нажатие).</summary>
    private async void OnCustomThemeClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string id })
        {
            return;
        }

        var theme = _session.CustomThemes.FirstOrDefault(item => item.Id == id);
        if (theme is null)
        {
            return;
        }

        if (string.Equals(_session.ActiveCustomThemeId, id, StringComparison.OrdinalIgnoreCase))
        {
            // Повторное нажатие — вернуться к встроенной теме.
            _session.ActiveCustomThemeId = string.Empty;
        }
        else
        {
            _session.ActiveCustomThemeId = id;
            if (ThemeCatalog.Resolve(theme.BaseTheme).Name == theme.BaseTheme)
            {
                _session.Theme = theme.BaseTheme;
            }
        }

        App.ApplyAppearance();
        UpdateThemePreview();
        UpdateCustomThemeLabel();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    /// <summary>Открывает конструктор оформления: свои цвета и свои темы.</summary>
    private async void OnThemeEditorClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new ThemeEditorPage());
        UpdateCustomThemeLabel();
        UpdateThemePreview();
    }

    /// <summary>Сохраняет адрес TCP-туннеля (хост и порт) без переподключения.</summary>
    private async void OnTcpTunnelChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_tcpTunnelInitialized)
        {
            return;
        }

        _session.TcpHost = TcpHostEntry.Text?.Trim() ?? string.Empty;
        if (int.TryParse(TcpPortEntry.Text?.Trim(), out var port) && port is > 0 and < 65536)
        {
            _session.TcpPort = port;
        }

        await App.SaveAppearanceAsync();
    }

    private async void OnProxyChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_proxyInitialized) return;
        _session.ProxyUrl = ProxyEntry.Text?.Trim() ?? string.Empty;
        AppServices.Get<ApiClient>().SetProxy(_session.ProxyUrl);
        await App.SaveAppearanceAsync();
    }

    private async void OnLanguageChanged(object sender, EventArgs e)
    {
        if (_initializing) return;
        if (LanguagePicker.SelectedIndex < 0 ||
            LanguagePicker.SelectedIndex >= LocalizationService.Languages.Count)
        {
            return;
        }

        var code = LocalizationService.Languages[LanguagePicker.SelectedIndex].Code;
        await _localization.SetLanguageAsync(code);

        // Picker и подписи, созданные в коде, не обновляются DynamicResource.
        OnAppearing();
    }

    private async void OnFontScaleChanged(object sender, EventArgs e)
    {
        if (_initializing) return;
        _session.FontScale = FontScalePicker.SelectedIndex switch
        {
            0 => "small",
            2 => "large",
            _ => "normal"
        };

        App.ApplyAppearance();
        await App.SaveAppearanceAsync();
    }

    private async void OnBubbleShapeChanged(object sender, EventArgs e)
    {
        if (_initializing) return;
        _session.BubbleShape = BubbleShapePicker.SelectedIndex switch
        {
            1 => "soft",
            2 => "straight",
            _ => "rounded"
        };

        App.ApplyAppearance();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private async void OnAvatarsToggled(object sender, ToggledEventArgs e)
    {
        _session.ShowAvatarsInChat = e.Value;
        App.ApplyAppearance();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private async void OnTimestampsToggled(object sender, ToggledEventArgs e)
    {
        _session.ShowTimestamps = e.Value;
        App.ApplyAppearance();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private async void OnCompactSidebarToggled(object sender, ToggledEventArgs e)
    {
        _session.CompactSidebar = e.Value;
        App.ApplyAppearance();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private async void OnDensityChanged(object sender, EventArgs e)
    {
        if (_initializing) return;
        _session.Density = DensityPicker.SelectedIndex switch
        {
            0 => "compact",
            2 => "spacious",
            _ => "normal"
        };

        App.ApplyAppearance();
        await App.SaveAppearanceAsync();
    }

    private void BuildAccentRow()
    {
        AccentRow.Children.Clear();

        foreach (var preset in App.AccentPresets)
        {
            var button = new Button
            {
                CommandParameter = preset.Color,
                BackgroundColor = Color.FromArgb(preset.Color),
                CornerRadius = 20,
                WidthRequest = 40,
                HeightRequest = 40,
                Padding = 0,
                BorderWidth = 0
            };

            button.Clicked += OnAccentClicked;
            AccentRow.Children.Add(button);
        }

        // «Как в теме» — отдельная кнопка-образец.
        var themeButton = new Button
        {
            CommandParameter = App.UseThemeAccent,
            Text = "◐",
            FontSize = 16,
            TextColor = Colors.White,
            BackgroundColor = (Color)Application.Current!.Resources["Accent"],
            CornerRadius = 20,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0,
            BorderWidth = 0
        };

        themeButton.Clicked += OnAccentClicked;
        AccentRow.Children.Add(themeButton);
    }

    // ============================== ТЕМЫ-ПЛИТКИ ==============================

    /// <summary>Базовые темы первого ряда, как в Telegram: Classic / Day / Tinted / Night.</summary>
    private static readonly string[] CoreThemes =
    {
        ThemeCatalog.DefaultTheme,
        "Синяя",
        "Оттенок",
        "Ночная синяя"
    };

    /// <summary>Подпись темы для текущего языка; ID остаётся каноническим.</summary>
    private static string ThemeLabel(string id) => id switch
    {
        "Синяя" => Loc.T("set_144", "Синяя"),
        "Оттенок" => Loc.T("set_107", "Оттенок"),
        "Ночная синяя" => Loc.T("set_092", "Ночная синяя"),
        _ => id
    };

    private void OnShowAllThemesClicked(object? sender, EventArgs e)
    {
        _showAllThemes = !_showAllThemes;
        UpdateThemePreview();
        ShowAllThemesButton.Text = _showAllThemes ? Loc.T("set_149", "Скрыть дополнительные темы") : Loc.T("set_117", "Показать все темы");
    }

    /// <summary>Выбор темы в плитках: применяем оформление и сохраняем его.</summary>
    private async void OnThemeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (e.CurrentSelection.FirstOrDefault() is not ThemeTileVm tile)
        {
            return;
        }

        if (string.Equals(_session.Theme, tile.Id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _session.Theme = tile.Id;

        // Встроенная тема снимает свою тему — иначе переключение не было бы видно.
        if (_session.ActiveCustomThemeId.Length > 0)
        {
            _session.ActiveCustomThemeId = string.Empty;
        }

        App.ApplyAppearance();
        UpdateThemeSelection();
        UpdateCustomThemeLabel();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    /// <summary>Рисует плитки тем в духе Telegram: фон страницы темы, два
    /// «пузыря» превью и кружок выбора под ними.</summary>
    private void UpdateThemePreview()
    {
        _themeItems.Clear();
        var names = _showAllThemes
            ? ThemeCatalog.Themes.Select(item => item.Name).ToList()
            : CoreThemes.ToList();

        foreach (var id in names)
        {
            _themeItems.Add(new ThemeTileVm(id, ThemeLabel(id)));
        }

        ThemeCollectionView.ItemsSource = null;
        ThemeCollectionView.ItemsSource = _themeItems;
        UpdateThemeSelection();
    }

    /// <summary>Отмечает выбранную тему: обводка плитки и кружок-радиокнопка.</summary>
    private void UpdateThemeSelection()
    {
        foreach (var tile in _themeItems)
        {
            tile.IsSelected = string.Equals(tile.Id, _session.Theme, StringComparison.OrdinalIgnoreCase);
        }

        var selected = _themeItems.FirstOrDefault(tile => tile.IsSelected);
        if (selected is not null && !ReferenceEquals(ThemeCollectionView.SelectedItem, selected))
        {
            ThemeCollectionView.SelectedItem = selected;
        }
    }

    private async void OnThemeChanged(object sender, EventArgs e)
    {
        if (_initializing) return;
        _session.Theme = ThemePicker.SelectedIndex >= 0 &&
            ThemePicker.SelectedIndex < ThemeCatalog.Themes.Length
            ? ThemeCatalog.Themes[ThemePicker.SelectedIndex].Name
            : ThemeCatalog.SystemTheme;

        _session.ActiveCustomThemeId = string.Empty;

        App.ApplyAppearance();
        UpdateThemePreview();
        UpdateCustomThemeLabel();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private async void OnAccentClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string accent })
        {
            return;
        }

        _session.Accent = accent;
        AccentNameLabel.Text = accent == App.UseThemeAccent
            ? Loc.T("set_057", "Как в теме")
            : App.AccentPresets.FirstOrDefault(item => item.Color == accent).Name is { Length: > 0 } name
                ? name
                : Loc.T("set_137", "Свой цвет");

        App.ApplyAppearance();
        UpdateAccentSelection();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    /// <summary>Открывает HSV-пикер для акцентного цвета.</summary>
    private async void OnAccentPickerClicked(object? sender, EventArgs e)
    {
        var current = (Color)Application.Current!.Resources["Accent"];
        var picker = new ColorPickerPage(current, Loc.T("set_014", "Акцентный цвет"));
        await Navigation.PushModalAsync(picker);

        if (picker.SelectedColor is not { } chosen)
        {
            return;
        }

        _session.Accent = ThemeColor.ToHex(chosen);
        AccentNameLabel.Text = Loc.T("set_137", "Свой цвет");

        App.ApplyAppearance();
        UpdateAccentSelection();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private void UpdateAccentSelection()
    {
        foreach (var view in AccentRow.Children)
        {
            if (view is Button button && button.CommandParameter is string hex)
            {
                var selected = string.Equals(hex, _session.Accent, StringComparison.OrdinalIgnoreCase);
                button.BorderColor = selected
                    ? (Color)Application.Current!.Resources["TextPrimary"]
                    : Colors.Transparent;
                button.BorderWidth = selected ? 3 : 0;
            }
        }
    }

    // ============================== ЦВЕТ ВАШЕГО ИМЕНИ ==============================

    /// <summary>Пресеты цвета имени в духе Telegram.</summary>
    private static readonly (string Name, string Hex)[] NameColorPresets =
    {
        (Loc.T("set_069", "Красный"), "#E17076"),
        (Loc.T("set_099", "Оранжевый"), "#F2A33C"),
        (Loc.T("set_173", "Фиолетовый"), "#A695E7"),
        (Loc.T("set_047", "Зелёный"), "#7BC862"),
        (Loc.T("set_017", "Бирюзовый"), "#6EC9CB"),
        (Loc.T("set_143", "Синий"), "#65AADD"),
        (Loc.T("set_133", "Розовый"), "#EE7AAE")
    };

    private void BuildNameColorRow()
    {
        NameColorRow.Children.Clear();

        foreach (var preset in NameColorPresets)
        {
            var button = new Button
            {
                CommandParameter = preset.Hex,
                BackgroundColor = Color.FromArgb(preset.Hex),
                CornerRadius = 18,
                WidthRequest = 36,
                HeightRequest = 36,
                Padding = 0,
                BorderWidth = 0
            };
            button.Clicked += OnNameColorClicked;
            NameColorRow.Children.Add(button);
        }

        // «Как в теме» — сброс на акцент темы.
        var themeButton = new Button
        {
            CommandParameter = string.Empty,
            Text = "◐",
            FontSize = 15,
            TextColor = Colors.White,
            BackgroundColor = (Color)Application.Current!.Resources["Accent"],
            CornerRadius = 18,
            WidthRequest = 36,
            HeightRequest = 36,
            Padding = 0,
            BorderWidth = 0
        };
        themeButton.Clicked += OnNameColorClicked;
        NameColorRow.Children.Add(themeButton);
    }

    private async void OnNameColorClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: string hex })
        {
            return;
        }

        _session.NameColor = hex;
        App.ApplyAppearance();
        UpdateNameColorSelection();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private void UpdateNameColorSelection()
    {
        foreach (var view in NameColorRow.Children)
        {
            if (view is Button button && button.CommandParameter is string hex)
            {
                var selected = string.Equals(hex, _session.NameColor, StringComparison.OrdinalIgnoreCase);
                button.BorderColor = selected
                    ? (Color)Application.Current!.Resources["TextPrimary"]
                    : Colors.Transparent;
                button.BorderWidth = selected ? 3 : 0;
            }
        }
    }

    // ============================== АВТО-НОЧЬ И ШРИФТ ==============================

    private async void OnAutoNightToggled(object sender, ToggledEventArgs e)
    {
        if (_initializing) return;
        _session.AutoNightMode = e.Value;
        App.ApplyAppearance();
        UpdateThemePreview();
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private async void OnMessageFontChanged(object? sender, EventArgs e)
    {
        _session.MessageFont = MessageFontPicker.SelectedIndex switch
        {
            1 => "serif",
            2 => "mono",
            _ => "normal"
        };

        App.ApplyAppearance();
        await App.SaveAppearanceAsync();
    }

    // ============================== ОБОИ ЧАТА ==============================

    private void UpdateWallpaperUI()
    {
        var path = _session.WallpaperPath;
        var hasWallpaper = !string.IsNullOrWhiteSpace(path) && File.Exists(path);

        WallpaperPreviewImage.Source = hasWallpaper ? ImageSource.FromFile(path) : null;
        WallpaperEmptyLabel.IsVisible = !hasWallpaper;
        RemoveWallpaperButton.IsVisible = hasWallpaper;
        WallpaperDimSwitch.IsToggled = _session.WallpaperDim;
    }

    private async void OnWallpaperGalleryClicked(object? sender, EventArgs e)
    {
        if (await _wallpapers.PickFromGalleryAsync())
        {
            UpdateWallpaperUI();
        }
    }

    private async void OnWallpaperFileClicked(object? sender, EventArgs e)
    {
        if (await _wallpapers.PickFromFileAsync())
        {
            UpdateWallpaperUI();
        }
    }

    private async void OnWallpaperRemoveClicked(object? sender, EventArgs e)
    {
        await _wallpapers.RemoveAsync();
        UpdateWallpaperUI();
    }

    private async void OnWallpaperDimToggled(object sender, ToggledEventArgs e)
    {
        _session.WallpaperDim = e.Value;
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    /// <summary>Показывает, сколько места занимают локальные копии вложений.</summary>
    private async Task RefreshMediaCacheAsync()
    {
        try
        {
            var (bytes, files) = await _localStore.GetMediaCacheInfoAsync();
            MediaCacheLabel.Text = files == 0
                ? Loc.T("set_027", "Вложения не загружены — места не занимает.")
                : string.Format(Loc.T("set_fmt_003"), FormatBytes(bytes), files);
            ClearMediaCacheButton.IsEnabled = files > 0;
        }
        catch
        {
            MediaCacheLabel.Text = Loc.T("set_082", "Не удалось посчитать размер кэша.");
        }
    }

    /// <summary>Удаляет локальные копии вложений: переписка остаётся.</summary>
    private async void OnOpenMediaManagerClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new MediaManagerPage());
    }

    private async void OnClearMediaCacheClicked(object? sender, EventArgs e)
    {
        var confirmed = await DisplayAlert(
            Loc.T("set_100", "Освободить место"),
            Loc.T("set_072", "Локальные копии вложений будут удалены. Переписка и файлы на сервере останутся — вложения снова скачаются, когда их откроют."),
            Loc.T("set_108", "Очистить"), Loc.T("set_102", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        var freed = await _localStore.ClearMediaCacheAsync();
        await RefreshMediaCacheAsync();

        await DisplayAlert(
            Loc.T("set_036", "Готово"),
            freed > 0
                ? string.Format(Loc.T("set_fmt_004"), FormatBytes(freed))
                : Loc.T("set_073", "Локальных копий вложений не было."),
            "OK");
    }

    /// <summary>Режим автозагрузки вложений.</summary>
    private async void OnAvatarShapeChanged(object? sender, EventArgs e)
    {
        if (_initializing) return;
        _session.AvatarShape = AvatarShapePicker.SelectedIndex switch
        {
            1 => "Rounded",
            2 => "Square",
            _ => "Circle"
        };
        _session.NotifyAppearanceChanged();
        await App.SaveAppearanceAsync();
    }

    private async void OnAutoDownloadChanged(object? sender, EventArgs e)
    {
        var index = AutoDownloadPicker.SelectedIndex;
        if (index < 0 || index >= MediaAutoDownload.Options.Length)
        {
            return;
        }

        _session.AutoDownloadMedia = MediaAutoDownload.Options[index];
        await SavePrivacyAsync();
    }

    private void OnLowResourceToggled(object? sender, ToggledEventArgs e)
    {
        _session.LowResourceMode = e.Value;
    }

    private void OnTranslateAutoToggled(object? sender, ToggledEventArgs e)
    {
        _translate.AutoTranslate = e.Value;
    }

    private void OnTranslateShowOriginalToggled(object? sender, ToggledEventArgs e)
    {
        _translate.ShowOriginal = e.Value;
    }

    private void OnTranslateTargetChanged(object? sender, EventArgs e)
    {
        var index = TranslateTargetPicker.SelectedIndex;
        _translate.TargetLanguage = index <= 0
            ? string.Empty
            : LocalizationService.Languages[index - 1].Code;
    }

    private async void OnNeverTranslateClicked(object? sender, EventArgs e)
    {
        var codes = await DisplayPromptAsync(
            Loc.T("translate_never", "Не переводить языки"),
            Loc.T("translate_never_hint", "Коды через запятую: en, ru, de…"),
            initialValue: _translate.NeverTranslate);
        if (codes is not null)
        {
            _translate.NeverTranslate = codes;
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        <= 0 => Loc.T("set_000", "0 Б"),
        < 1024 => string.Format(Loc.T("set_fmt_005"), bytes),
        < 1024 * 1024 => string.Format(Loc.T("set_fmt_006"), bytes / 1024.0),
        _ => string.Format(Loc.T("set_fmt_007"), bytes / (1024.0 * 1024))
    };

    private static string NormalizeTag(string? value) =>
        (value ?? string.Empty).Trim().TrimStart('@').Trim();

    private void SetAvatarPreview(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            // Не показываем аватар предыдущего аккаунта.
            AvatarImage.Source = null;
            AvatarImageCache.Clear();
            return;
        }

        var value = base64;
        try
        {
            AvatarImage.Source = AvatarImageCache.GetOrAdd(value, static data =>
                SafeImageSource.FromStream(() => new MemoryStream(Convert.FromBase64String(data))));
        }
        catch (FormatException)
        {
            AvatarImage.Source = null;
        }
    }

    private async void OnAvatarHistoryClicked(object? sender, EventArgs e)
    {
        if (!_session.IsAuthenticated || string.IsNullOrWhiteSpace(_session.Token))
        {
            await DisplayAlert(
                Loc.T("avatar_history_title", "История аватаров"),
                Loc.T("uc_052", "Нет подключения к серверу — данные профиля недоступны."),
                Loc.T("common_ok", "OK"));
            return;
        }

        AvatarHistoryButton.IsEnabled = false;
        try
        {
            var avatars = new List<SecureChat.App.Views.AvatarViewerItem>();
            var historyLoaded = false;
            try
            {
                var history = await _apiClient.GetAvatarHistoryEntriesAsync(
                    _session.ServerUrl,
                    _session.Token,
                    _session.Username);
                avatars.AddRange(history
                    .Where(item => !string.IsNullOrWhiteSpace(item.Base64))
                    .Select(item => new SecureChat.App.Views.AvatarViewerItem(
                        item.Base64,
                        item.CreatedAtUnixMs,
                        item.Id)));
                historyLoaded = true;
            }
            catch
            {
                // Если история не загрузилась, покажем хотя бы текущий сохранённый аватар.
            }

            var current = _session.AvatarBase64 ?? _session.User?.AvatarBase64 ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(current))
            {
                var existingIndex = avatars.FindIndex(item =>
                    string.Equals(item.Base64, current, StringComparison.Ordinal));
                if (existingIndex >= 0)
                {
                    var existing = avatars[existingIndex];
                    avatars.RemoveAt(existingIndex);
                    avatars.Insert(0, existing);
                }
                else
                {
                    avatars.Insert(0, new SecureChat.App.Views.AvatarViewerItem(current));
                }
            }

            if (avatars.Count == 0)
            {
                await DisplayAlert(
                    Loc.T("avatar_history_title", "История аватаров"),
                    historyLoaded
                        ? Loc.T("avatar_history_empty", "Сохранённых аватаров пока нет.")
                        : Loc.T("uc_052", "Нет подключения к серверу — данные профиля недоступны."),
                    Loc.T("common_ok", "OK"));
                return;
            }

            if (!historyLoaded && avatars.Count == 1)
            {
                await DisplayAlert(
                    Loc.T("avatar_history_title", "История аватаров"),
                    Loc.T("uc_052", "Нет подключения к серверу — данные профиля недоступны."),
                    Loc.T("common_ok", "OK"));
                return;
            }

            var ownerLabel = !string.IsNullOrWhiteSpace(_session.Nickname)
                ? _session.Nickname
                : "@" + (string.IsNullOrWhiteSpace(_session.Tag)
                    ? _session.Username
                    : _session.Tag);
            await Navigation.PushAsync(
                new SecureChat.App.Views.AvatarViewerPage(
                    avatars,
                    0,
                    ownerLabel,
                    DeleteAvatarHistoryEntryAsync));
        }
        catch (Exception ex)
        {
            await DisplayAlert(
                Loc.T("avatar_history_title", "История аватаров"),
                ex.Message,
                Loc.T("common_ok", "OK"));
        }
        finally
        {
            AvatarHistoryButton.IsEnabled = true;
        }
    }

    private async Task DeleteAvatarHistoryEntryAsync(SecureChat.App.Views.AvatarViewerItem item)
    {
        var current = _session.AvatarBase64 ?? _session.User?.AvatarBase64 ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(item.Base64) &&
            string.Equals(item.Base64, current, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                Loc.T("avatar_delete_current",
                    "Текущий аватар нельзя удалить из истории. Сначала установите новый аватар."));
        }

        if (string.IsNullOrWhiteSpace(item.Id))
        {
            throw new InvalidOperationException(
                Loc.T("avatar_delete_unavailable",
                    "Сервер не поддерживает удаление аватаров из истории."));
        }

        if (!_session.IsAuthenticated || string.IsNullOrWhiteSpace(_session.Token))
        {
            throw new InvalidOperationException(
                Loc.T("uc_052", "Нет подключения к серверу — данные профиля недоступны."));
        }

        try
        {
            await _apiClient.DeleteAvatarHistoryEntryAsync(
                _session.ServerUrl,
                _session.Token,
                item.Id);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(string.Format(
                Loc.T("avatar_delete_failed", "Не удалось удалить аватар: {0}"),
                ex.Message));
        }
    }

    private async void OnCoverClicked(object? sender, EventArgs e)
    {
        try
        {
            var photo = await MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions
            {
                Title = Loc.T("profile_cover", "Обложка профиля")
            });
            if (photo is null) return;

            using var stream = await photo.OpenReadAsync();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            var (data, _) = MediaCompression.CompressImage(
                buffer.ToArray(), photo.ContentType ?? "image/jpeg");
            _coverBase64 = Convert.ToBase64String(data);
            await DisplayAlert(Loc.T("common_ok", "OK"),
                Loc.T("profile_cover_saved", "Обложка выбрана. Нажмите «Сохранить»."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_016", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnSaveProfileClicked(object? sender, EventArgs e)
    {
        await SaveProfileAsync();
    }

    private async Task SaveProfileAsync()
    {
        var tag = NormalizeTag(TagEntry.Text);
        if (!TagPattern.IsMatch(tag) || string.Equals(tag, "all", StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert(
                Loc.T("set_016", "Ошибка"),
                Loc.T("profile_tag_invalid", "Тег: 3–32 символа, только латиница, цифры и «_»."),
                "OK");
            return;
        }

        // Сохраняем только по явному действию пользователя. Текст в полях и
        // выбранный аватар до этого остаются локальным черновиком и не уходят
        // на сервер (и не транслируются другим пользователям).
        if (!await _profileSaveLock.WaitAsync(0))
        {
            return;
        }

        SaveProfileButton.IsEnabled = false;
        try
        {
            await SyncProfileAsync(
                NicknameEntry.Text?.Trim() ?? string.Empty,
                BioEditor.Text?.Trim() ?? string.Empty,
                _draftAvatarBase64,
                _coverBase64,
                tag);
            NicknameEntry.Text = _session.Nickname;
            BioEditor.Text = _session.Bio;
            TagEntry.Text = _session.Tag;
            await DisplayAlert(
                Loc.T("settings_profile", "Profile"),
                Loc.T("profile_saved", "Profile saved"), "OK");
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            await DisplayAlert(
                Loc.T("set_016", "Ошибка"),
                Loc.T("profile_tag_taken", "Этот тег уже занят."),
                "OK");
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            var message = ex.Message.Contains("Тег", StringComparison.OrdinalIgnoreCase)
                ? Loc.T("profile_tag_invalid", "Тег: 3–32 символа, только латиница, цифры и «_».")
                : ex.Message;
            await DisplayAlert(Loc.T("set_016", "Ошибка"), message, "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_016", "Ошибка"), ex.Message, "OK");
        }
        finally
        {
            SaveProfileButton.IsEnabled = true;
            _profileSaveLock.Release();
        }
    }

    private async Task SyncProfileAsync(
        string nickname,
        string bio,
        string avatarBase64,
        string coverBase64,
        string tag)
    {
        if (!_session.IsAuthenticated || string.IsNullOrEmpty(_session.Token))
        {
            return;
        }

        var durationIndex = StatusDurationPicker.SelectedIndex;
        var expires = durationIndex > 0 && durationIndex < StatusDurations.Length
            ? DateTimeOffset.UtcNow
                .AddMilliseconds(StatusDurations[durationIndex].Ms)
                .ToUnixTimeMilliseconds()
            : 0;

        var tagToSend = NormalizeTag(tag);
        if (string.IsNullOrEmpty(tagToSend))
        {
            tagToSend = _session.Username ?? string.Empty;
        }

        var updated = await _apiClient.UpdateProfileAsync(
            _session.ServerUrl,
            _session.Token!,
            nickname,
            bio,
            avatarBase64,
            _session.StatusMessage,
            coverBase64,
            StatusTextEntry.Text ?? string.Empty,
            expires,
            tagToSend);

        if (string.IsNullOrWhiteSpace(updated.Tag) ||
            !string.Equals(updated.Tag, tagToSend, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(Loc.T(
                "profile_tag_server_old",
                "Сервер не поддерживает смену тега. Обновите серверное приложение."));
        }

        var resolvedTag = updated.Tag!;
        _session.Nickname = updated.Nickname ?? string.Empty;
        _session.Bio = updated.Bio ?? string.Empty;
        _session.StatusMessage = updated.StatusMessage ?? _session.StatusMessage;
        _draftAvatarBase64 = updated.AvatarBase64 ?? string.Empty;
        _coverBase64 = updated.CoverBase64 ?? string.Empty;

        if (_session.User is not null)
        {
            _session.User.Nickname = _session.Nickname;
            _session.User.Tag = resolvedTag;
            _session.User.Bio = _session.Bio;
            _session.User.StatusMessage = _session.StatusMessage;
            _session.User.CoverBase64 = updated.CoverBase64;
            _session.User.StatusText = updated.StatusText;
            _session.User.StatusExpiresAtUnixMs = updated.StatusExpiresAtUnixMs;
            _session.User.AvatarBase64 = updated.AvatarBase64;
        }
        _session.AvatarBase64 = updated.AvatarBase64;
        TagEntry.Text = resolvedTag;
        SetAvatarPreview(_draftAvatarBase64);

        // Сохраняем обновлённый профиль для офлайн-восстановления.
        await _sessionStore.SaveProfileAsync(updated);
    }

    private async void OnAvatarClicked(object sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = Loc.T("set_029", "Выберите аватар"),
                FileTypes = FilePickerFileType.Images
            });

            if (file is null) return;

            using var stream = await file.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            var original = ms.ToArray();

            // Выбираем важный фрагмент в круглом окне; на сервер и в историю
            // попадёт уже обрезанный квадратный аватар 512×512.
            var cropped = await AvatarCropPage.ShowAsync(Navigation, original);
            if (cropped is null || cropped.Length == 0)
            {
                return;
            }

            var base64 = Convert.ToBase64String(cropped);
            if (base64.Length > 512 * 1024)
            {
                throw new InvalidOperationException(
                    Loc.T("set_109", "Не удалось сохранить аватар: файл слишком большой."));
            }

            // Только локальный предпросмотр. На сервер и другим пользователям
            // аватар уйдёт после нажатия «Сохранить изменения».
            _draftAvatarBase64 = base64;
            SetAvatarPreview(base64);
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_109"), string.Format(Loc.T("set_fmt_009"), ex.Message), "OK");
        }
    }

    // ================================================================
    // РЕЗЕРВНЫЙ КОД
    // ================================================================

    private async void OnDownloadRecoveryCodeClicked(object sender, EventArgs e)
    {
        var code = await _account.GetSavedRecoveryCodeAsync();
        if (string.IsNullOrWhiteSpace(code))
        {
            await DisplayAlert(
                Loc.T("recovery_title", "Резервный код"),
                Loc.T("recovery_not_saved",
                    "На этом устройстве код не сохранён. Выпустите новый — старый перестанет работать."),
                Loc.T("common_ok", "OK"));
            return;
        }

        await RecoveryCodeFile.PresentAsync(this, _session.Username, code!);
    }

    private async void OnRegenerateRecoveryCodeClicked(object sender, EventArgs e)
    {
        var password = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("recovery_regenerate", "Новый резервный код"),
            Loc.T("recovery_current_password", "Введите текущий пароль"),
            Loc.T("recovery_regenerate_action", "Выпустить новый код"));
        if (string.IsNullOrEmpty(password)) return;

        try
        {
            var code = await _account.RegenerateRecoveryCodeAsync(password);
            await RecoveryCodeFile.PresentAsync(this, _session.Username, code);
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
    }

    // ================================================================
    // GIPHY
    // ================================================================

    private void OnGiphyKeySaveClicked(object sender, EventArgs e)
    {
        var key = GiphyKeyEntry.Text?.Trim() ?? string.Empty;
        GiphyService.SetApiKey(key);
        GiphyKeyEntry.Text = string.Empty;
        UpdateGiphyStatus();
    }

    private void UpdateGiphyStatus()
    {
        GiphyKeyStatusLabel.Text = GiphyService.HasApiKey
            ? Loc.T("s_giphy_enabled", "Наборы включены.")
            : Loc.T("s_giphy_disabled", "Ключ не задан.");
    }

    // ================================================================
    // СИНХРОНИЗАЦИЯ ИСТОРИИ
    // ================================================================

    private async Task RefreshSyncStatusAsync()
    {
        if (!_session.IsAuthenticated)
        {
            SyncStatusLabel.Text = Loc.T("s_sync_none", "На сервере нет резервной копии.");
            _syncHasBackup = false;
            SyncUploadButton.IsEnabled = false;
            SyncDownloadButton.IsEnabled = false;
            SyncDeleteButton.IsEnabled = false;
            return;
        }

        SyncUploadButton.IsEnabled = true;
        try
        {
            var info = await _historySync.GetInfoAsync();
            SetSyncStatus(info);
        }
        catch
        {
            SyncStatusLabel.Text = Loc.T("s_sync_none", "На сервере нет резервной копии.");
            _syncHasBackup = false;
            SyncDownloadButton.IsEnabled = false;
            SyncDeleteButton.IsEnabled = false;
        }
    }

    private void SetSyncStatus(SecureChat.Core.Contracts.HistoryBackupInfo info)
    {
        if (!info.Exists || info.Size <= 0)
        {
            SyncStatusLabel.Text = Loc.T("s_sync_none", "На сервере нет резервной копии.");
            _syncHasBackup = false;
            SyncDownloadButton.IsEnabled = false;
            SyncDeleteButton.IsEnabled = false;
            return;
        }

        _syncHasBackup = true;

        var time = DateTimeOffset.FromUnixTimeMilliseconds(info.UpdatedAtUnixMs)
            .ToLocalTime()
            .ToString("dd.MM HH:mm");
        SyncStatusLabel.Text = string.Format(
            Loc.T("s_sync_status", "Копия: {0}, обновлена {1}"),
            FormatSyncSize(info.Size),
            time);
        SyncDownloadButton.IsEnabled = true;
        SyncDeleteButton.IsEnabled = true;
    }

    private static string FormatSyncSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024d / 1024d:0.0} МБ",
        >= 1024 => $"{bytes / 1024d:0} КБ",
        _ => $"{bytes} Б"
    };

    private void SetSyncBusy(bool busy)
    {
        SyncUploadButton.IsEnabled = !busy;
        SyncDownloadButton.IsEnabled = !busy && _syncHasBackup;
        SyncDeleteButton.IsEnabled = !busy && _syncHasBackup;
        if (busy)
        {
            SyncStatusLabel.Text = Loc.T("s_sync_busy", "Подождите…");
        }
    }

    private async void OnSyncUploadClicked(object sender, EventArgs e)
    {
        var password = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("s_sync_title", "Синхронизация истории"),
            Loc.T("s_sync_password_upload",
                "Введите пароль аккаунта. Он нужен, чтобы зашифровать архив; сервер пароль не получает."),
            Loc.T("s_sync_upload_action", "Выгрузить"));
        if (string.IsNullOrEmpty(password)) return;

        try
        {
            SetSyncBusy(true);
            var info = await _historySync.UploadAsync(password);
            SetSyncStatus(info);
            await DisplayAlert(
                Loc.T("s_sync_title", "Синхронизация истории"),
                Loc.T("s_sync_upload_done", "История выгружена на сервер."),
                Loc.T("common_ok", "OK"));
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
            await RefreshSyncStatusAsync();
        }
        finally
        {
            SetSyncBusy(false);
        }
    }

    private async void OnSyncDownloadClicked(object sender, EventArgs e)
    {
        var password = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("s_sync_title", "Синхронизация истории"),
            Loc.T("s_sync_password_download",
                "Введите пароль аккаунта, чтобы расшифровать архив истории."),
            Loc.T("s_sync_download_action", "Загрузить"));
        if (string.IsNullOrEmpty(password)) return;

        try
        {
            SetSyncBusy(true);
            var result = await _historySync.DownloadAsync(password);
            await DisplayAlert(
                Loc.T("s_sync_title", "Синхронизация истории"),
                string.Format(
                    Loc.T("s_sync_download_done",
                        "История восстановлена: +{0} диалогов, +{1} сообщений, +{2} сообщений пространств."),
                    result.AddedConversations,
                    result.AddedMessages,
                    result.AddedSpaceMessages),
                Loc.T("common_ok", "OK"));
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
        finally
        {
            SetSyncBusy(false);
        }
    }

    private async void OnSyncDeleteClicked(object sender, EventArgs e)
    {
        var confirmed = await DisplayAlert(
            Loc.T("s_sync_title", "Синхронизация истории"),
            Loc.T("s_sync_delete_confirm", "Удалить резервную копию истории с сервера?"),
            Loc.T("s_sync_delete", "Удалить резервную копию"),
            Loc.T("common_cancel", "Отмена"));
        if (!confirmed) return;

        try
        {
            SetSyncBusy(true);
            await _historySync.DeleteAsync();
            await RefreshSyncStatusAsync();
            await DisplayAlert(
                Loc.T("s_sync_title", "Синхронизация истории"),
                Loc.T("s_sync_deleted", "Резервная копия удалена."),
                Loc.T("common_ok", "OK"));
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
        finally
        {
            SetSyncBusy(false);
        }
    }

    private async void OnEndpointChanged(object sender, EventArgs e)
    {
        if (EndpointPicker.SelectedIndex != 1)
        {
            _session.UsePrimaryEndpoint();
            ServerLabel.Text = _session.ServerUrl;
            return;
        }

        // Зеркало ещё не задано — спрашиваем адрес один раз.
        if (string.IsNullOrWhiteSpace(_session.MirrorServerUrl))
        {
            var entered = await DisplayPromptAsync(
                "Зеркало за рубежом",
                "Адрес зеркала (https://host:port). Зеркало только ретранслирует трафик.",
                "Сохранить",
                "Отмена",
                placeholder: "https://mirror.example.com:5443");

            if (string.IsNullOrWhiteSpace(entered) ||
                !AppSession.IsValidServerUrl(entered))
            {
                EndpointPicker.SelectedIndex = 0;
                return;
            }

            _session.SetMirror(entered);
        }

        _session.UseMirrorEndpoint();
        ServerLabel.Text = _session.ServerUrl;
    }

    private async void OnCheckServerClicked(object sender, EventArgs e)
    {
        try
        {
            var serverTime = await _apiClient.GetServerTimeAsync(_session.ServerUrl);
            await DisplayAlert(
                Loc.T("set_139", "Сервер доступен"),
                serverTime is null
                    ? Loc.T("set_141", "Сервер ответил, но время получить не удалось.")
                    : string.Format(Loc.T("set_fmt_008"), serverTime),
                "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_140", "Сервер недоступен"), ex.Message, "OK");
        }
    }

    private async void OnViewCrashLogClicked(object sender, EventArgs e)
    {
        var text = CrashLog.Read();
        if (text.Length > 4000) text = text[..4000] + "…";
        await DisplayAlert(Loc.T("s_crash_log_title", "Лог ошибок"), text, "OK");
    }

    private async void OnViewSecurityLogClicked(object sender, EventArgs e)
    {
        var text = CrashLog.ReadSecurity();
        if (text.Length > 4000) text = text[..4000] + "…";
        await DisplayAlert(
            Loc.T("s_security_log_view", "Журнал безопасности"),
            text,
            "OK");
    }

    private async void OnShareCrashLogClicked(object sender, EventArgs e)
    {
        try
        {
            var path = Path.Combine(FileSystem.CacheDirectory, "securechat-crash.log");
            await File.WriteAllTextAsync(path, CrashLog.ReadRedacted());
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = Loc.T("s_crash_log_title", "Лог ошибок"),
                File = new ShareFile(path)
            });
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("s_crash_log_title", "Лог ошибок"), ex.Message, "OK");
        }
    }

    private async void OnClearCrashLogClicked(object sender, EventArgs e)
    {
        CrashLog.Clear();
        await DisplayAlert(Loc.T("s_crash_log_title", "Лог ошибок"),
            Loc.T("s_crash_log_cleared", "Лог очищен."), "OK");
    }

    private async void OnCheckUpdateClicked(object sender, EventArgs e)
    {
        await _updates.CheckManuallyAsync(this);
        RefreshVersionUi();
    }

    private void OnVersionStateChanged() =>
        MainThread.BeginInvokeOnMainThread(RefreshVersionUi);

    private async Task RefreshVersionsAsync()
    {
        try
        {
            await _updates.RefreshServerInfoAsync();
        }
        catch
        {
            // Версия сервера необязательна для работы настроек.
        }

        MainThread.BeginInvokeOnMainThread(RefreshVersionUi);
    }

    private void RefreshVersionUi()
    {
        VersionClientLabel.Text = _updates.CurrentVersion;
        if (_updates.ServerVersionKnown)
        {
            VersionServerLabel.Text = _updates.ServerVersion;
        }
        else if (_updates.ServerVersionChecked)
        {
            VersionServerLabel.Text = Loc.T("version_server_unknown", "Версия сервера не определена");
        }
        else
        {
            VersionServerLabel.Text = "…";
        }

        if (_updates.ServerRequiresNewerClient)
        {
            VersionStatusLabel.Text = string.Format(
                Loc.T("version_server_requires_newer",
                    "Сервер требует версию клиента {0} или новее. Обновите приложение."),
                _updates.MinClientVersion);
            VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Danger");
            return;
        }

        switch (_updates.ClientState)
        {
            case UpdateClientState.UpdateAvailable:
                VersionStatusLabel.Text = string.Format(
                    Loc.T("version_status_update_available", "Доступно обновление {0}"),
                    _updates.LatestVersion);
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Accent");
                break;
            case UpdateClientState.UpToDate:
                VersionStatusLabel.Text = Loc.T("version_status_up_to_date", "Актуальная версия");
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Success");
                break;
            case UpdateClientState.Failed:
                VersionStatusLabel.Text = Loc.T("version_status_check_failed",
                    "Не удалось проверить обновления");
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Warning");
                break;
            default:
                VersionStatusLabel.Text = Loc.T("version_status_unchecked",
                    "Версия ещё не проверялась");
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
                break;
        }
    }

    private async void OnSessionsClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new SessionsPage());
    }

    private async void OnRevokeAllClicked(object sender, EventArgs e)
    {
        var confirmed = await DisplayAlert(
            Loc.T("s_auth_revoke_all", "Выйти со всех устройств"),
            Loc.T("s_auth_revoke_all_hint", "Все сессии, включая текущую, будут отозваны."),
            Loc.T("common_yes", "Да"),
            Loc.T("common_cancel", "Отмена"));
        if (!confirmed) return;

        try
        {
            await _apiClient.RevokeAllAsync(_session.ServerUrl, _session.Token!);
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
            return;
        }

        await _chatManager.ShutdownAsync();
        await _account.LogoutAsync();
        App.SetRoot(new NavigationPage(AppServices.Get<LoginPage>()));
    }

    private async void OnLogoutClicked(object sender, EventArgs e)
    {
        await _chatManager.ShutdownAsync();
        await _account.LogoutAsync();
        App.SetRoot(new NavigationPage(AppServices.Get<LoginPage>()));
    }

    private async void OnChangeAccountPasswordClicked(object sender, EventArgs e)
    {
        var current = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("set_165", "Текущий пароль"),
            Loc.T("set_023", "Введите пароль, с которым вы входите в аккаунт."));
        if (string.IsNullOrEmpty(current))
        {
            return;
        }

        var next = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("set_090", "Новый пароль"),
            Loc.T("set_079", "Не менее 8 символов. Он понадобится при следующем входе."));
        if (string.IsNullOrEmpty(next))
        {
            return;
        }

        var repeat = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("set_114", "Повторите пароль"),
            Loc.T("set_021", "Введите новый пароль ещё раз."),
            Loc.T("set_152", "Сменить пароль"));
        if (repeat is null)
        {
            return;
        }

        if (!string.Equals(next, repeat, StringComparison.Ordinal))
        {
            await DisplayAlert(Loc.T("set_110", "Пароли не совпадают"), Loc.T("set_091", "Новый пароль введён по-разному."), "OK");
            return;
        }

        try
        {
            await _account.ChangePasswordAsync(current, next);
            await DisplayAlert(
                Loc.T("set_111", "Пароль изменён"),
                Loc.T("set_053", "Пароль изменён. Другие устройства отозваны; на этом устройстве сессия обновлена автоматически."),
                "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_083", "Не удалось сменить пароль"), ex.Message, "OK");
        }
    }

    private async void OnDeleteClicked(object sender, EventArgs e)
    {
        var confirmed = await DisplayAlert(
            Loc.T("set_170", "Удалить аккаунт навсегда?"),
            "С сервера будут удалены аккаунт, переписка и вложения. Локальная история " +
            Loc.T("set_180", "и ключи устройства тоже будут стёрты. Восстановить данные невозможно."),
            Loc.T("set_171", "Удалить навсегда"),
            Loc.T("set_102", "Отмена"));

        if (!confirmed)
        {
            return;
        }

        var password = await PasswordPromptPage.ShowAsync(
            Navigation,
            Loc.T("set_116", "Подтвердите удаление"),
            Loc.T("set_022", "Введите пароль аккаунта. Это действие необратимо."),
            Loc.T("set_168", "Удалить аккаунт"));
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        try
        {
            await _account.DeleteAccountAsync(password);
            await _chatManager.ShutdownAsync();
            App.SetRoot(new NavigationPage(AppServices.Get<LoginPage>()));
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_084", "Не удалось удалить аккаунт"), ex.Message, "OK");
        }
    }

    // ============================================================
    // БЕЗОПАСНОСТЬ И ПРИВАТНОСТЬ
    // ============================================================

    private async void OnShowFingerprintClicked(object sender, EventArgs e)
    {
        var fingerprint = _session.Fingerprint;
        if (string.IsNullOrEmpty(fingerprint))
        {
            await DisplayAlert(Loc.T("set_016", "Безопасность"), Loc.T("set_105", "Отпечаток ключа недоступен."), "OK");
            return;
        }

        await Navigation.PushAsync(new FingerprintQrPage(fingerprint));

        // В реальном приложении здесь можно скопировать в буфер обмена
    }

    private async void OnHideOnlineToggled(object sender, ToggledEventArgs e)
    {
        _session.HideOnlineStatus = e.Value;
        await SavePrivacyAsync();
        await _chatManager.SetPresenceHiddenAsync(e.Value);
    }

    private async void OnHideReadToggled(object sender, ToggledEventArgs e)
    {
        _session.HideReadReceipts = e.Value;
        await SavePrivacyAsync();
    }

    private async void OnTypingToggled(object sender, ToggledEventArgs e)
    {
        _session.ShowTypingStatus = e.Value;
        await SavePrivacyAsync();
    }

    private async void OnPreviewToggled(object sender, ToggledEventArgs e)
    {
        _session.ShowNotificationPreview = e.Value;
        await SavePrivacyAsync();
    }

    private async void OnSoundsToggled(object sender, ToggledEventArgs e)
    {
        // При открытии страницы значение выставляется программно — не играем звук.
        var changed = e.Value != _session.SoundsEnabled;
        _session.SoundsEnabled = e.Value;
        await SavePrivacyAsync();

        if (changed && e.Value)
        {
            AppServices.Get<SoundService>().PlayNotification();
        }
    }

    private async void OnRingtoneClicked(object sender, EventArgs e)
    {
        var options = Ringtones.All.Select(item => item.Name).ToArray();
        var picked = await DisplayActionSheet(
            Loc.T("set_132", "Рингтон уведомлений"),
            Loc.T("set_102", "Отмена"),
            null,
            options);

        if (string.IsNullOrEmpty(picked) || picked == Loc.T("set_102", "Отмена"))
        {
            return;
        }

        var option = Ringtones.All.FirstOrDefault(item => item.Name == picked);
        if (option is null)
        {
            return;
        }

        _session.RingtoneId = option.Id;
        RingtoneButton.Text = option.Name;
        await SavePrivacyAsync();

        // У Android звук канала неизменяем: при смене тона пере-создаём канал,
        // чтобы фоновые уведомления тоже звучали выбранным рингтоном.
        AppServices.Get<NotificationService>().Initialize();

        // Прослушать выбранный тон сразу.
        AppServices.Get<SoundService>().Play(option.Id);
    }

    private async void OnContactsOnlyToggled(object sender, ToggledEventArgs e)
    {
        _session.AcceptOnlyFromContacts = e.Value;
        await SavePrivacyAsync();
    }

    private async void OnLinkPreviewToggled(object sender, ToggledEventArgs e)
    {
        _session.LinkPreviewEnabled = e.Value;
        await SavePrivacyAsync();
        UpdateLinkPreviewHint();
    }

    /// <summary>Подпись под переключателем превью: что делает опция сейчас.</summary>
    private void UpdateLinkPreviewHint()
    {
        LinkPreviewHintLabel.Text = _session.LinkPreviewEnabled
            ? Loc.T("set_026", "Включено — чат сам запросит заголовок и картинку ссылки у сайта; владелец сайта увидит ваш IP")
            : Loc.T("set_034", "Выключено — чат не заходит на сайты ссылок и не показывает карточки");
    }

    private async void OnBlockClicked(object sender, EventArgs e)
    {
        var name = BlockEntry.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return;
        }

        if (string.Equals(name, _session.Username, StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert(Loc.T("set_018", "Блокировка"), Loc.T("set_088", "Нельзя заблокировать самого себя."), "OK");
            return;
        }

        if (!_session.IsBlocked(name))
        {
            _session.BlockedUsernames.Add(name);
            await SavePrivacyAsync();
        }

        BlockEntry.Text = string.Empty;
        RefreshBlockedList();
    }

    private async void OnUnblockClicked(object sender, EventArgs e)
    {
        if (BlockedPicker.SelectedItem is not string name)
        {
            return;
        }

        _session.BlockedUsernames.RemoveAll(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase));
        await SavePrivacyAsync();
        RefreshBlockedList();
    }

    private void RefreshBlockedList()
    {
        BlockedPicker.Items.Clear();
        foreach (var name in _session.BlockedUsernames)
        {
            BlockedPicker.Items.Add(name);
        }

        BlockedPicker.Title = _session.BlockedUsernames.Count == 0
            ? Loc.T("set_160", "Список пуст")
            : Loc.T("set_030", "Выберите пользователя");
    }

    private void LoadDndUi()
    {
        var settings = DndScheduleService.Load();
        DndEnabledSwitch.IsToggled = settings.Enabled;
        DndOptionsPanel.IsVisible = settings.Enabled;
        var start = Math.Clamp(settings.StartMinutes, 0, 1439);
        var end = Math.Clamp(settings.EndMinutes, 0, 1439);
        DndStartPicker.Time = TimeSpan.FromMinutes(start);
        DndEndPicker.Time = TimeSpan.FromMinutes(end);
        DndAllowPrioritySwitch.IsToggled = settings.AllowPriority;
        DndAutoReplySwitch.IsToggled = settings.AutoReplyEnabled;
        DndAutoReplyEntry.Text = settings.AutoReplyText;
    }

    private void OnDndEnabledToggled(object? sender, ToggledEventArgs e)
    {
        if (_initializing) return;
        PersistDndUi();
    }

    private void OnDndOptionToggled(object? sender, ToggledEventArgs e)
    {
        if (_initializing) return;
        PersistDndUi();
    }

    private void OnDndTimeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_initializing || e.PropertyName != TimePicker.TimeProperty.PropertyName) return;
        PersistDndUi();
    }

    private void OnDndAutoReplyUnfocused(object? sender, FocusEventArgs e)
    {
        if (_initializing) return;
        PersistDndUi();
    }

    private void PersistDndUi()
    {
        var settings = new DndSettings
        {
            Enabled = DndEnabledSwitch.IsToggled,
            StartMinutes = Math.Clamp((int)DndStartPicker.Time.TotalMinutes, 0, 1439),
            EndMinutes = Math.Clamp((int)DndEndPicker.Time.TotalMinutes, 0, 1439),
            AllowPriority = DndAllowPrioritySwitch.IsToggled,
            AutoReplyEnabled = DndAutoReplySwitch.IsToggled,
            AutoReplyText = DndAutoReplyEntry.Text?.Trim() ?? string.Empty
        };
        DndScheduleService.Save(settings);
        DndOptionsPanel.IsVisible = settings.Enabled;
    }

    private Task SavePrivacyAsync() =>
        PrivacyStore.SaveAsync(_session, AppServices.Get<SecretStore>());

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_versionSubscribed)
        {
            _versionSubscribed = false;
            _updates.StateChanged -= OnVersionStateChanged;
        }

        try
        {
            AppServices.Get<SoundService>().StopCallRingtone();
        }
        catch
        {
            // ignore
        }
    }

    private async void OnCallRingtoneClicked(object? sender, EventArgs e)
    {
        var options = CallRingtones.Ids.Select(CallRingtones.NameOf).ToArray();
        var cancel = Loc.T("set_102", "Отмена");
        var choice = await DisplayActionSheet(
            Loc.T("call_ringtone_title", "Рингтон звонка"),
            cancel,
            null,
            options);
        if (string.IsNullOrEmpty(choice) || choice == cancel)
        {
            return;
        }

        var index = Array.IndexOf(options, choice);
        if (index < 0)
        {
            return;
        }

        var id = CallRingtones.Ids[index];
        _session.CallRingtoneId = id;
        await SavePrivacyAsync();
        CallRingtoneButton.Text = CallRingtones.NameOf(id);
        AppServices.Get<SoundService>().PlayCallRingtonePreview(id);
    }

    private async void OnVaultClicked(object sender, EventArgs e) =>
        await Navigation.PushAsync(new VaultPage());

    private async void OnChangePasswordClicked(object sender, EventArgs e)
    {
        var secrets = AppServices.Get<SecretStore>();
        var hasPasscode = await PrivacyStore.HasPasscodeAsync(secrets);
        var changeLabel = Loc.T("pin_change", "Изменить PIN-код");
        var disableLabel = Loc.T("pin_disable", "Выключить PIN-код");
        var setupLabel = Loc.T("pin_setup", "Установить PIN-код");
        var autoLockMinutes = await PrivacyStore.GetAutoLockMinutesAsync(secrets);
        var autoLockLabel = Loc.T("pin_autolock", "Автоблокировка") + ": " + AutoLockLabel(autoLockMinutes);
        var lockNowLabel = Loc.T("pin_lock_now", "Заблокировать");
        var cancel = Loc.T("set_102", "Отмена");
        var options = hasPasscode
            ? new[] { lockNowLabel, changeLabel, disableLabel, autoLockLabel }
            : new[] { setupLabel };
        var choice = await DisplayActionSheet(
            Loc.T("set_062", "Код-пароль приложения"),
            cancel,
            null,
            options);

        if (string.IsNullOrEmpty(choice) || choice == cancel)
        {
            return;
        }

        if (!hasPasscode && choice == setupLabel)
        {
            await Navigation.PushAsync(new PinPage(PinPageMode.Setup));
            return;
        }

        if (hasPasscode && choice == changeLabel)
        {
            await Navigation.PushAsync(new PinPage(PinPageMode.Change));
            return;
        }

        if (hasPasscode && choice == lockNowLabel)
        {
            AppLockService.LockNow();
            return;
        }

        if (hasPasscode && choice == disableLabel)
        {
            await Navigation.PushAsync(new PinPage(PinPageMode.Disable));
            return;
        }

        if (hasPasscode && choice == autoLockLabel)
        {
            await ChooseAutoLockAsync(secrets);
        }
    }

    private async Task ChooseAutoLockAsync(SecretStore secrets)
    {
        var options = PrivacyStore.AutoLockOptions.Select(AutoLockLabel).ToArray();
        var cancel = Loc.T("set_102", "Отмена");
        var choice = await DisplayActionSheet(
            Loc.T("pin_autolock", "Автоблокировка"),
            cancel,
            null,
            options);
        if (string.IsNullOrEmpty(choice) || choice == cancel)
        {
            return;
        }

        var index = Array.IndexOf(options, choice);
        if (index < 0)
        {
            return;
        }

        await PrivacyStore.SetAutoLockMinutesAsync(secrets, PrivacyStore.AutoLockOptions[index]);
        await RefreshPinStatusAsync();
    }

    private static string AutoLockLabel(int minutes) => minutes switch
    {
        0 => Loc.T("pin_autolock_immediate", "Сразу при сворачивании"),
        1 => Loc.T("pin_autolock_1", "Через 1 минуту"),
        5 => Loc.T("pin_autolock_5", "Через 5 минут"),
        15 => Loc.T("pin_autolock_15", "Через 15 минут"),
        _ => Loc.T("pin_autolock_never", "Никогда")
    };

    private async Task RefreshPinStatusAsync()
    {
        try
        {
            var secrets = AppServices.Get<SecretStore>();
            if (!await PrivacyStore.HasPasscodeAsync(secrets))
            {
                PinStatusLabel.Text = Loc.T("pin_status_off", "PIN-код не установлен");
                return;
            }

            var minutes = await PrivacyStore.GetAutoLockMinutesAsync(secrets);
            PinStatusLabel.Text = string.Format(
                Loc.T("pin_status_on", "PIN-код включён · автоблокировка: {0}"),
                AutoLockLabel(minutes));
        }
        catch
        {
            PinStatusLabel.Text = Loc.T("set_044", "Запрашивать код при запуске приложения");
        }
    }


    private async void OnCheckBackupClicked(object sender, EventArgs e)
    {
        var password = BackupPasswordEntry.Text;
        if (string.IsNullOrWhiteSpace(password))
        {
            await DisplayAlert(Loc.T("backup_title", "Key backup"), Loc.T("backup_need_password", "Enter a password."), "OK");
            return;
        }
        try
        {
            var payload = await _keyBackup.ExportAsync(password);
            var restored = await _keyBackup.ImportAsync(payload, password, _session.Username);
            var ok = string.Equals(restored.SigningPublicKey, _session.Identity!.SigningPublicKey, StringComparison.Ordinal);
            await DisplayAlert(Loc.T("backup_title", "Key backup"),
                ok ? Loc.T("backup_check_ok", "Backup verified: encryption and password are correct.")
                   : Loc.T("backup_check_fail", "Backup check failed: keys do not match."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Error"), ex.Message, "OK");
        }
    }

    private async void OnExportKeysClicked(object sender, EventArgs e)
    {
        var password = BackupPasswordEntry.Text;
        if (string.IsNullOrWhiteSpace(password))
        {
            await DisplayAlert(Loc.T("backup_title", "Key backup"), Loc.T("backup_need_password", "Enter a password."), "OK");
            return;
        }
        try
        {
            var payload = await _keyBackup.ExportAsync(password);
            await Clipboard.Default.SetTextAsync(payload);
            await DisplayAlert(Loc.T("backup_title", "Key backup"),
                Loc.T("backup_exported", "Encrypted backup copied to clipboard. Save it in a safe place."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Error"), ex.Message, "OK");
        }
    }

    private async void OnImportKeysClicked(object sender, EventArgs e)
    {
        var password = BackupPasswordEntry.Text;
        if (string.IsNullOrWhiteSpace(password))
        {
            await DisplayAlert(Loc.T("backup_title", "Key backup"), Loc.T("backup_need_password", "Enter a password."), "OK");
            return;
        }
        try
        {
            var payload = await Clipboard.Default.GetTextAsync();
            if (string.IsNullOrWhiteSpace(payload))
            {
                await DisplayAlert(Loc.T("backup_title", "Key backup"), Loc.T("backup_clipboard_empty", "Clipboard is empty."), "OK");
                return;
            }

            var confirmed = await DisplayAlert(
                Loc.T("backup_title", "Key backup"),
                Loc.T("backup_import_warning", "Importing keys replaces the keys on this device. Continue?"),
                Loc.T("common_yes", "Yes"), Loc.T("common_no", "No"));
            if (!confirmed) return;

            var identity = await _keyBackup.ImportAsync(payload, password, _session.Username);
            _session.SetIdentity(identity);
            BackupPasswordEntry.Text = string.Empty;
            await DisplayAlert(Loc.T("backup_title", "Key backup"),
                Loc.T("backup_imported", "Keys restored. Restart the app to apply them everywhere."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Error"), ex.Message, "OK");
        }
    }

    private async void OnExportHistoryClicked(object sender, EventArgs e)
    {
        try
        {
            var data = await _localStore.ExportHistoryAsync();
            var base64 = Convert.ToBase64String(data);

            await Clipboard.Default.SetTextAsync(base64);
            await DisplayAlert(Loc.T("set_054", "История"), Loc.T("set_056", "История переписки скопирована в буфер обмена (base64)."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_109"), string.Format(Loc.T("set_fmt_010"), ex.Message), "OK");
        }
    }

    private async void OnImportHistoryClicked(object sender, EventArgs e)
    {
        try
        {
            var base64 = await Clipboard.Default.GetTextAsync();
            if (string.IsNullOrWhiteSpace(base64))
            {
                await DisplayAlert(Loc.T("set_054", "История"), Loc.T("set_019", "Буфер обмена пуст."), "OK");
                return;
            }

            var data = Convert.FromBase64String(base64);
            await _localStore.ImportHistoryAsync(data);
            await DisplayAlert(Loc.T("set_054", "История"), Loc.T("set_055", "История переписки импортирована из буфера обмена."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("set_109"), string.Format(Loc.T("set_fmt_011"), ex.Message), "OK");
        }
    }

    private async void OnTransportChanged(object sender, EventArgs e)
    {
        if (_initializing) return;
        _session.TransportMode = TransportPicker.SelectedIndex switch
        {
            1 => "SignalR",
            2 => "TCP",
            _ => Loc.T("set_009", "Авто")
        };

        await App.SaveAppearanceAsync();

        // Без модального окна: транспорт показывается рядом с переключателем.
        TransportHintLabel.Text =
            string.Format(Loc.T("set_fmt_012"), _session.TransportMode);
        TransportHintLabel.IsVisible = true;
    }

    private async Task RefreshSupportStarsAsync()
    {
        try
        {
            UpdateSupportStarsUi(await _stars.GetAsync());
        }
        catch
        {
            UpdateSupportStarsUi(null);
        }
    }

    private void UpdateSupportStarsUi(GitHubStarInfo? info)
    {
        if (SettingsStarCount is null) return;
        SettingsStarCount.Text = info is null ? "—" : "★ " + info.Stars.ToString("N0");
    }

    private async void OnSettingsRefreshStarsClicked(object? sender, EventArgs e)
    {
        try { UpdateSupportStarsUi(await _stars.GetAsync(force: true)); }
        catch { UpdateSupportStarsUi(null); }
    }

    private async void OnSettingsStarClicked(object? sender, EventArgs e)
    {
        try { await Browser.OpenAsync(_stars.RepoUrl, BrowserLaunchMode.SystemPreferred); }
        catch { await DisplayAlert(Loc.T("about_title", "О проекте и поддержка"), _stars.RepoUrl, Loc.T("common_ok", "ОК")); }
    }

    private async void OnSettingsSupportClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new AboutSupportPage());
}
