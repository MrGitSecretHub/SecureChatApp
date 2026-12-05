using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Список групповых чатов и создание новых групп.</summary>
public sealed class GroupsPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly VerticalStackLayout _list = new() { Spacing = 4, Padding = 12 };

    public GroupsPage()
    {
        Title = Loc.T("group_title", "Группы");

        var create = new Button
        {
            Text = "＋ " + Loc.T("group_create", "Создать группу"),
            Style = (Style)Application.Current!.Resources["PrimaryButton"],
            Margin = new Thickness(12, 12, 12, 0)
        };
        create.Clicked += OnCreateClicked;

        Content = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                create,
                new ScrollView { Content = _list, VerticalOptions = LayoutOptions.FillAndExpand }
            }
        };

        _ = LoadAsync();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _list.Children.Clear();
        try
        {
            var groups = (await _spaces.ListAsync())
                .Where(item => string.Equals(item.Type, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.LastMessageAtUnixMs)
                .ToList();

            if (groups.Count == 0)
            {
                _list.Children.Add(new Label
                {
                    Text = Loc.T("group_empty", "Групп пока нет."),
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
                            new Label { Text = "👥", FontSize = 22, VerticalOptions = LayoutOptions.Center },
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
        await Navigation.PushAsync(new SpaceCreatePage(groupOnly: true));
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
