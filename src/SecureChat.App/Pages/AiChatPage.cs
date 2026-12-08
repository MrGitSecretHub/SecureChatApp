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

    public AiChatPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");

        _chatsScroll = new ScrollView { Content = _chatList };
        _messagesScroll = new ScrollView
        {
            Content = _bubbles,
            VerticalOptions = LayoutOptions.FillAndExpand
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
            Margin = new Thickness(6, 6, 6, 0)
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
            var screenWidth = DeviceDisplay.MainDisplayInfo.Width /
                              DeviceDisplay.MainDisplayInfo.Density;
            _leftPanel.WidthRequest = Math.Min(320, screenWidth * 0.82);
            _leftPanel.IsVisible = false;
        }

        var header = new VerticalStackLayout
        {
            Spacing = 0,
            Padding = new Thickness(10, 8),
            Children = { _chatTitle, _modelInfo }
        };

        var inputPanel = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                _typing,
                new Border
                {
                    BackgroundColor = Colors.Transparent,
                    StrokeThickness = 0,
                    Padding = new Thickness(12, 8),
                    Content = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) },
                        ColumnSpacing = 8,
                        Children = { _entry, _send }
                    }
                }
            }
        };

        // Строки: шапка / Messages (*) / ввод — поле всегда закреплено внизу.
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
        right.Children.Add(inputPanel);
        Grid.SetRow(inputPanel, 2);

        if (_isMobile)
        {
            // На телефоне переписка занимает весь экран, список диалогов —
            // выдвижная панель по кнопке ☰, а не вторая колонка.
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

        if (_current is null || _current.Messages.Count == 0)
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
        var label = new Label
        {
            Text = string.IsNullOrWhiteSpace(text) ? "…" : text,
            LineBreakMode = LineBreakMode.WordWrap,
            FontSize = 14,
            TextColor = error
                ? Color.FromArgb("#FF8A80")
                : (Color)Application.Current!.Resources["TextPrimary"]
        };

        // Grid, а не HorizontalStackLayout: label получает ограниченную ширину
        // и переносит длинный текст, вместо того чтобы обрезаться по краю.
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto),
                new()
            },
            ColumnSpacing = 8
        };
        row.Children.Add(new Label { Text = mine ? "👤" : "🤖", FontSize = 15 });
        row.Children.Add(label);
        Grid.SetColumn(label, 1);

        var border = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 14 },
            StrokeThickness = 0,
            Padding = new Thickness(12, 10),
            MaximumWidthRequest = 620,
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            Margin = mine ? new Thickness(60, 4, 8, 4) : new Thickness(8, 4, 60, 4),
            Content = row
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

    private async void OnSendClicked(object? sender, EventArgs e)
    {
        var text = _entry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text) || _busy || _current is null) return;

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

        try
        {
            var history = _current.Messages
                .Take(_current.Messages.Count - 1)
                .ToList();
            var reply = await _ai.SendAsync(text, history);
            _current.Messages.Add(new AiChatMessage("assistant", reply));
            await _store.TouchAsync(_current);
            AddBubble(reply, mine: false);
            RefreshChatList();
        }
        catch (Exception ex)
        {
            AddBubble(ex.Message, mine: false, error: true);
        }
        finally
        {
            _typing.IsVisible = false;
            _send.IsEnabled = true;
            _busy = false;
        }
    }
}
