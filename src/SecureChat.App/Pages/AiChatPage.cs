using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Layouts;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>AI-ассистент: список диалогов слева, переписка по центру, ввод внизу.</summary>
public sealed class AiChatPage : ContentPage
{
    private readonly AiService _ai = AppServices.Get<AiService>();
    private readonly AiSettingsService _aiSettings = AppServices.Get<AiSettingsService>();
    private readonly AiChatStore _store = AppServices.Get<AiChatStore>();

    private List<AiChatSession> _sessions = new();
    private AiChatSession? _current;
    private bool _busy;
    private readonly bool _isMobile = DeviceInfo.Platform == DevicePlatform.Android ||
                                      DeviceInfo.Platform == DevicePlatform.iOS;

    private VerticalStackLayout _leftPanel = null!;
    private Button _backdrop = null!;
    private Grid _header = null!;
    private VerticalStackLayout _inputPanel = null!;
    private readonly VerticalStackLayout _chatList = new() { Spacing = 4, Padding = new Thickness(6, 8) };
    private readonly VerticalStackLayout _bubbles = new() { Spacing = 6, Padding = new Thickness(10, 12) };
    private readonly ScrollView _chatsScroll;
    private readonly ScrollView _messagesScroll;
    private readonly Entry _entry = new()
    {
        Placeholder = Loc.T("ai_input_placeholder", "Спросите ассистента…"),
        Keyboard = Keyboard.Default,
        ReturnType = ReturnType.Send
    };
    private readonly Button _send = new()
    {
        ImageSource = "icon_send_white.png",
        WidthRequest = 44,
        HeightRequest = 44,
        MinimumWidthRequest = 44,
        Padding = 0,
        CornerRadius = 22,
        BackgroundColor = (Color)Application.Current!.Resources["Accent"],
        HorizontalOptions = LayoutOptions.End,
        VerticalOptions = LayoutOptions.Center
    };
    private readonly Label _chatTitle = new()
    {
        FontSize = 17,
        FontAttributes = FontAttributes.Bold,
        LineBreakMode = LineBreakMode.TailTruncation
    };
    private readonly Label _modelInfo = new()
    {
        FontSize = 12,
        TextColor = (Color)Application.Current!.Resources["TextMuted"]
    };
    private readonly Label _modelChipText = new()
    {
        FontSize = 12,
        FontAttributes = FontAttributes.Bold,
        TextColor = (Color)Application.Current!.Resources["Accent"],
        LineBreakMode = LineBreakMode.TailTruncation,
        MaximumWidthRequest = 220
    };
    private readonly FlexLayout _suggestions = new()
    {
        Direction = FlexDirection.Row,
        Wrap = FlexWrap.Wrap,
        JustifyContent = FlexJustify.Center,
        AlignItems = FlexAlignItems.Center,
        IsVisible = true,
        MaximumWidthRequest = 520,
        HorizontalOptions = LayoutOptions.Center
    };
    private double _chatWidth = 820;

    private readonly Border _thinkingBorder = new()
    {
        Padding = new Thickness(0),
        StrokeThickness = 0,
        IsVisible = false,
        HorizontalOptions = LayoutOptions.Start
    };
    private readonly Label _thinkingLabel = new()
    {
        Text = "Думаю…",
        FontSize = 13,
        TextColor = (Color)Application.Current!.Resources["TextMuted"]
    };
    private readonly Label _thoughtTime = new()
    {
        FontSize = 11,
        TextColor = (Color)Application.Current!.Resources["TextMuted"],
        VerticalOptions = LayoutOptions.Center,
        IsVisible = false
    };
    // Статус ИИ всегда занимает одну строку: поле ввода не прыгает,
    // когда ассистент начинает или заканчивает отвечать.
    private readonly Grid _statusStrip = new()
    {
        HeightRequest = 28,
        Margin = new Thickness(14, 0, 0, 0)
    };
    private readonly VerticalStackLayout _emptyHero = new()
    {
        Spacing = 8,
        HorizontalOptions = LayoutOptions.Center,
        VerticalOptions = LayoutOptions.Center,
        IsVisible = false
    };
    private readonly ActivityIndicator _thinkingSpinner = new()
    {
        IsRunning = false,
        HeightRequest = 16,
        WidthRequest = 16,
        Color = (Color)Application.Current!.Resources["Accent"]
    };
    private System.Diagnostics.Stopwatch? _thinkTimer;
    private CancellationTokenSource? _thinkingCts;
    private Button? _webButton;
    private bool _webSearchEnabled;
    private CancellationTokenSource? _sendCts;
    private readonly WebSearchService _webSearch = new WebSearchService(AppServices.Get<SearchSettingsService>());

