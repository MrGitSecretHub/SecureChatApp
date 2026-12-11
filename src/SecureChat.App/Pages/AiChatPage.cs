using Microsoft.Maui.Controls.Shapes;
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
    private readonly VerticalStackLayout _chatList = new() { Spacing = 4, Padding = new Thickness(6, 8) };
    private readonly VerticalStackLayout _bubbles = new() { Spacing = 6, Padding = new Thickness(10, 12) };
    private readonly ScrollView _chatsScroll;
    private readonly ScrollView _messagesScroll;
    private readonly Entry _entry = new()
    {
        Placeholder = Loc.T("ai_input_placeholder", "Спросите ассистента…"),
        Keyboard = Keyboard.Default
    };
    private readonly Button _send = new()
    {
        Text = "➤",
        WidthRequest = 44,
        HeightRequest = 44,
        MinimumWidthRequest = 44,
        Padding = 0,
        CornerRadius = 22,
        TextColor = Colors.White,
        BackgroundColor = (Color)Application.Current!.Resources["Accent"],
        HorizontalOptions = LayoutOptions.End,
        VerticalOptions = LayoutOptions.Center
    };
    private readonly Label _typing = new()
    {
        Text = Loc.T("ai_typing", "Ассистент печатает…"),
        IsVisible = false,
        FontSize = 12,
        TextColor = (Color)Application.Current!.Resources["TextMuted"],
        Margin = new Thickness(14, 2, 0, 0)
    };
    private readonly Label _chatTitle = new()
    {
        FontSize = 15,
        FontAttributes = FontAttributes.Bold,
        LineBreakMode = LineBreakMode.TailTruncation
    };
    private readonly Label _modelInfo = new()
    {
        FontSize = 11,
        TextColor = (Color)Application.Current!.Resources["TextMuted"]
    };
    private readonly HorizontalStackLayout _suggestions = new()
    {
        Spacing = 6,
        IsVisible = false,
        HorizontalOptions = LayoutOptions.Center
    };
    private double _chatWidth = 820;

    private readonly Border _thinkingBorder = new()
    {
        Padding = new Thickness(12, 6),
        StrokeThickness = 0,
        IsVisible = false,
        HorizontalOptions = LayoutOptions.Start
    };
    private readonly Label _thinkingLabel = new()
    {
        Text = "🤖 Думаю…",
        FontSize = 13,
        TextColor = (Color)Application.Current!.Resources["TextMuted"]
    };
    private readonly Label _thoughtTime = new()
    {
        FontSize = 11,
        TextColor = (Color)Application.Current!.Resources["TextMuted"],
        IsVisible = false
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
    private readonly WebSearchService _webSearch = new();

    public AiChatPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");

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
            Text = "＋ " + Loc.T("ai_new_chat", "Новый чат"),
            Style = (Style)Application.Current!.Resources["SecondaryButton"],
            Margin = new Thickness(10, 10, 10, 4)
        };
        newChat.Clicked += OnNewChatClicked;

        _leftPanel = new VerticalStackLayout
        {
            Spacing = 2,
            BackgroundColor = (Color)Application.Current!.Resources["SurfaceAlt"],
            Children = { newChat, _chatsScroll }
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

        var heroTitle = new Label
        {
            Text = Loc.T("ai_hero_title", "Чем могу помочь?"),
            FontSize = 26,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = (Color)Application.Current!.Resources["TextPrimary"]
        };
        var heroSubtitle = new Label
        {
            Text = Loc.T("ai_hero_subtitle",
                "Задайте вопрос — я отвечу с учётом выбранной модели и настроек."),
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = (Color)Application.Current!.Resources["TextMuted"]
        };
        _emptyHero.Children.Add(heroTitle);
        _emptyHero.Children.Add(heroSubtitle);
        _emptyHero.WidthRequest = Math.Min(520, _chatWidth);

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(18, 12),
            HorizontalOptions = LayoutOptions.Center,
            WidthRequest = _chatWidth
        };
        var titles = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center
        };
        titles.Children.Add(_chatTitle);
        titles.Children.Add(_modelInfo);
        header.Children.Add(titles);

        _webButton = new Button
        {
            Text = "🌐",
            FontSize = 18,
            WidthRequest = 38,
            HeightRequest = 38,
            Padding = 0,
            CornerRadius = 19,
            BackgroundColor = Colors.Transparent,
            TextColor = (Color)Application.Current!.Resources["TextMuted"],
            VerticalOptions = LayoutOptions.Center
        };
        _webButton.Clicked += (_, _) => ToggleWebSearch();
        header.Children.Add(_webButton);
        Grid.SetColumn(_webButton, 1);

        var modelChip = new Label
        {
            Text = "✨",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center
        };
        var modelTap = new TapGestureRecognizer();
        modelTap.Tapped += (_, _) => _ = Navigation.PushAsync(new AiSettingsPage());
        modelChip.GestureRecognizers.Add(modelTap);
        header.Children.Add(modelChip);
        Grid.SetColumn(modelChip, 2);

        var plus = new Button
        {
            Text = "＋",
            FontSize = 20,
            WidthRequest = 38,
            HeightRequest = 38,
            Padding = 0,
            CornerRadius = 19,
            BackgroundColor = (Color)Application.Current!.Resources["AccentSoft"],
            TextColor = (Color)Application.Current!.Resources["Accent"],
            VerticalOptions = LayoutOptions.Center
        };
        plus.Clicked += OnNewChatClicked;
        header.Children.Add(plus);
        Grid.SetColumn(plus, 3);

        var inputPanel = new VerticalStackLayout
        {
            Spacing = 6,
            WidthRequest = _chatWidth,
            HorizontalOptions = LayoutOptions.Center,
            Padding = new Thickness(8, 4, 8, 14),
            Children =
            {
                _suggestions,
                _thinkingBorder,
                _typing,
                _thoughtTime,
                new Border
                {
                    BackgroundColor = (Color)Application.Current!.Resources["SurfaceAlt"],
                    StrokeThickness = 1,
                    Stroke = (Color)Application.Current!.Resources["BorderColor"],
                    Padding = new Thickness(14, 8),
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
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
        right.Children.Add(header);
        Grid.SetRow(header, 0);
        right.Children.Add(_messagesScroll);
        Grid.SetRow(_messagesScroll, 1);
        right.Children.Add(_emptyHero);
        Grid.SetRow(_emptyHero, 1);
        right.Children.Add(inputPanel);
        Grid.SetRow(inputPanel, 2);
        right.SizeChanged += (_, _) => UpdateChatWidth(right.Width);

        if (_isMobile)
        {
            _backdrop = new Button
            {
                BackgroundColor = Color.FromArgb("#99000000"),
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
        _modelInfo.Text = string.Format(
            Loc.T("ai_model_info_fmt", "{0} · {1}"),
            _aiSettings.Provider.Display,
            string.IsNullOrWhiteSpace(_aiSettings.Model) ? "—" : _aiSettings.Model);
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
                Text = chat.IsFavorite ? "⭐" : "☆",
                FontSize = 16,
                WidthRequest = 32,
                MinimumWidthRequest = 32,
                Padding = 0,
                BackgroundColor = Colors.Transparent,
                TextColor = (Color)Application.Current!.Resources["TextPrimary"],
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
                FontSize = 12,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = LayoutOptions.Center
            };
            var selectTap = new TapGestureRecognizer();
            selectTap.Tapped += (_, _) => SelectChat(chat);
            title.GestureRecognizers.Add(selectTap);

            var delete = new Button
            {
                Text = "🗑️",
                FontSize = 14,
                WidthRequest = 32,
                MinimumWidthRequest = 32,
                Padding = 0,
                BackgroundColor = Colors.Transparent,
                TextColor = (Color)Application.Current!.Resources["TextMuted"],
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
                Padding = new Thickness(4, 6),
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
                StrokeShape = new RoundRectangle { CornerRadius = 8 },
                Content = row,
                Margin = new Thickness(2, 1)
            };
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

    private Label AddStreamingPlaceholder()
    {
        var normal = (Color)Application.Current!.Resources["TextPrimary"];
        var label = new Label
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
        return label;
    }

    private void AddSuggestion(string label, string prompt)
    {
        var button = new Button
        {
            Text = label,
            FontSize = 12,
            Padding = new Thickness(10, 4),
            CornerRadius = 12,
            BackgroundColor = (Color)Application.Current!.Resources["SurfaceAlt"],
            TextColor = (Color)Application.Current!.Resources["TextMuted"]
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
    }

    private void ToggleSessions(bool show)
    {
        if (!_isMobile) return;
        _leftPanel.IsVisible = show;
        _backdrop.IsVisible = show;
    }

    private void SelectChat(AiChatSession chat)
    {
        _current = chat;
        ToggleSessions(false);
        RefreshChatList();
        RenderCurrent();
    }

    private async void OnNewChatClicked(object? sender, EventArgs e)
    {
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
        _chatTitle.Text = _current?.Title ?? Loc.T("ai_new_chat", "Новый чат");
        var empty = _current is null || _current.Messages.Count == 0;
        _suggestions.IsVisible = true;
        _emptyHero.IsVisible = empty;

        if (empty)
        {
            AddBubble(Loc.T("ai_welcome", "Привет! Я ассистент SecureChat. Задайте вопрос."), mine: false);
            return;
        }

        foreach (var message in _current.Messages)
        {
            AddBubble(message.Content, mine: message.Role == "user");
        }
        _ = ScrollToEndAsync();
    }

    private void AddBubble(string text, bool mine, bool error = false)
    {
        var normalColor = error
            ? Color.FromArgb("#FF8A80")
            : (Color)Application.Current!.Resources["TextPrimary"];
        var label = new Label
        {
            LineBreakMode = LineBreakMode.WordWrap,
            FontSize = 15,
            TextColor = normalColor,
            FormattedText = AiMarkdown.ToFormatted(
                string.IsNullOrWhiteSpace(text) ? "…" : text,
                normalColor,
                (Color)Application.Current!.Resources["Accent"])
        };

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
        if (error)
        {
            border.BackgroundColor = Color.FromArgb("#4A2626");
        }
        else
        {
            border.SetDynamicResource(Border.BackgroundColorProperty,
                mine ? "MessageMe" : "MessageThem");
        }

        _bubbles.Children.Add(border);
        _ = ScrollToEndAsync();
    }

    private async Task ScrollToEndAsync()
    {
        try { await _messagesScroll.ScrollToAsync(_bubbles, ScrollToPosition.End, false); }
        catch { }
    }

    private async void OnSendClicked(object? sender, EventArgs e) =>
        await SendTextAsync(_entry.Text?.Trim() ?? string.Empty);

    private async Task SendTextAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || _busy || _current is null) return;

        _emptyHero.IsVisible = false;
        _suggestions.IsVisible = true;
        _thoughtTime.IsVisible = false;
        _thinkingBorder.IsVisible = true;
        _thinkingSpinner.IsRunning = true;
        _thinkTimer = System.Diagnostics.Stopwatch.StartNew();
        _thinkingCts?.Cancel();
        _thinkingCts = new CancellationTokenSource();
        _ = CycleThinkingTextAsync(_thinkingCts.Token);
        _busy = true;
        _current.Messages.Add(new AiChatMessage("user", text));
        if (_current.Messages.Count(item => item.Role == "user") == 1)
        {
            _current.Title = text.Length > 28 ? text[..28] + "…" : text;
        }
        await _store.TouchAsync(_current);
        _entry.Text = string.Empty;
        _send.IsEnabled = false;
        _typing.IsVisible = true;
        AddBubble(text, mine: true);
        RefreshChatList();

        var placeholder = AddStreamingPlaceholder();
        var streamed = string.Empty;

        try
        {
            var prompt = text;
            if (_webSearchEnabled)
            {
                MainThread.BeginInvokeOnMainThread(() => _thinkingLabel.Text =
                    Loc.T("ai_think_web", "🌐 Ищу в интернете…"));

                var web = await _webSearch.SearchAsync(text);
                if (web.Count > 0)
                {
                    var lines = web.Select(item =>
                        $"- {item.Title}: {item.Snippet}\n  {item.Url}");
                    prompt = text + "\n\n" +
                        Loc.T("ai_web_context", "Используй результаты веб-поиска и укажи источники:\n") +
                        string.Join("\n", lines);
                }
            }

            var history = _current.Messages
                .Take(_current.Messages.Count - 1)
                .ToList();

            try
            {
                streamed = await _ai.SendStreamAsync(prompt, history, chunk =>
                {
                    streamed += chunk;
                    var normal = (Color)Application.Current!.Resources["TextPrimary"];
                    MainThread.BeginInvokeOnMainThread(() =>
                        placeholder.FormattedText = AiMarkdown.ToFormatted(
                            streamed, normal,
                            (Color)Application.Current!.Resources["Accent"]));
                });
            }
            catch
            {
                // Некоторые провайдеры не поддерживают stream — обычный запрос.
                streamed = await _ai.SendAsync(prompt, history);
            }

            if (string.IsNullOrWhiteSpace(streamed))
            {
                throw new InvalidOperationException(
                    Loc.T("ai_empty_reply", "Ассистент вернул пустой ответ."));
            }

            var normalColor = (Color)Application.Current!.Resources["TextPrimary"];
            MainThread.BeginInvokeOnMainThread(() =>
                placeholder.FormattedText = AiMarkdown.ToFormatted(
                    streamed, normalColor,
                    (Color)Application.Current!.Resources["Accent"]));

            _current.Messages.Add(new AiChatMessage("assistant", streamed));
            await _store.TouchAsync(_current);
            RefreshChatList();
        }
        catch (Exception ex)
        {
            _bubbles.Children.Remove(placeholder);
            AddBubble(ex.Message, mine: false, error: true);
        }
        finally
        {
            _thinkTimer?.Stop();
            _thinkingCts?.Cancel();
            var seconds = _thinkTimer?.Elapsed.TotalSeconds ?? 0;
            _thinkingBorder.IsVisible = false;
            _thinkingSpinner.IsRunning = false;
            _thoughtTime.Text = string.Format(
                Loc.T("ai_thought_time", "Ассистент подумал {0:0.0} с"), seconds);
            _thoughtTime.IsVisible = seconds > 0.3;
            _typing.IsVisible = false;
            _send.IsEnabled = true;
            _busy = false;
        }
    }
}
