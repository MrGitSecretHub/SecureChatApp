using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Классический групповой чат поверх空间中 типа Group.</summary>
public sealed class GroupChatPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly LocalStore _localStore = AppServices.Get<LocalStore>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly string _spaceId;
    private readonly SpaceDto _space;
    private readonly VerticalStackLayout _bubbles = new() { Spacing = 6, Padding = 12 };
    private readonly ScrollView _scroll;
    private readonly Entry _entry = new() { Placeholder = Loc.T("group_message_hint", "Сообщение в группу…") };
    private readonly Button _send = new() { Text = "➤", WidthRequest = 44 };
    private readonly List<SpaceMessageDto> _messages = new();
    private CancellationTokenSource? _refresh;
    private bool _loading;

    public GroupChatPage(SpaceDto space)
    {
        _space = space;
        _spaceId = space.Id;
        Title = space.Name;
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);

        _scroll = new ScrollView { Content = _bubbles, VerticalOptions = LayoutOptions.FillAndExpand };
        _send.Clicked += OnSendClicked;

        var close = new Button
        {
            Text = "✕",
            WidthRequest = 40,
            BackgroundColor = Colors.Transparent,
            TextColor = Colors.White,
            FontSize = 18
        };
        close.Clicked += async (_, _) => await Navigation.PopAsync();

        var invite = new Button
        {
            Text = "＋ " + Loc.T("group_invite", "Участник"),
            BackgroundColor = Color.FromArgb("#44000000"),
            TextColor = Colors.White,
            FontSize = 12,
            Padding = new Thickness(8, 2)
        };
        invite.Clicked += OnInviteClicked;

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Auto), new(), new(GridLength.Auto) },
            Padding = new Thickness(10, 8),
            BackgroundColor = Color.FromArgb("#121826")
        };
        header.Children.Add(close);
        var titleLabel = new Label
        {
            Text = space.Name,
            TextColor = Colors.White,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        };
        header.Children.Add(titleLabel);
        Grid.SetColumn(titleLabel, 1);
        header.Children.Add(invite);
        Grid.SetColumn(invite, 2);

        var input = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) },
            ColumnSpacing = 8,
            Padding = new Thickness(12, 8),
            BackgroundColor = Color.FromArgb("#121826")
        };
        input.Children.Add(_entry);
        input.Children.Add(_send);
        Grid.SetColumn(_send, 1);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection { new(GridLength.Auto), new(), new(GridLength.Auto) },
            BackgroundColor = Color.FromArgb("#0B1220")
        };
        root.Children.Add(header);
        root.Children.Add(_scroll);
        Grid.SetRow(_scroll, 1);
        root.Children.Add(input);
        Grid.SetRow(input, 2);
        Content = root;

        _ = LoadAsync();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _refresh?.Cancel();
        _refresh = new CancellationTokenSource();
        _ = RefreshLoopAsync(_refresh.Token);
    }

    protected override void OnDisappearing()
    {
        _refresh?.Cancel();
        base.OnDisappearing();
    }

    private async Task RefreshLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await LoadAsync(); }
            catch { }
            try { await Task.Delay(TimeSpan.FromSeconds(10), token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            // Сначала показываем уже расшифрованный кэш — без сети и без крипто.
            var cached = await _localStore.GetCachedSpaceMessagesAsync(_spaceId, null);
            if (cached.Count > 0 && _bubbles.Children.Count == 0)
            {
                var cachedItems = cached.TakeLast(120)
                    .Select(item => (
                        item.Message,
                        Payload: DecodeCached(item.PayloadJson)))
                    .ToList();
                await RenderAsync(cachedItems);
                await ScrollToEndAsync();
            }

            var items = await _spaces.GetMessagesAsync(_spaceId, null);
            var fresh = items
                .Where(item => string.IsNullOrWhiteSpace(item.TopicId))
                .OrderBy(item => item.SentAtUnixMs)
                .TakeLast(120)
                .ToList();
            CrashLog.Step($"group load {_spaceId}: {fresh.Count} messages");
            if (_messages.Select(m => m.Id).SequenceEqual(fresh.Select(m => m.Id))) return;

            // Дешифруем параллельно: последовательный вызов тормозил открытие.
            var decrypted = await Task.WhenAll(fresh.Select(async item =>
            {
                try { return await _spaces.DecryptPayloadAsync(_spaceId, item); }
                catch (Exception ex)
                {
                    CrashLog.Step($"group decrypt {item.Id}: {ex.Message}");
                    return new SpaceMessagePayload { Text = "[не удалось расшифровать]" };
                }
            }));

            var cacheItems = new List<(SpaceMessageDto, string)>();
            var rendered = new List<(SpaceMessageDto, SpaceMessagePayload)>();
            for (var i = 0; i < fresh.Count; i++)
            {
                rendered.Add((fresh[i], decrypted[i]));
                cacheItems.Add((fresh[i], SpacePayloadCodec.Encode(decrypted[i])));
            }

            if (cacheItems.Count > 0)
            {
                _ = _localStore.CacheSpaceMessagesAsync(_spaceId, cacheItems);
            }

            await RenderAsync(rendered);
            await ScrollToEndAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Step($"group load error: {ex.Message}");
        }
        finally
        {
            _loading = false;
        }
    }

    private static SpaceMessagePayload DecodeCached(string payloadJson)
    {
        try { return SpacePayloadCodec.Decode(payloadJson); }
        catch { return new SpaceMessagePayload { Text = "[не удалось расшифровать]" }; }
    }

    private async Task RenderAsync(IReadOnlyList<(SpaceMessageDto Message, SpaceMessagePayload Payload)> items)
    {
        _messages.Clear();
        _messages.AddRange(items.Select(item => item.Message));
        _bubbles.Children.Clear();
        var index = 0;
        foreach (var item in items)
        {
            var mine = string.Equals(item.Message.SenderId, _session.User?.Id, StringComparison.Ordinal);
            _bubbles.Children.Add(BuildBubble(item.Message, item.Payload, mine));
            if (++index % 20 == 0) await Task.Yield();
        }
    }

    private View BuildBubble(SpaceMessageDto item, SpaceMessagePayload payload, bool mine)
    {
        try
        {
            return new Border
            {
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Padding = new Thickness(10, 8),
                MaximumWidthRequest = 560,
                HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
                Margin = mine ? new Thickness(60, 2, 6, 2) : new Thickness(6, 2, 60, 2),
                BackgroundColor = mine
                    ? Color.FromArgb("#3B6FE8")
                    : Color.FromArgb("#232B3A"),
                Content = new VerticalStackLayout
                {
                    Spacing = 2,
                    Children =
                    {
                        new Label
                        {
                            Text = mine ? "Вы" : "@" + item.SenderUsername,
                            FontSize = 11,
                            TextColor = Color.FromArgb("#CCFFFFFF")
                        },
                        new Label
                        {
                            Text = payload.Text,
                            FontSize = 14,
                            TextColor = Colors.White,
                            LineBreakMode = LineBreakMode.WordWrap
                        }
                    }
                }
            };
        }
        catch (Exception ex)
        {
            CrashLog.Step($"group bubble error: {ex.Message}");
            return new Label { Text = payload.Text, TextColor = Colors.White };
        }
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

        _send.IsEnabled = false;
        _entry.Text = string.Empty;
        CrashLog.Step($"group send {_spaceId}: len={text.Length}");
        try
        {
            var payload = new SpaceMessagePayload
            {
                Kind = "text",
                Text = text,
                Mentions = SpaceMentions.ParseForSend(text,
                    (await _spaces.GetMembersAsync(_spaceId)).Select(m => m.Username), false)
            };
            await _spaces.SendPayloadAsync(_spaceId, null, payload);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Step($"group send error: {ex.Message}");
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
        finally
        {
            _send.IsEnabled = true;
        }
    }

    private async void OnInviteClicked(object? sender, EventArgs e)
    {
        var username = await DisplayPromptAsync(
            Loc.T("group_invite", "Участник"),
            Loc.T("group_invite_hint", "Логин пользователя"));
        if (string.IsNullOrWhiteSpace(username)) return;

        try
        {
            var result = await _spaces.InviteMemberAsync(_spaceId, username.Trim().TrimStart('@'));
            var message = string.IsNullOrWhiteSpace(result.Error)
                ? Loc.T("group_invited", "Участник приглашён.")
                : result.Error;
            await DisplayAlert(Loc.T("group_invite", "Участник"), message, "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }
}
