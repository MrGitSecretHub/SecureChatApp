using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Локальный чат с AI через пользовательский OpenAI-совместимый ключ.</summary>
public sealed class AiChatPage : ContentPage
{
    private readonly AiService _ai = AppServices.Get<AiService>();
    private readonly AiSettingsService _aiSettings = AppServices.Get<AiSettingsService>();
    private readonly List<AiChatMessage> _history = new();

    private readonly VerticalStackLayout _bubbles = new() { Spacing = 6, Padding = new Thickness(10, 12) };
    private readonly ScrollView _scroll;
    private readonly Entry _entry = new()
    {
        Placeholder = Loc.T("ai_input_placeholder", "Спросите ассистента…"),
        Keyboard = Keyboard.Default
    };
    private readonly Button _send = new() { Text = "➤", WidthRequest = 44, HeightRequest = 44 };
    private readonly Label _typing = new()
    {
        Text = Loc.T("ai_typing", "Ассистент печатает…"),
        IsVisible = false,
        FontSize = 12,
        TextColor = (Color)Application.Current!.Resources["TextMuted"],
        Margin = new Thickness(14, 2, 0, 0)
    };
    private readonly Label _modelInfo = new()
    {
        FontSize = 12,
        TextColor = (Color)Application.Current!.Resources["TextMuted"],
        Margin = new Thickness(14, 0, 0, 4)
    };

    public AiChatPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");

        _scroll = new ScrollView
        {
            Content = _bubbles,
            VerticalOptions = LayoutOptions.FillAndExpand
        };

        Grid.SetColumn(_entry, 0);
        Grid.SetColumn(_send, 1);
        _send.Clicked += OnSendClicked;

        ToolbarItems.Add(new ToolbarItem
        {
            Text = "⚙",
            Command = new Command(async () =>
                await Navigation.PushAsync(new AiSettingsPage()))
        });
        ToolbarItems.Add(new ToolbarItem
        {
            Text = "🧹",
            Command = new Command(ClearChat)
        });

        var inputGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) },
            ColumnSpacing = 8,
            Children = { _entry, _send }
        };

        Content = new VerticalStackLayout
        {
            Spacing = 0,
            Children =
            {
                _modelInfo,
                _scroll,
                _typing,
                new Border
                {
                    BackgroundColor = Colors.Transparent,
                    StrokeThickness = 0,
                    Padding = new Thickness(12, 8),
                    Content = inputGrid
                }
            }
        };

        AddBubble(Loc.T("ai_welcome", "Привет! Я ассистент SecureChat. Настройте API-ключ через ⚙ и задайте вопрос."), mine: false);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _modelInfo.Text = string.Format(
            Loc.T("ai_model_info_fmt", "{0} · {1}"),
            _aiSettings.Provider.Display,
            string.IsNullOrWhiteSpace(_aiSettings.Model) ? "—" : _aiSettings.Model);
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

        var row = new HorizontalStackLayout
        {
            Spacing = 8,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = mine ? "👤" : "🤖",
                    FontSize = 15,
                    VerticalOptions = LayoutOptions.Start
                },
                label
            }
        };

        var border = new Border
        {
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            StrokeThickness = 0,
            Padding = new Thickness(12, 10),
            MaximumWidthRequest = 620,
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            Margin = mine
                ? new Thickness(70, 4, 8, 4)
                : new Thickness(8, 4, 70, 4),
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
        try { await _scroll.ScrollToAsync(_bubbles, ScrollToPosition.End, false); }
        catch { }
    }

    private void ClearChat()
    {
        _bubbles.Children.Clear();
        _history.Clear();
        AddBubble(Loc.T("ai_welcome", "Привет! Я ассистент SecureChat. Настройте API-ключ через ⚙ и задайте вопрос."), mine: false);
    }

    private async void OnSendClicked(object? sender, EventArgs e)
    {
        var text = _entry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text) || !_send.IsEnabled) return;

        AddBubble(text, mine: true);
        _history.Add(new AiChatMessage("user", text));
        _entry.Text = string.Empty;
        _send.IsEnabled = false;
        _typing.IsVisible = true;

        try
        {
            var reply = await _ai.SendAsync(text, _history.Take(_history.Count - 1).ToList());
            _history.Add(new AiChatMessage("assistant", reply));
            AddBubble(reply, mine: false);
        }
        catch (Exception ex)
        {
            AddBubble(ex.Message, mine: false, error: true);
        }
        finally
        {
            _typing.IsVisible = false;
            _send.IsEnabled = true;
        }
    }
}