    public AiChatPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");
        _send.SetDynamicResource(Button.TextColorProperty, "AccentText");
        _chatTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        _modelInfo.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        _send.SetDynamicResource(Button.BackgroundColorProperty, "Accent");
        _entry.Completed += async (_, _) =>
        {
            if (!_busy)
            {
                await SendTextAsync(_entry.Text?.Trim() ?? string.Empty);
            }
        };

        var screenWidth = DeviceDisplay.MainDisplayInfo.Width /
                          DeviceDisplay.MainDisplayInfo.Density;
        _chatWidth = _isMobile ? Math.Max(280, screenWidth - 24) : 820;

        _bubbles.Spacing = 18;
        _bubbles.Padding = new Thickness(4, 20);
        _bubbles.WidthRequest = _chatWidth;
        _bubbles.HorizontalOptions = LayoutOptions.Center;

        _chatsScroll = new ScrollView { Content = _chatList };
        _messagesScroll = new ScrollView
        {
            Content = _bubbles,
            VerticalOptions = LayoutOptions.FillAndExpand,
            HorizontalOptions = LayoutOptions.Center
        };

        Grid.SetColumn(_entry, 0);
        Grid.SetColumn(_send, 1);
        _send.Clicked += OnSendClicked;

        if (_isMobile)
        {
            ToolbarItems.Add(new ToolbarItem
            {
                Text = "☰",
                Command = new Command(() => ToggleSessions(true)),
                Order = ToolbarItemOrder.Primary,
                Priority = 1
            });
        }

        ToolbarItems.Add(new ToolbarItem
        {
            Text = "⚙",
            Command = new Command(async () =>
                await Navigation.PushAsync(new AiSettingsPage()))
        });

        var newChat = new Button
        {
            Text = Loc.T("ai_new_chat", "Новый чат"),
            Style = (Style)Application.Current!.Resources["PrimaryButton"],
            ImageSource = "icon_plus_white.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8),
            Margin = new Thickness(10, 10, 10, 6)
        };
        newChat.Clicked += OnNewChatClicked;

        var sessionsTitle = new Label
        {
            Text = Loc.T("ui_030", "Диалоги"),
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(14, 6, 14, 2)
        };
        sessionsTitle.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

        _leftPanel = new VerticalStackLayout
        {
            Spacing = 4,
            BackgroundColor = (Color)Application.Current!.Resources["Surface"],
            Children = { sessionsTitle, newChat, _chatsScroll }
        };
        if (_isMobile)
        {
            _leftPanel.WidthRequest = Math.Min(320, screenWidth * 0.82);
            _leftPanel.IsVisible = false;
        }
        else
        {
            _leftPanel.WidthRequest = 280;
        }

        AddSuggestion(Loc.T("ai_suggest_explain", "Объясни код"),
            Loc.T("ai_suggest_explain_prompt", "Объясни этот код простыми словами: "));
        AddSuggestion(Loc.T("ai_suggest_translate", "Переведи текст"),
            Loc.T("ai_suggest_translate_prompt", "Переведи на русский: "));
        AddSuggestion(Loc.T("ai_suggest_idea", "Придумай идею"),
            Loc.T("ai_suggest_idea_prompt", "Предложи 5 идей для: "));
        AddSuggestion(Loc.T("ai_suggest_short", "Сделай кратко"),
            Loc.T("ai_suggest_short_prompt", "Сократи текст до главного: "));

        _thinkingBorder.Content = new HorizontalStackLayout
        {
            Spacing = 8,
            VerticalOptions = LayoutOptions.Center,
            Children = { _thinkingSpinner, _thinkingLabel }
        };
        _thinkingBorder.VerticalOptions = LayoutOptions.Center;
        _statusStrip.Children.Add(_thinkingBorder);
        _statusStrip.Children.Add(_thoughtTime);

