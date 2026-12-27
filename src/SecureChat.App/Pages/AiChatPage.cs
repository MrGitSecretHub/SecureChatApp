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
    private readonly Editor _entry = new()
    {
        Placeholder = Loc.T("ai_input_placeholder", "Спросите ассистента…"),
        Keyboard = Keyboard.Default,
        AutoSize = EditorAutoSizeOption.TextChanges,
        MinimumHeightRequest = 42,
        MaximumHeightRequest = 160
    };
    private readonly HorizontalStackLayout _markupBar = new()
    {
        Spacing = 6,
        Padding = new Thickness(8, 0, 8, 0)
    };
    private readonly Border _attachmentChip = new()
    {
        IsVisible = false,
        StrokeThickness = 0,
        Padding = new Thickness(10, 4),
        HorizontalOptions = LayoutOptions.Start
    };
    private AiChatAttachment? _pendingAttachment;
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

    private readonly Button _styleButton = new()
    {
        FontSize = 11,
        HeightRequest = 26,
        Padding = new Thickness(8, 2),
        CornerRadius = 13,
        BackgroundColor = Colors.Transparent,
        VerticalOptions = LayoutOptions.Center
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
    private readonly WebSearchService _webSearch = new();

    public AiChatPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");
        _send.SetDynamicResource(Button.TextColorProperty, "AccentText");
        _chatTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        _modelInfo.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        _send.SetDynamicResource(Button.BackgroundColorProperty, "Accent");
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
        BuildMarkupBar();
        _attachmentChip.StrokeShape = new RoundRectangle { CornerRadius = 12 };
        _attachmentChip.SetDynamicResource(Border.BackgroundColorProperty, "AccentSoft");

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
        _statusStrip.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _statusStrip.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _statusStrip.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _styleButton.SetDynamicResource(Button.TextColorProperty, "Accent");
        _styleButton.Clicked += async (_, _) => await SelectStyleAsync();
        Grid.SetColumn(_styleButton, 1);
        Grid.SetColumn(_thoughtTime, 2);
        _statusStrip.Children.Add(_thinkingBorder);
        _statusStrip.Children.Add(_styleButton);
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
                _attachmentChip,
                new ScrollView
                {
                    Orientation = ScrollOrientation.Horizontal,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
                    Content = _markupBar
                },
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

    private void BuildMarkupBar()
    {
        AddMarkupButton(Loc.T("ai_markup_attach", "📎 Вложение"), () => OpenAttachmentAsync());
        AddMarkupButton(Loc.T("ai_markup_code", "</> Код"), () => OpenAttachmentAsync("code"));
        AddMarkupButton(Loc.T("ai_markup_article", "📄 Статья"), () => OpenAttachmentAsync("article"));
        AddMarkupButton(Loc.T("ai_markup_quote", "❝ Цитата"), () => OpenAttachmentAsync("quote"));
        AddMarkupButton(Loc.T("ai_markup_url", "🔗 Ссылка"), () => OpenAttachmentAsync("url"));
        AddMarkupButton("**B**", () => WrapSelection("**", "**"));
        AddMarkupButton("*I*", () => WrapSelection("*", "*"));
        AddMarkupButton("`код`", () => WrapSelection("`", "`"));
        AddMarkupButton("≡ Список", () => PrefixSelectionLines("- "));
        AddMarkupButton("» Цитата", () => PrefixSelectionLines("> "));
    }

    private void AddMarkupButton(string text, Action action) =>
        AddMarkupButton(text, () => { action(); return Task.CompletedTask; });

    private void AddMarkupButton(string text, Func<Task> action)
    {
        var button = new Button
        {
            Text = text,
            FontSize = 11,
            HeightRequest = 26,
            Padding = new Thickness(8, 2),
            CornerRadius = 13,
            BackgroundColor = (Color)Application.Current!.Resources["SurfaceAlt"]
        };
        button.SetDynamicResource(Button.TextColorProperty, "TextMuted");
        button.Clicked += async (_, _) =>
        {
            if (_busy) return;
            try { await action(); }
            catch (Exception ex) { await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK"); }
        };
        _markupBar.Children.Add(button);
    }

    private void ReplaceSelection(string replacement, int selectionStart = 0, int selectionLength = 0)
    {
        var text = _entry.Text ?? string.Empty;
        var start = Math.Clamp(_entry.CursorPosition, 0, text.Length);
        var length = Math.Clamp(_entry.SelectionLength, 0, text.Length - start);
        _entry.Text = text[..start] + replacement + text[(start + length)..];
        _entry.CursorPosition = Math.Clamp(start + selectionStart, 0, _entry.Text.Length);
        _entry.SelectionLength = Math.Clamp(selectionLength, 0, _entry.Text.Length - _entry.CursorPosition);
        _entry.Focus();
    }

    private void WrapSelection(string prefix, string suffix)
    {
        var text = _entry.Text ?? string.Empty;
        var start = Math.Clamp(_entry.CursorPosition, 0, text.Length);
        var length = Math.Clamp(_entry.SelectionLength, 0, text.Length - start);
        var selected = text.Substring(start, length);
        ReplaceSelection(prefix + selected + suffix, prefix.Length, selected.Length);
    }

    private void PrefixSelectionLines(string prefix)
    {
        var text = _entry.Text ?? string.Empty;
        var start = Math.Clamp(_entry.CursorPosition, 0, text.Length);
        var length = Math.Clamp(_entry.SelectionLength, 0, text.Length - start);
        var selected = text.Substring(start, length);
        var lines = selected.Split('\n').Select(line => prefix + line);
        ReplaceSelection(string.Join("\n", lines), 0, 0);
    }

    private void UpdateAttachmentChip()
    {
        if (_pendingAttachment is null)
        {
            _attachmentChip.IsVisible = false;
            return;
        }
        _attachmentChip.Content = new HorizontalStackLayout
        {
            Spacing = 8,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = (_pendingAttachment.Kind == "image" ? "🖼 " : "📕 ") + _pendingAttachment.Name,
                    FontSize = 11,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaximumWidthRequest = 240
                },
                new Button { Text = "✕", FontSize = 11, Padding = new Thickness(4, 0), WidthRequest = 24 }
            }
        };
        var remove = ((HorizontalStackLayout)_attachmentChip.Content).Children.Last() as Button;
        if (remove is not null)
        {
            remove.Clicked += (_, _) =>
            {
                _pendingAttachment = null;
                UpdateAttachmentChip();
            };
        }
        _attachmentChip.IsVisible = true;
    }

    private async Task OpenAttachmentAsync(string? kind = null)
    {
        if (_busy) return;
        var page = new AiAttachmentPage(kind);
        await Navigation.PushAsync(page);
        var result = await page.WaitForResultAsync();
        if (result is null) return;
        _pendingAttachment = result.Attachment;
        UpdateAttachmentChip();
        if (!string.IsNullOrEmpty(result.Text))
        {
            var text = _entry.Text ?? string.Empty;
            var spacer = text.Length > 0 && !text.EndsWith("\n") ? "\n" : string.Empty;
            ReplaceSelection(spacer + result.Text + "\n", 0, 0);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        UpdateModelInfo();
    }

    private void UpdateModelInfo()
    {
        var effectiveModel = _current is not null && !string.IsNullOrWhiteSpace(_current.Model)
            ? _current.Model
            : _aiSettings.Model;
        var model = string.IsNullOrWhiteSpace(effectiveModel) ? "—" : effectiveModel;
        _modelInfo.Text = _aiSettings.Provider.Display +
            (_current is not null && !string.IsNullOrWhiteSpace(_current.Model) ? " · модель чата" : string.Empty);
        _modelChipText.Text = model;
        _styleButton.Text = string.Format(
            Loc.T("ai_style_button", "Стиль: {0}"),
            AiAnswerStyles.DisplayName(_current?.Style)) + " ▾";
    }

    /// <summary>Быстрый выбор модели из шапки без ухода в настройки.</summary>
    private async Task SelectModelAsync()
    {
        if (_busy || _current is null) return;
        var models = new List<string>();
        try
        {
            var fetched = await _ai.GetModelsAsync();
            if (fetched is not null) models.AddRange(fetched);
        }
        catch { }
        var defaultLabel = Loc.T("ai_model_default", "Как в настройках") +
            " (" + (string.IsNullOrWhiteSpace(_aiSettings.Model) ? "—" : _aiSettings.Model) + ")";
        var options = new List<string> { defaultLabel };
        options.AddRange(models);
        if (!string.IsNullOrWhiteSpace(_current.Model) && !options.Contains(_current.Model))
        {
            options.Add(_current.Model);
        }
        var choice = await DisplayActionSheet(
            Loc.T("ai_model_pick", "Модель для чата"), Loc.T("common_cancel", "Отмена"), null, options.ToArray());
        if (string.IsNullOrWhiteSpace(choice)) return;
        _current.Model = choice == defaultLabel ? string.Empty : choice;
        await _store.TouchAsync(_current);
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

            var menu = new Button
            {
                Text = "⋮",
                FontSize = 18,
                WidthRequest = 32,
                MinimumWidthRequest = 32,
                HeightRequest = 32,
                Padding = 0,
                CornerRadius = 10,
                BackgroundColor = Colors.Transparent,
                VerticalOptions = LayoutOptions.Center
            };
            menu.SetDynamicResource(Button.TextColorProperty, "TextMuted");
            menu.Clicked += async (_, _) => await AiChatMenuAsync(chat);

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
                    new(GridLength.Auto), new(), new(GridLength.Auto), new(GridLength.Auto)
                },
                ColumnSpacing = 4,
                Padding = new Thickness(6, 8),
                BackgroundColor = ReferenceEquals(chat, _current)
                    ? (Color)Application.Current!.Resources["AccentSoft"]
                    : Colors.Transparent
            };
            row.Children.Add(star);
            row.Children.Add(title);
            row.Children.Add(menu);
            row.Children.Add(delete);
            Grid.SetColumn(title, 1);
            Grid.SetColumn(menu, 2);
            Grid.SetColumn(delete, 3);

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

    private Border AddStreamingPlaceholder(out Label label, out AiReasoningView reasoningView)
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
        reasoningView = CreateReasoningView(
            expanded: true,
            Loc.T("ai_reasoning_thinking", "Размышляет…"),
            string.Empty);
        reasoningView.Box.IsVisible = false;
        reasoningView.Spinner.IsRunning = false;

        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add(reasoningView.Box);
        content.Children.Add(label);

        var bubble = new Border
        {
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            StrokeThickness = 0,
            Padding = new Thickness(16, 12),
            MaximumWidthRequest = Math.Min(720, _chatWidth - 40),
            HorizontalOptions = LayoutOptions.Start,
            Margin = new Thickness(4, 6, 80, 6),
            Content = content
        };
        bubble.SetDynamicResource(Border.BackgroundColorProperty, "MessageThem");
        _bubbles.Children.Add(bubble);
        _ = ScrollToEndAsync();
        return bubble;
    }

    private AiReasoningView CreateReasoningView(bool expanded, string headerText, string bodyText)
    {
        var view = new AiReasoningView();
        view.Header.Text = headerText;
        view.Body.Text = bodyText;
        view.Expanded = expanded;
        view.BodyScroll.IsVisible = expanded;
        view.Chevron.Text = expanded ? "▴" : "▾";
        view.Spinner.IsRunning = false;
        view.Spinner.IsVisible = false;
        view.Box.IsVisible = true;

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            view.Expanded = !view.Expanded;
            view.BodyScroll.IsVisible = view.Expanded;
            view.Chevron.Text = view.Expanded ? "▴" : "▾";
        };
        view.HeaderRow.GestureRecognizers.Add(tap);
        return view;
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

    private async Task SelectStyleAsync()
    {
        if (_busy || _current is null) return;
        var options = AiAnswerStyles.All.ToArray();
        var labels = options.Select(item => Loc.T(item.LabelKey, item.DefaultLabel)).ToArray();
        try
        {
            var picked = await DisplayActionSheet(
                Loc.T("ai_style_title", "Стиль ответа"),
                Loc.T("common_cancel", "Отмена"),
                null,
                labels);
            if (string.IsNullOrWhiteSpace(picked)) return;
            var index = Array.IndexOf(labels, picked);
            if (index < 0) return;
            _current.Style = options[index].Id;
            await _store.TouchAsync(_current);
            UpdateModelInfo();
        }
        catch { }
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

        for (var i = 0; i < _current.Messages.Count; i++)
        {
            var message = _current.Messages[i];
            AddBubble(
                message.Content,
                mine: message.Role == "user",
                reasoning: message.Reasoning,
                attachment: message.Attachment,
                messageIndex: i);
        }
        // Один скролл на всю отрисованную историю, а не на каждый пузырь.
        _ = ScrollToEndAsync();
    }

    private void AddBubble(string text, bool mine, bool error = false,
        bool animate = false, bool scroll = false,
        string? reasoning = null, int messageIndex = -1,
        AiChatAttachment? attachment = null)
    {
        var normalColor = error
            ? (Color)Application.Current!.Resources["Danger"]
            : (Color)Application.Current!.Resources["TextPrimary"];
        var label = new Label
        {
            LineBreakMode = LineBreakMode.WordWrap,
            FontSize = 15,
            FormattedText = AiMarkdown.ToFormatted(
                string.IsNullOrWhiteSpace(text) ? "." : text,
                normalColor,
                (Color)Application.Current!.Resources["Accent"])
        };
        label.SetDynamicResource(Label.TextColorProperty, error ? "Danger" : "TextPrimary");

        View bubbleContent = label;
        if (attachment is not null && !string.IsNullOrWhiteSpace(attachment.Base64))
        {
            var stack = new VerticalStackLayout { Spacing = 8 };
            var chip = new Label
            {
                Text = (attachment.Kind == "image" ? "🖼 " : "📕 ") + attachment.Name,
                FontSize = 12,
                FontAttributes = FontAttributes.Bold,
                TextColor = (Color)Application.Current!.Resources["Accent"]
            };
            stack.Children.Add(chip);
            if (attachment.Kind == "image")
            {
                try
                {
                    var bytes = Convert.FromBase64String(attachment.Base64);
                    stack.Children.Add(new Image
                    {
                        Source = ImageSource.FromStream(() => new MemoryStream(bytes)),
                        HeightRequest = 150,
                        Aspect = Aspect.AspectFit
                    });
                }
                catch { }
            }
            stack.Children.Add(label);
            bubbleContent = stack;
        }
        else if (!mine && !error && !string.IsNullOrWhiteSpace(reasoning))
        {
            var charsText = string.Format(
                Loc.T("ai_reasoning_chars", "{0} символов"),
                reasoning.Length);
            var reasoningView = CreateReasoningView(
                expanded: false,
                Loc.T("ai_reasoning_title", "Глубокое размышление") + " · " + charsText,
                reasoning);
            var stack = new VerticalStackLayout { Spacing = 8 };
            stack.Children.Add(reasoningView.Box);
            stack.Children.Add(label);
            bubbleContent = stack;
        }

        var border = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            StrokeThickness = 0,
            Padding = new Thickness(16, 12),
            MaximumWidthRequest = Math.Min(720, _chatWidth - 40),
            HorizontalOptions = LayoutOptions.Fill,
            Content = bubbleContent
        };
        border.SetDynamicResource(Border.BackgroundColorProperty,
            error ? "DangerSoft" : mine ? "MessageMe" : "MessageThem");

        var wrapper = new VerticalStackLayout
        {
            Spacing = 2,
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            MaximumWidthRequest = Math.Min(720, _chatWidth - 40)
        };
        wrapper.Children.Add(border);
        if (!error && messageIndex >= 0)
        {
            wrapper.Children.Add(BuildMessageActions(mine, messageIndex));
        }
        _bubbles.Children.Add(wrapper);

        if (animate && UiMotion.Enabled)
        {
            wrapper.Opacity = 0;
            void OnLoaded(object? _, EventArgs __)
            {
                wrapper.Loaded -= OnLoaded;
                _ = UiMotion.BubbleAppearAsync(wrapper);
            }
            wrapper.Loaded += OnLoaded;
        }

        if (scroll)
        {
            _ = ScrollToEndAsync();
        }
    }

    private HorizontalStackLayout BuildMessageActions(bool mine, int messageIndex)
    {
        var row = new HorizontalStackLayout
        {
            Spacing = 2,
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            Margin = new Thickness(4, 0, 4, 0)
        };
        if (mine)
        {
            row.Children.Add(CreateMessageActionButton(
                Loc.T("ai_msg_edit", "Изменить"),
                "TextMuted",
                () => EditMessageAsync(messageIndex)));
        }
        else
        {
            row.Children.Add(CreateMessageActionButton(
                Loc.T("ai_msg_copy", "Копировать"),
                "TextMuted",
                () => CopyMessageAsync(messageIndex, codeOnly: false)));
            var text = messageIndex >= 0 && _current is not null && messageIndex < _current.Messages.Count
                ? _current.Messages[messageIndex].Content
                : string.Empty;
            if (text.Contains("```", StringComparison.Ordinal))
            {
                row.Children.Add(CreateMessageActionButton(
                    Loc.T("ai_msg_copy_code", "Копировать код"),
                    "TextMuted",
                    () => CopyMessageAsync(messageIndex, codeOnly: true)));
            }
        }
        row.Children.Add(CreateMessageActionButton(
            Loc.T("ai_msg_retry", "Повторить"),
            "Accent",
            () => RegenerateFromMessageAsync(messageIndex)));
        row.Children.Add(CreateMessageActionButton(
            Loc.T("ai_msg_delete", "Удалить"),
            "Danger",
            () => DeleteMessageAsync(messageIndex)));
        return row;
    }

    private Button CreateMessageActionButton(string text, string colorResource, Func<Task> action)
    {
        var button = new Button
        {
            Text = text,
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 26,
            MinimumHeightRequest = 26,
            Padding = new Thickness(8, 0),
            CornerRadius = 13,
            BackgroundColor = Colors.Transparent,
            TextTransform = TextTransform.None
        };
        button.SetDynamicResource(Button.TextColorProperty, colorResource);
        button.Clicked += async (_, _) =>
        {
            try { await action(); }
            catch { }
        };
        return button;
    }

    private async Task CopyMessageAsync(int index, bool codeOnly)
    {
        if (_current is null || index < 0 || index >= _current.Messages.Count) return;
        var content = _current.Messages[index].Content;
        if (codeOnly)
        {
            var blocks = new List<string>();
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                content, "```[^\n]*\n(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline))
            {
                blocks.Add(match.Groups[1].Value.TrimEnd());
            }
            content = blocks.Count > 0 ? string.Join("\n\n", blocks) : content;
        }
        if (string.IsNullOrEmpty(content)) return;
        try { await Clipboard.Default.SetTextAsync(content); } catch { }
    }

    private async Task AiChatMenuAsync(AiChatSession chat)
    {
        var action = await DisplayActionSheet(
            Loc.T("ai_chat_menu", "Действия с чатом"),
            Loc.T("common_cancel", "Отмена"),
            null,
            Loc.T("ai_chat_rename", "Переименовать"),
            Loc.T("ai_chat_export", "Экспорт в Markdown"));
        if (string.IsNullOrWhiteSpace(action)) return;
        if (action == Loc.T("ai_chat_rename", "Переименовать"))
        {
            var name = await DisplayPromptAsync(
                Loc.T("ai_chat_rename", "Переименовать"),
                Loc.T("ai_chat_rename_title", "Название чата"),
                accept: Loc.T("common_save", "Сохранить"),
                cancel: Loc.T("common_cancel", "Отмена"),
                maxLength: 80,
                initialValue: chat.Title);
            if (string.IsNullOrWhiteSpace(name)) return;
            chat.Title = name.Trim();
            await _store.TouchAsync(chat);
            RefreshChatList();
            if (ReferenceEquals(chat, _current)) RenderCurrent();
            return;
        }
        if (action == Loc.T("ai_chat_export", "Экспорт в Markdown"))
        {
            var builder = new System.Text.StringBuilder();
            builder.AppendLine("# " + (string.IsNullOrWhiteSpace(chat.Title) ? "AI chat" : chat.Title));
            builder.AppendLine();
            foreach (var message in chat.Messages)
            {
                builder.AppendLine(message.Role == "user" ? "## Пользователь" : "## AI");
                if (!string.IsNullOrWhiteSpace(message.Reasoning))
                {
                    builder.AppendLine();
                    builder.AppendLine("> Размышление:");
                    foreach (var line in message.Reasoning.Split('\n'))
                    {
                        builder.AppendLine("> " + line);
                    }
                }
                builder.AppendLine();
                builder.AppendLine(message.Content);
                builder.AppendLine();
            }
            var bytes = System.Text.Encoding.UTF8.GetBytes(builder.ToString());
            var safe = new string((chat.Title ?? "chat").Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
            if (safe.Length > 40) safe = safe[..40];
            var result = await AppServices.Get<MediaSaveService>().SaveAsync(
                $"AI-chat-{safe}-{DateTime.Now:yyyyMMdd-HHmm}.md", "text/markdown", bytes);
            if (!string.IsNullOrWhiteSpace(result))
            {
                try { await DisplayAlert(Loc.T("ai_chat_export", "Экспорт"), string.Format(Loc.T("ai_export_saved", "Чат экспортирован: {0}"), result), "OK"); } catch { }
            }
        }
    }

    private async Task RegenerateFromMessageAsync(int index)
    {
        if (_busy || _current is null) return;
        var messages = _current.Messages;
        if (index < 0 || index >= messages.Count) return;
        var userIndex = index;
        if (!string.Equals(messages[index].Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            userIndex = -1;
            for (var i = index; i >= 0; i--)
            {
                if (string.Equals(messages[i].Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    userIndex = i;
                    break;
                }
            }
        }
        if (userIndex < 0) return;
        var prompt = messages[userIndex].Content;
        if (userIndex < messages.Count - 1)
        {
            messages.RemoveRange(userIndex + 1, messages.Count - userIndex - 1);
        }
        await _store.TouchAsync(_current);
        RenderCurrent();
        await SendTextAsync(prompt, appendUserMessage: false);
    }

    private async Task EditMessageAsync(int index)
    {
        if (_busy || _current is null) return;
        var messages = _current.Messages;
        if (index < 0 || index >= messages.Count) return;
        var message = messages[index];
        if (!string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase)) return;
        var edited = await DisplayPromptAsync(
            Loc.T("ai_edit_title", "Изменить сообщение"),
            Loc.T("ai_edit_hint", "Текст сообщения"),
            accept: Loc.T("common_save", "Сохранить"),
            cancel: Loc.T("common_cancel", "Отмена"),
            maxLength: 8000,
            initialValue: message.Content);
        if (string.IsNullOrWhiteSpace(edited)) return;
        var trimmed = edited.Trim();
        messages[index] = new AiChatMessage("user", trimmed);
        if (index < messages.Count - 1)
        {
            messages.RemoveRange(index + 1, messages.Count - index - 1);
        }
        if (index == 0)
        {
            _current.Title = trimmed.Length > 28 ? trimmed[..28] + "…" : trimmed;
        }
        await _store.TouchAsync(_current);
        RefreshChatList();
        RenderCurrent();
        await SendTextAsync(trimmed, appendUserMessage: false);
    }

    private async Task DeleteMessageAsync(int index)
    {
        if (_busy || _current is null) return;
        var messages = _current.Messages;
        if (index < 0 || index >= messages.Count) return;
        var confirmed = await DisplayAlert(
            Loc.T("ai_delete_confirm_title", "Удалить сообщение?"),
            Loc.T("ai_delete_confirm", "Удалить это сообщение из чата?"),
            Loc.T("ai_msg_delete", "Удалить"),
            Loc.T("common_cancel", "Отмена"));
        if (!confirmed) return;
        messages.RemoveAt(index);
        await _store.TouchAsync(_current);
        RefreshChatList();
        RenderCurrent();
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

    private async Task SendTextAsync(string text, bool appendUserMessage = true,
        AiChatAttachment? attachment = null)
    {
        if (string.IsNullOrWhiteSpace(text) || _busy || _current is null) return;
        var mediaAttachment = attachment ?? _pendingAttachment;
        _pendingAttachment = null;
        UpdateAttachmentChip();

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
        _send.Text = "■";
        _send.IsEnabled = true;
        if (appendUserMessage)
        {
            session.Messages.Add(new AiChatMessage("user", text, Attachment: mediaAttachment));
            if (session.Messages.Count(item => item.Role == "user") == 1)
            {
                session.Title = text.Length > 28 ? text[..28] + "…" : text;
            }
            await _store.TouchAsync(session);
            _entry.Text = string.Empty;
            AddBubble(text, mine: true, animate: true, scroll: true, attachment: mediaAttachment);
            RefreshChatList();
        }

        var placeholder = AddStreamingPlaceholder(out var placeholderLabel, out var reasoningView);
        var streamed = string.Empty;
        var reasoningText = string.Empty;
        Action<string> onReasoning = chunk =>
        {
            reasoningText += chunk;
            var currentReasoning = reasoningText;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                reasoningView.Box.IsVisible = true;
                reasoningView.Spinner.IsVisible = true;
                reasoningView.Spinner.IsRunning = true;
                reasoningView.Header.Text = Loc.T("ai_reasoning_thinking", "Размышляет…");
                reasoningView.Body.Text = currentReasoning;
                if (IsNearBottom())
                {
                    _ = ScrollToEndAsync();
                }
            });
        };
        var styleInstruction = AiAnswerStyles.Find(session.Style).Instruction;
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
                }, onReasoning, styleInstruction, token,
                    string.IsNullOrWhiteSpace(session.Model) ? null : session.Model,
                    mediaAttachment);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ошибка стриминга — пробуем обычный запрос.
                streamed = await _ai.SendAsync(prompt, history, onReasoning, styleInstruction, token,
                    string.IsNullOrWhiteSpace(session.Model) ? null : session.Model,
                    mediaAttachment);
            }

            if (string.IsNullOrWhiteSpace(streamed))
            {
                throw new InvalidOperationException(
                    Loc.T("ai_empty_reply", "Ассистент вернул пустой ответ."));
            }

            var normalColor = (Color)Application.Current!.Resources["TextPrimary"];
            MainThread.BeginInvokeOnMainThread(() =>
            {
                placeholderLabel.FormattedText = AiMarkdown.ToFormatted(
                    streamed, normalColor,
                    (Color)Application.Current!.Resources["Accent"]);
                reasoningView.Spinner.IsRunning = false;
                reasoningView.Spinner.IsVisible = false;
            });

            session.Messages.Add(new AiChatMessage("assistant", streamed, reasoningText));
            await _store.TouchAsync(session);
            RefreshChatList();
            if (_bubbles.Children.Contains(placeholder))
            {
                _bubbles.Children.Remove(placeholder);
            }
            if (ReferenceEquals(_current, session))
            {
                RenderCurrent();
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
                // Сохраняем частичный ответ при отмене.
                session.Messages.Add(new AiChatMessage("assistant", streamed, reasoningText));
                await _store.TouchAsync(session);
                RefreshChatList();
                if (_bubbles.Children.Contains(placeholder))
                {
                    _bubbles.Children.Remove(placeholder);
                }
                if (ReferenceEquals(_current, session))
                {
                    RenderCurrent();
                }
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

/// <summary>Сворачиваемый блок глубокого размышления AI-модели.</summary>
internal sealed class AiReasoningView
{
    public Border Box { get; }
    public Label Header { get; }
    public Label Body { get; }
    public Label Chevron { get; }
    public ScrollView BodyScroll { get; }
    public HorizontalStackLayout HeaderRow { get; }
    public ActivityIndicator Spinner { get; }
    public bool Expanded { get; set; } = true;

    public AiReasoningView()
    {
        Chevron = new Label
        {
            Text = "▾",
            FontSize = 12,
            VerticalOptions = LayoutOptions.Center,
            TextColor = (Color)Application.Current!.Resources["TextMuted"]
        };
        Header = new Label
        {
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        Header.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        Spinner = new ActivityIndicator
        {
            WidthRequest = 14,
            HeightRequest = 14,
            Color = (Color)Application.Current!.Resources["Accent"],
            VerticalOptions = LayoutOptions.Center
        };
        HeaderRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { Chevron, Header, Spinner }
        };
        Body = new Label
        {
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        };
        Body.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        BodyScroll = new ScrollView
        {
            Content = Body,
            MaximumHeightRequest = 220,
            IsVisible = true
        };
        var stack = new VerticalStackLayout
        {
            Spacing = 6,
            Children = { HeaderRow, BodyScroll }
        };
        Box = new Border
        {
            Padding = new Thickness(10, 8),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Content = stack
        };
        Box.SetDynamicResource(Border.BackgroundColorProperty, "SurfaceAlt");
        Box.SetDynamicResource(Border.StrokeProperty, "BorderColor");
    }
}
