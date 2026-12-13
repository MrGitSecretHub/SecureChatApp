using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Список групповых чатов и создание новых групп.</summary>
public sealed class GroupsPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly LocalStore _localStore = AppServices.Get<LocalStore>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly VerticalStackLayout _list = new() { Spacing = 2, Padding = 6 };
    private readonly Picker _filter = new() { Title = Loc.T("discover_scope", "Фильтр") };
    private bool _loading;

    public GroupsPage()
    {
        Title = Loc.T("s_ui_025", "Пространства");

        foreach (var label in new[]
                 {
                     Loc.T("s_chats_all", "Все"),
                     Loc.T("group_title", "Группы"),
                     Loc.T("space_filter_channels", "Каналы"),
                     Loc.T("space_filter_forums", "Форумы"),
                     Loc.T("space_filter_communities", "Сообщества")
                 })
        {
            _filter.Items.Add(label);
        }
        _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) => _ = LoadAsync();

        var create = new Button
        {
            Text = "＋ " + Loc.T("group_create", "Создать группу"),
            Style = (Style)Application.Current!.Resources["PrimaryButton"],
            Margin = new Thickness(12, 12, 12, 0)
        };
        create.Clicked += OnCreateClicked;

        var scroll = new ScrollView
        {
            Content = _list,
            VerticalOptions = LayoutOptions.FillAndExpand
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new()
            }
        };
        root.Children.Add(create);
        Grid.SetRow(create, 0);
        root.Children.Add(_filter);
        Grid.SetRow(_filter, 1);
        root.Children.Add(scroll);
        Grid.SetRow(scroll, 2);
        Content = root;

        _ = LoadAsync();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (DateTime.UtcNow - _lastLoadUtc > TimeSpan.FromSeconds(45))
        {
            _ = LoadAsync();
        }
    }

    private DateTime _lastLoadUtc;
    private string _lastSignature = string.Empty;

    private static string IconFor(string type) => type switch
    {
        var value when string.Equals(value, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase) => "👥",
        var value when string.Equals(value, SpaceTypes.Channel, StringComparison.OrdinalIgnoreCase) => "📢",
        var value when string.Equals(value, SpaceTypes.Forum, StringComparison.OrdinalIgnoreCase) => "🧵",
        _ => "🌐"
    };

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var typeFilter = _filter.SelectedIndex switch
            {
                1 => SpaceTypes.Group,
                2 => SpaceTypes.Channel,
                3 => SpaceTypes.Forum,
                4 => SpaceTypes.Community,
                _ => string.Empty
            };

            var listTask = _spaces.ListAsync();
            var unreadTask = _localStore.GetSpaceUnreadCountsAsync(
                _session.User?.Id ?? string.Empty);

            await Task.WhenAll(listTask, unreadTask);
            var unreadBySpace = await unreadTask;

            var groups = listTask.Result
                .Where(item => string.IsNullOrWhiteSpace(typeFilter) ||
                    string.Equals(item.Type, typeFilter, StringComparison.OrdinalIgnoreCase))
                .GroupBy(item => item.Id, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderByDescending(item => item.LastMessageAtUnixMs)
                .ToList();

            var signature = string.Join("|", groups.Select(group =>
            {
                unreadBySpace.TryGetValue(group.Id, out var unread);
                return $"{group.Id}:{group.Name}:{group.MemberCount}:{group.LastMessageAtUnixMs}:{unread}";
            }));
            if (signature == _lastSignature)
            {
                _lastLoadUtc = DateTime.UtcNow;
                return;
            }

            _lastSignature = signature;
            _lastLoadUtc = DateTime.UtcNow;
            _list.Children.Clear();
            if (groups.Count == 0)
            {
                _list.Children.Add(new Label
                {
                    Text = Loc.T("space_empty", "Пространств пока нет."),
                    TextColor = (Color)Application.Current!.Resources["TextMuted"],
                    HorizontalTextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 30, 0, 0)
                });
                return;
            }

            foreach (var group in groups)
            {
                unreadBySpace.TryGetValue(group.Id, out var unread);
                _list.Children.Add(BuildRow(group, unread));
            }
        }
        catch (Exception ex)
        {
            if (_list.Children.Count == 0)
            {
                _list.Children.Add(new Label { Text = ex.Message, FontSize = 12 });
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private View BuildRow(SpaceDto space, int unread)
    {
        var preview = string.IsNullOrWhiteSpace(space.LastMessageText)
            ? Loc.T("vs_nomessages", "Нет сообщений")
            : SecureChat.App.Services.MessagePreview.Build(space.LastMessageText, 80);
        var time = SecureChat.App.Views.ConversationVm.FormatTime(space.LastMessageAtUnixMs);

        var avatar = new Border
        {
            WidthRequest = 42,
            HeightRequest = 42,
            StrokeThickness = 0,
            BackgroundColor = SecureChat.App.Views.SpaceAvatar.ColorFor(space.Id),
            VerticalOptions = LayoutOptions.Center
        };
        avatar.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 21 };
        avatar.Content = new Label
        {
            Text = IconFor(space.Type),
            FontSize = 19,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };

        var titleRow = new HorizontalStackLayout { Spacing = 6 };
        titleRow.Children.Add(new Label
        {
            Text = space.Name,
            FontAttributes = FontAttributes.Bold,
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center
        });
        titleRow.Children.Add(new Label
        {
            Text = TypeLabel(space.Type),
            FontSize = 10,
            TextColor = (Color)Application.Current!.Resources["TextMuted"],
            VerticalOptions = LayoutOptions.Center
        });
        if (unread > 0)
        {
            var badge = new Border
            {
                BackgroundColor = (Color)Application.Current!.Resources["Accent"],
                StrokeThickness = 0,
                Padding = new Thickness(6, 1),
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = unread > 99 ? "99+" : unread.ToString(),
                    FontSize = 10,
                    TextColor = (Color)Application.Current!.Resources["AccentText"]
                }
            };
            badge.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 9 };
            titleRow.Children.Add(badge);
        }

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                titleRow,
                new Label
                {
                    Text = preview,
                    FontSize = 12,
                    TextColor = (Color)Application.Current!.Resources["TextMuted"],
                    LineBreakMode = LineBreakMode.TailTruncation
                },
                new Label
                {
                    Text = SpaceMembersText(space.MemberCount) +
                           (space.TopicCount > 0
                               ? " · " + string.Format(Loc.T("space_topics_count", "{0} тем"), space.TopicCount)
                               : string.Empty),
                    FontSize = 10,
                    TextColor = (Color)Application.Current!.Resources["TextMuted"]
                }
            }
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(), new(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        grid.Children.Add(avatar);
        grid.Children.Add(text);
        Grid.SetColumn(text, 1);
        var timeLabel = new Label
        {
            Text = time,
            FontSize = 10,
            TextColor = (Color)Application.Current!.Resources["TextMuted"],
            VerticalOptions = LayoutOptions.Start
        };
        grid.Children.Add(timeLabel);
        Grid.SetColumn(timeLabel, 2);

        var row = new Border
        {
            Style = (Style)Application.Current!.Resources["Card"],
            Padding = new Thickness(8, 6),
            Margin = new Thickness(4, 2),
            Content = grid
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            try
            {
                // Все типы пространств открываем одним экраном: он умеет
                // вложения, реакции, форум и живое обновление без polling.
                await Navigation.PushAsync(new SpaceChatPage(
                    space.Id, space.Name, space.Type, space.CanPost));
            }
            catch (Exception ex)
            {
                SecureChat.App.Services.CrashLog.Step($"open space error: {ex.Message}");
                await this.ShowErrorAsync(ex);
            }
        };
        row.GestureRecognizers.Add(tap);
        return row;
    }

    private static string TypeLabel(string type) => type switch
    {
        var value when string.Equals(value, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("space_type_group", "Группа"),
        var value when string.Equals(value, SpaceTypes.Channel, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("space_type_channel", "Канал"),
        var value when string.Equals(value, SpaceTypes.Forum, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("space_type_forum", "Форум"),
        _ => Loc.T("space_type_community", "Сообщество")
    };

    private static string SpaceMembersText(int count) => count switch
    {
        <= 0 => Loc.T("space_no_members", "Нет участников"),
        1 => $"{count} " + Loc.T("space_member_one", "участник"),
        >= 2 and <= 4 => $"{count} " + Loc.T("space_member_few", "участника"),
        _ => $"{count} " + Loc.T("space_member_many", "участников")
    };

    private async void OnCreateClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new SpaceCreatePage());
    }

    private async void OnCreateGroupLegacyClicked(object? sender, EventArgs e)
    {
        var name = await DisplayPromptAsync(
            Loc.T("group_create", "Создать группу"),
            Loc.T("group_name", "Название группы"));
        if (string.IsNullOrWhiteSpace(name)) return;

        var membersRaw = await DisplayPromptAsync(
            Loc.T("group_create", "Создать группу"),
            Loc.T("group_members", "Логины участников через запятую"));
        var members = (membersRaw ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.TrimStart('@'))
            .ToList();

        try
        {
            var space = await _spaces.CreateAsync(
                name.Trim(), SpaceTypes.Group, string.Empty, isPublic: false, members);
            if (space is not null)
            {
                await Navigation.PushAsync(new SpaceChatPage(
                    space.Id, space.Name, space.Type, space.CanPost));
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }
}
