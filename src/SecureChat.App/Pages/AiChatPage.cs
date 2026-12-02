using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Локальный чат с AI через пользовательский OpenAI-совместимый ключ.</summary>
public sealed class AiChatPage : ContentPage
{
    private readonly AiService _ai = AppServices.Get<AiService>();
    private readonly List<AiChatMessage> _history = new();
    private readonly VerticalStackLayout _bubbles = new() { Spacing = 8, Padding = 12 };
    private readonly ScrollView _scroll;
    private readonly Entry _entry = new()
    {
        Placeholder = Loc.T("ai_input_placeholder", "Спросите ассистента…"),
        Keyboard = Keyboard.Default
    };
    private readonly Button _send = new() { Text = "➤", WidthRequest = 46 };
    private readonly ActivityIndicator _busy = new() { IsVisible = false };

    public AiChatPage()
    {
        Title = Loc.T("ai_title", "ИИ-ассистент");

        _scroll = new ScrollView { Content = _bubbles };
        _send.Clicked += OnSendClicked;
        ToolbarItems.Add(new ToolbarItem
        {
            Text = "⚙",
            Command = new Command(async () =>
                await Navigation.PushAsync(new AiSettingsPage()))
        });

        AddBubble(Loc.T("ai_welcome", "Привет! Я ассистент SecureChat. Настройте API-ключ через ⚙ и задайте вопрос."), mine: false);

        _scroll.VerticalOptions = LayoutOptions.FillAndExpand;

        Content = new VerticalStackLayout
        {
            Spacing = 0,
            Children =
            {
                _scroll,
                new Border
                {
                    BackgroundColor = Colors.Transparent,
                    StrokeThickness = 0,
                    Padding = new Thickness(12, 6),
                    Content = new VerticalStackLayout
                    {
                        Spacing = 6,
                        Children =
                        {
                            _busy,
                            new Grid
                            {
                                ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) },
                                ColumnSpacing = 8,
                                Children = { _entry, _send }
                            }
                        }
                    }
                }
            }
        };
    }

    private void AddBubble(string text, bool mine, bool error = false)
    {
        var border = new Border
        {
            Padding = new Thickness(12, 8),
            StrokeThickness = 0,
            MaximumWidthRequest = 420,
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            Content = new Label
            {
                Text = string.IsNullOrWhiteSpace(text) ? "…" : text,
                LineBreakMode = LineBreakMode.WordWrap,
                TextColor = error
                    ? Colors.OrangeRed
                    : (Color)Application.Current!.Resources["TextPrimary"]
            }
        };
        if (!error)
        {
            border.SetDynamicResource(Border.BackgroundColorProperty,
                mine ? "MessageMe" : "MessageThem");
        }
        else
        {
            border.BackgroundColor = Color.FromArgb("#442222");
        }

        _bubbles.Children.Add(border);
        _ = ScrollToEndAsync();
    }

    private async Task ScrollToEndAsync()
    {
        try { await _scroll.ScrollToAsync(_bubbles, ScrollToPosition.End, false); }
        catch { }
    }

    private async void OnSendClicked(object? sender, EventArgs e)
    {
        var text = _entry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text) || !_send.IsEnabled) return;

        AddBubble(text, mine: true);
        _history.Add(new AiChatMessage("user", text));
        _entry.Text = string.Empty;
        _send.IsEnabled = false;
        _busy.IsVisible = true;
        _busy.IsRunning = true;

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
            _busy.IsRunning = false;
            _busy.IsVisible = false;
            _send.IsEnabled = true;
        }
    }
}