        var heroTitle = new Label
        {
            Text = Loc.T("ai_hero_title", "Чем могу помочь?"),
            FontSize = 28,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = (Color)Application.Current!.Resources["TextPrimary"]
        };
        var heroSubtitle = new Label
        {
            Text = Loc.T("ai_hero_subtitle",
                "Задайте вопрос — я отвечу с учётом выбранной модели и настроек."),
            FontSize = 14,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = (Color)Application.Current!.Resources["TextMuted"]
        };
        var heroBadge = new Border
        {
            WidthRequest = 64,
            HeightRequest = 64,
            HorizontalOptions = LayoutOptions.Center,
            BackgroundColor = (Color)Application.Current!.Resources["AccentSoft"],
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
            Content = new Label
            {
                Text = "AI",
                FontSize = 22,
                FontAttributes = FontAttributes.Bold,
                TextColor = (Color)Application.Current!.Resources["Accent"],
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            }
        };
        _emptyHero.Spacing = 12;
        _emptyHero.Children.Add(heroBadge);
        _emptyHero.Children.Add(heroTitle);
        _emptyHero.Children.Add(heroSubtitle);
        _emptyHero.Children.Add(_suggestions);
        _emptyHero.WidthRequest = Math.Min(540, _chatWidth);

        _header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(16, 10),
            HorizontalOptions = LayoutOptions.Center,
            WidthRequest = _chatWidth,
            BackgroundColor = (Color)Application.Current!.Resources["Surface"]
        };
        var titles = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center
        };
        titles.Children.Add(_chatTitle);
        titles.Children.Add(_modelInfo);
        _header.Children.Add(titles);

        _webButton = new Button
        {
            ImageSource = "nav_globe.png",
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0,
            CornerRadius = 20,
            BackgroundColor = Colors.Transparent,
            VerticalOptions = LayoutOptions.Center
        };
        _webButton.Clicked += (_, _) => ToggleWebSearch();
        _header.Children.Add(_webButton);
        Grid.SetColumn(_webButton, 1);

        var modelChip = new Border
        {
            BackgroundColor = (Color)Application.Current!.Resources["AccentSoft"],
            StrokeThickness = 0,
            Padding = new Thickness(10, 5),
            VerticalOptions = LayoutOptions.Center
        };
        modelChip.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 };
        modelChip.Content = new HorizontalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = "AI",
                    FontSize = 11,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = (Color)Application.Current!.Resources["Accent"],
                    VerticalOptions = LayoutOptions.Center
                },
                _modelChipText,
                new Label
                {
                    Text = "▾",
                    FontSize = 11,
                    TextColor = (Color)Application.Current!.Resources["Accent"],
                    VerticalOptions = LayoutOptions.Center
                }
            }
        };
        var modelTap = new TapGestureRecognizer();
        modelTap.Tapped += async (_, _) => await SelectModelAsync();
        modelChip.GestureRecognizers.Add(modelTap);
        _header.Children.Add(modelChip);
        Grid.SetColumn(modelChip, 2);

        var plus = new Button
        {
            ImageSource = "icon_plus.png",
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0,
            CornerRadius = 20,
            BackgroundColor = (Color)Application.Current!.Resources["AccentSoft"],
            VerticalOptions = LayoutOptions.Center
        };
        plus.Clicked += OnNewChatClicked;
        _header.Children.Add(plus);
        Grid.SetColumn(plus, 3);

        _inputPanel = new VerticalStackLayout
        {
            Spacing = 6,
            WidthRequest = _chatWidth,
            HorizontalOptions = LayoutOptions.Center,
            Padding = new Thickness(8, 4, 8, 14),
            Children =
            {
                _statusStrip,
                new Border
                {
                    BackgroundColor = (Color)Application.Current!.Resources["SurfaceAlt"],
                    StrokeThickness = 1,
                    Stroke = (Color)Application.Current!.Resources["BorderColor"],
                    Padding = new Thickness(14, 10),
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 24 },
                    Content = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) },
                        ColumnSpacing = 8,
                        Children = { _entry, _send }
                    }
                }
            }
        };

        // Строки: шапка / лента (*) / ввод — ввод всегда закреплён внизу.
        var right = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(),
                new(GridLength.Auto)
            }
        };
        right.Children.Add(_header);
        Grid.SetRow(_header, 0);
        right.Children.Add(_messagesScroll);
        Grid.SetRow(_messagesScroll, 1);
        right.Children.Add(_emptyHero);
        Grid.SetRow(_emptyHero, 1);
        right.Children.Add(_inputPanel);
        Grid.SetRow(_inputPanel, 2);
        right.SizeChanged += (_, _) => UpdateChatWidth(right.Width);

        if (_isMobile)
        {
            _backdrop = new Button
            {
                BackgroundColor = (Color)Application.Current!.Resources["Scrim"],
                Padding = 0,
                CornerRadius = 0,
                IsVisible = false
            };
            _backdrop.Clicked += (_, _) => ToggleSessions(false);
            Content = new Grid { Children = { right, _backdrop, _leftPanel } };
        }
        else
        {
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new(280),
                    new()
                },
                Children = { _leftPanel, right }
            };
            Grid.SetColumn(right, 1);
        }

        _ = InitializeAsync();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        UpdateModelInfo();
    }

    private void UpdateModelInfo()
    {
        var model = string.IsNullOrWhiteSpace(_aiSettings.Model) ? "—" : _aiSettings.Model;
        _modelInfo.Text = _aiSettings.Provider.Display;
        _modelChipText.Text = model;
    }

    /// <summary>Быстрый выбор модели из шапки без ухода в настройки.</summary>
    private async Task SelectModelAsync()
    {
        var picker = new AiModelPickerPage(_ai, _aiSettings);
        await Navigation.PushModalAsync(picker);
        var choice = await picker.Result;
        if (choice == AiModelPickerPage.SettingsSentinel)
        {
            await Navigation.PushAsync(new AiSettingsPage());
            return;
        }

        if (string.IsNullOrWhiteSpace(choice))
        {
            return;
        }

        _aiSettings.Model = choice;
        UpdateModelInfo();
    }

    private async Task InitializeAsync()
    {
        _sessions = await _store.LoadAsync();
        if (_sessions.Count == 0)
        {
            await _store.CreateAsync();
            _sessions = await _store.LoadAsync();
        }
        _current = _sessions
            .OrderByDescending(item => item.IsFavorite)
            .ThenByDescending(item => item.UpdatedAtUnixMs)
            .First();
        RefreshChatList();
        RenderCurrent();
    }

    private void RefreshChatList()
    {
        _chatList.Children.Clear();
        foreach (var chat in _sessions
                     .OrderByDescending(item => item.IsFavorite)
                     .ThenByDescending(item => item.UpdatedAtUnixMs))
        {
            var star = new Button
            {
                Text = chat.IsFavorite ? "★" : "☆",
                FontSize = 18,
                WidthRequest = 34,
                MinimumWidthRequest = 34,
                HeightRequest = 34,
                MinimumHeightRequest = 34,
                Padding = 0,
                CornerRadius = 10,
                BackgroundColor = Colors.Transparent,
                TextColor = (Color)Application.Current!.Resources[
                    chat.IsFavorite ? "Accent" : "TextMuted"],
                VerticalOptions = LayoutOptions.Center
            };
            star.Clicked += async (_, _) =>
            {
                await _store.ToggleFavoriteAsync(chat.Id);
                RefreshChatList();
            };

            var title = new Label
            {
                Text = string.IsNullOrWhiteSpace(chat.Title)
                    ? Loc.T("ai_new_chat", "Новый чат")
                    : chat.Title,
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = LayoutOptions.Center
            };
            title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            var selectTap = new TapGestureRecognizer();
            selectTap.Tapped += (_, _) => SelectChat(chat);
            title.GestureRecognizers.Add(selectTap);

            var delete = new Button
            {
                ImageSource = "icon_trash_light.png",
                WidthRequest = 32,
                MinimumWidthRequest = 32,
                HeightRequest = 32,
                Padding = 0,
                CornerRadius = 10,
                BackgroundColor = Colors.Transparent,
                VerticalOptions = LayoutOptions.Center
            };
            delete.Clicked += async (_, _) =>
            {
                await _store.DeleteAsync(chat.Id);
                _sessions = await _store.LoadAsync();
                _current = _sessions.First();
                RefreshChatList();
                RenderCurrent();
            };

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new(GridLength.Auto), new(), new(GridLength.Auto)
                },
                ColumnSpacing = 4,
                Padding = new Thickness(6, 8),
                BackgroundColor = ReferenceEquals(chat, _current)
                    ? (Color)Application.Current!.Resources["AccentSoft"]
                    : Colors.Transparent
            };
            row.Children.Add(star);
            row.Children.Add(title);
            row.Children.Add(delete);
            Grid.SetColumn(title, 1);
            Grid.SetColumn(delete, 2);

            var border = new Border
            {
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                Content = row,
                Margin = new Thickness(2, 1)
            };
            border.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SelectChat(chat)) });
            _chatList.Children.Add(border);
        }
    }

    private void ToggleWebSearch()
    {
        _webSearchEnabled = !_webSearchEnabled;
        if (_webButton is null) return;
        _webButton.BackgroundColor = _webSearchEnabled
            ? (Color)Application.Current!.Resources["AccentSoft"]
            : Colors.Transparent;
        _webButton.TextColor = _webSearchEnabled
            ? (Color)Application.Current!.Resources["Accent"]
            : (Color)Application.Current!.Resources["TextMuted"];
    }

    private async Task CycleThinkingTextAsync(CancellationToken token)
    {
        var phrases = new[]
        {
            Loc.T("ai_think_1", "🤖 Думаю…"),
            Loc.T("ai_think_2", "🔎 Пытаюсь найти ответ…"),
            Loc.T("ai_think_3", "🧠 Собираю мысли…")
        };

        var index = 0;
        while (!token.IsCancellationRequested)
        {
            var phrase = phrases[index % phrases.Length];
            MainThread.BeginInvokeOnMainThread(() => _thinkingLabel.Text = phrase);
            index++;
            try { await Task.Delay(900, token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private Border AddStreamingPlaceholder(out Label label)
    {
        var normal = (Color)Application.Current!.Resources["TextPrimary"];
        label = new Label
        {
            LineBreakMode = LineBreakMode.WordWrap,
            FontSize = 15,
            TextColor = normal,
            FormattedText = AiMarkdown.ToFormatted(string.Empty, normal,
                (Color)Application.Current!.Resources["Accent"])
        };

        var bubble = new Border
        {
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            StrokeThickness = 0,
            Padding = new Thickness(16, 12),
            MaximumWidthRequest = Math.Min(720, _chatWidth - 40),
            HorizontalOptions = LayoutOptions.Start,
            Margin = new Thickness(4, 6, 80, 6)
        };
        bubble.SetDynamicResource(Border.BackgroundColorProperty, "MessageThem");
        bubble.Content = label;
        _bubbles.Children.Add(bubble);
        _ = ScrollToEndAsync();
        return bubble;
    }

    private void AddSuggestion(string label, string prompt)
    {
        var button = new Button
        {
            Text = label,
            Style = (Style)Application.Current!.Resources["ChipButton"],
            Margin = new Thickness(3)
        };
        button.Clicked += (_, _) =>
        {
            _entry.Text = prompt;
            _entry.CursorPosition = prompt.Length;
            _entry.Focus();
        };
        _suggestions.Children.Add(button);
    }

    private void UpdateChatWidth(double hostWidth)
    {
        if (hostWidth <= 0) return;
        var target = Math.Min(820, hostWidth - 32);
        if (Math.Abs(target - _chatWidth) < 1) return;
        _chatWidth = target;
        _bubbles.WidthRequest = target;
        _header.WidthRequest = target;
        _inputPanel.WidthRequest = target;
        _emptyHero.WidthRequest = Math.Min(520, target);
    }

    private void ToggleSessions(bool show)
    {
        if (!_isMobile) return;
        var distance = _leftPanel.WidthRequest > 0 ? _leftPanel.WidthRequest : 320;
        _ = UiMotion.DrawerToggleAsync(_leftPanel, _backdrop, show, distance);
    }

    private void SelectChat(AiChatSession chat)
    {
        if (!ReferenceEquals(_current, chat))
        {
            _sendCts?.Cancel();
        }

        _current = chat;
        ToggleSessions(false);
        RefreshChatList();
        RenderCurrent();
    }

    private async void OnNewChatClicked(object? sender, EventArgs e)
    {
        _sendCts?.Cancel();
        _current = await _store.CreateAsync();
        _sessions = await _store.LoadAsync();
        ToggleSessions(false);
        RefreshChatList();
        RenderCurrent();
        _entry.Focus();
    }

    private void RenderCurrent()
    {
        _bubbles.Children.Clear();
        UpdateModelInfo();
        _chatTitle.Text = _current?.Title ?? Loc.T("ai_new_chat", "Новый чат");
        var empty = _current is null || _current.Messages.Count == 0;
        _suggestions.IsVisible = empty;
        _emptyHero.IsVisible = empty;
        _messagesScroll.IsVisible = !empty;
        _thoughtTime.IsVisible = false;
        _thinkingBorder.IsVisible = false;

        if (empty)
        {
            return;
        }

        foreach (var message in _current.Messages)
        {
            AddBubble(message.Content, mine: message.Role == "user");
        }
        // Один скролл на всю отрисованную историю, а не на каждый пузырь.
        _ = ScrollToEndAsync();
    }

    private void AddBubble(string text, bool mine, bool error = false,
        bool animate = false, bool scroll = false)
    {
        var normalColor = error
            ? (Color)Application.Current!.Resources["Danger"]
            : (Color)Application.Current!.Resources["TextPrimary"];
        var label = new Label
        {
            LineBreakMode = LineBreakMode.WordWrap,
            FontSize = 15,
            FormattedText = AiMarkdown.ToFormatted(
                string.IsNullOrWhiteSpace(text) ? "…" : text,
                normalColor,
                (Color)Application.Current!.Resources["Accent"])
        };
        label.SetDynamicResource(Label.TextColorProperty, error ? "Danger" : "TextPrimary");

        var border = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            StrokeThickness = 0,
            Padding = new Thickness(16, 12),
            MaximumWidthRequest = Math.Min(720, _chatWidth - 40),
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            Margin = mine ? new Thickness(80, 6, 4, 6) : new Thickness(4, 6, 80, 6),
            Content = label
        };
        border.SetDynamicResource(Border.BackgroundColorProperty,
            error ? "DangerSoft" : mine ? "MessageMe" : "MessageThem");

        _bubbles.Children.Add(border);
        if (animate && UiMotion.Enabled)
        {
            border.Opacity = 0;
            void OnLoaded(object? _, EventArgs __)
            {
                border.Loaded -= OnLoaded;
                _ = UiMotion.BubbleAppearAsync(border);
            }
            border.Loaded += OnLoaded;
        }

        if (scroll)
        {
            _ = ScrollToEndAsync();
        }
    }

    /// <summary>Ссылки на источники веб-поиска под ответом ассистента.</summary>
    private void AddSources(IReadOnlyList<WebSearchResult> results)
    {
        if (results.Count == 0)
        {
            return;
        }

        var panel = new VerticalStackLayout
        {
            Spacing = 2,
            MaximumWidthRequest = Math.Min(720, _chatWidth - 40),
            HorizontalOptions = LayoutOptions.Start,
            Margin = new Thickness(10, 0, 80, 8)
        };
        panel.Children.Add(new Label
        {
            Text = Loc.T("ai_sources", "Источники"),
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            TextColor = (Color)Application.Current!.Resources["TextMuted"]
        });

        foreach (var result in results.Take(5))
        {
            if (string.IsNullOrWhiteSpace(result.Url))
            {
                continue;
            }

            var link = new Label
            {
                Text = "• " + (string.IsNullOrWhiteSpace(result.Title) ? result.Url : result.Title),
                FontSize = 11,
                TextColor = (Color)Application.Current!.Resources["Accent"],
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var url = result.Url;
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                try { await Launcher.Default.OpenAsync(new Uri(url)); }
                catch { }
            };
            link.GestureRecognizers.Add(tap);
            panel.Children.Add(link);
        }

        _bubbles.Children.Add(panel);
        _ = ScrollToEndAsync();
    }

    private bool IsNearBottom() =>
        _messagesScroll.ContentSize.Height <= 0 ||
        _messagesScroll.ScrollY + _messagesScroll.Height >=
        _messagesScroll.ContentSize.Height - 80;

    private async Task ScrollToEndAsync()
    {
        try { await _messagesScroll.ScrollToAsync(_bubbles, ScrollToPosition.End, false); }
        catch { }
    }

    private async void OnSendClicked(object? sender, EventArgs e)
    {
        if (_busy)
        {
            // Кнопка во время ответа работает как «Стоп».
            _sendCts?.Cancel();
            return;
        }

        await SendTextAsync(_entry.Text?.Trim() ?? string.Empty);
    }

    private async Task SendTextAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || _busy || _current is null) return;

        // Фиксируем сессию: пользователь может переключить диалог,
        // пока стримится ответ, и он не должен попасть в чужую историю.
        var session = _current;

        _emptyHero.IsVisible = false;
        _suggestions.IsVisible = true;
        _thoughtTime.IsVisible = false;
        _thinkingBorder.IsVisible = true;
        _thinkingSpinner.IsRunning = true;
        _thinkTimer = System.Diagnostics.Stopwatch.StartNew();
        _thinkingCts?.Cancel();
        _thinkingCts = new CancellationTokenSource();
        _ = CycleThinkingTextAsync(_thinkingCts.Token);
        _sendCts?.Cancel();
        _sendCts = new CancellationTokenSource();
        var token = _sendCts.Token;
        _busy = true;
        session.Messages.Add(new AiChatMessage("user", text));
        if (session.Messages.Count(item => item.Role == "user") == 1)
        {
            session.Title = text.Length > 28 ? text[..28] + "…" : text;
        }
        await _store.TouchAsync(session);
        _entry.Text = string.Empty;
        _send.Text = "■";
        _send.IsEnabled = true;
        AddBubble(text, mine: true, animate: true, scroll: true);
        RefreshChatList();

        var placeholder = AddStreamingPlaceholder(out var placeholderLabel);
        var streamed = string.Empty;
        IReadOnlyList<WebSearchResult> webResults = Array.Empty<WebSearchResult>();

        try
        {
            var prompt = text;
            if (_webSearchEnabled)
            {
                MainThread.BeginInvokeOnMainThread(() => _thinkingLabel.Text =
                    Loc.T("ai_think_web", "🌐 Ищу в интернете…"));

                var web = await _webSearch.SearchAsync(text, token);
                webResults = web;
                if (web.Count > 0)
                {
                    var lines = web.Select(item =>
                        $"- {item.Title}: {item.Snippet}\n  {item.Url}");
                    prompt = text + "\n\n" +
                        Loc.T("ai_web_context", "Используй результаты веб-поиска и укажи источники:\n") +
                        string.Join("\n", lines);
                }
            }

            var history = session.Messages
                .Take(session.Messages.Count - 1)
                .ToList();

            try
            {
                streamed = await _ai.SendStreamAsync(prompt, history, chunk =>
                {
                    streamed += chunk;
                    var normal = (Color)Application.Current!.Resources["TextPrimary"];
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        placeholderLabel.FormattedText = AiMarkdown.ToFormatted(
                            streamed, normal,
                            (Color)Application.Current!.Resources["Accent"]);
                        if (IsNearBottom())
                        {
                            _ = ScrollToEndAsync();
                        }
                    });
                }, token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Некоторые провайдеры не поддерживают stream — обычный запрос.
                streamed = await _ai.SendAsync(prompt, history, token);
            }

            if (string.IsNullOrWhiteSpace(streamed))
            {
                throw new InvalidOperationException(
                    Loc.T("ai_empty_reply", "Ассистент вернул пустой ответ."));
            }

            var normalColor = (Color)Application.Current!.Resources["TextPrimary"];
            MainThread.BeginInvokeOnMainThread(() =>
                placeholderLabel.FormattedText = AiMarkdown.ToFormatted(
                    streamed, normalColor,
                    (Color)Application.Current!.Resources["Accent"]));

            session.Messages.Add(new AiChatMessage("assistant", streamed));
            await _store.TouchAsync(session);
            RefreshChatList();
            if (ReferenceEquals(_current, session))
            {
                AddSources(webResults);
            }
        }
        catch (OperationCanceledException)
        {
            if (string.IsNullOrWhiteSpace(streamed))
            {
                _bubbles.Children.Remove(placeholder);
            }
            else
            {
                // Оставляем уже полученный текст: пользователь сам остановил ответ.
                session.Messages.Add(new AiChatMessage("assistant", streamed));
                await _store.TouchAsync(session);
                RefreshChatList();
            }
        }
        catch (Exception ex)
        {
            _bubbles.Children.Remove(placeholder);
            if (ReferenceEquals(_current, session))
            {
                AddBubble(ex.Message, mine: false, error: true, animate: true, scroll: true);
            }
        }
        finally
        {
            _thinkingCts?.Cancel();
            var seconds = _thinkTimer?.Elapsed.TotalSeconds ?? 0;
            _thinkingBorder.IsVisible = false;
            _thinkingSpinner.IsRunning = false;
            _thoughtTime.Text = string.Format(
                Loc.T("ai_thought_time", "Ассистент подумал {0:0.0} с"), seconds);
            _thoughtTime.IsVisible = seconds > 0.3;
            _send.Text = "➤";
            _send.IsEnabled = true;
            _busy = false;
            UpdateModelInfo();
        }
    }

    protected override void OnDisappearing()
    {
        _sendCts?.Cancel();
        _thinkingCts?.Cancel();
        base.OnDisappearing();
    }
}
