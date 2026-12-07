using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Список групповых чатов и создание новых групп.</summary>
public sealed class GroupsPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly VerticalStackLayout _list = new() { Spacing = 4, Padding = 12 };
    private readonly Picker _filter = new() { Title = Loc.T("discover_scope", "Фильтр") };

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
        _ = LoadAsync();
    }

    private static string IconFor(string type) => type switch
    {
        var value when string.Equals(value, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase) => "👥",
        var value when string.Equals(value, SpaceTypes.Channel, StringComparison.OrdinalIgnoreCase) => "📢",
        var value when string.Equals(value, SpaceTypes.Forum, StringComparison.OrdinalIgnoreCase) => "🧵",
        _ => "🌐"
    };

    private async Task LoadAsync()
    {
        _list.Children.Clear();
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

            var groups = (await _spaces.ListAsync())
                .Where(item => string.IsNullOrWhiteSpace(typeFilter) ||
                    string.Equals(item.Type, typeFilter, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.LastMessageAtUnixMs)
                .ToList();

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
                var current = group;
                var row = new Border
                {
                    Style = (Style)Application.Current!.Resources["Card"],
                    Padding = 10,
                    Content = new HorizontalStackLayout
                    {
                        Spacing = 10,
                        Children =
                        {
                            new Label
                            {
                                Text = IconFor(current.Type),
                                FontSize = 22,
                                VerticalOptions = LayoutOptions.Center
                            },
                            new VerticalStackLayout
                            {
                                Spacing = 2,
                                Children =
                                {
                                    new Label { Text = current.Name, FontAttributes = FontAttributes.Bold },
                                    new Label
                                    {
                                        Text = $"{current.MemberCount} · {current.TopicCount}",
                                        FontSize = 11,
                                        TextColor = (Color)Application.Current!.Resources["TextMuted"]
                                    }
                                }
                            }
                        }
                    }
                };
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) =>
                    await Navigation.PushAsync(new GroupChatPage(current));
                row.GestureRecognizers.Add(tap);
                _list.Children.Add(row);
            }
        }
        catch (Exception ex)
        {
            _list.Children.Add(new Label { Text = ex.Message, FontSize = 12 });
        }
    }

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
                await Navigation.PushAsync(new GroupChatPage(space));
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
    }
}
