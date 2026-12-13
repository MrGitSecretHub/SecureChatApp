using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

public partial class DesktopSpacesPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly LocalStore _localStore = AppServices.Get<LocalStore>();
    private List<SpaceDto> _all = new();
    private IReadOnlyDictionary<string, int> _unread =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Border> _rows = new(StringComparer.Ordinal);
    private SpaceDto? _selected;
    private string _filter = "all";

    public DesktopSpacesPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var listTask = _spaces.ListAsync();
            var unreadTask = _localStore.GetSpaceUnreadCountsAsync(
                AppServices.Get<AppSession>().User?.Id ?? string.Empty);
            await Task.WhenAll(listTask, unreadTask);
            _all = await listTask;
            _unread = await unreadTask;
            ApplyFilter();
            await RefreshStoriesAsync();
        }
        catch (Exception ex)
        {
            DetailSubtitle.Text = ex.Message;
        }
    }

    private static string TypeLabel(string type) => type switch
    {
        SpaceTypes.Channel => Loc.T("space_type_channel", "Канал"),
        SpaceTypes.Forum => Loc.T("space_type_forum", "Форум"),
        SpaceTypes.Community => Loc.T("space_type_community", "Сообщество"),
        _ => Loc.T("space_type_group", "Группа")
    };

    private static string MembersText(int count) => count switch
    {
        <= 0 => Loc.T("space_no_members", "Нет участников"),
        1 => $"{count} " + Loc.T("space_member_one", "участник"),
        >= 2 and <= 4 => $"{count} " + Loc.T("space_member_few", "участника"),
        _ => $"{count} " + Loc.T("space_member_many", "участников")
    };

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFilterClicked(object sender, EventArgs e)
    {
        if (sender is not Button b) return;
        _filter = b.ClassId ?? "all";
        var pills = new[] { AllFilterButton, GroupsFilterButton, ChannelsFilterButton, ForumsFilterButton, CommunitiesFilterButton };
        foreach (var pill in pills)
            pill.Style = pill == b ? (Style)Resources["DSFilterPillActive"] : (Style)Resources["DSFilterPill"];
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        SpaceGroups.Clear();
        _rows.Clear();
        var query = SearchEntry.Text?.Trim();
        var filtered = _all.Where(s =>
            (_filter == "all" || s.Type == _filter) &&
            (string.IsNullOrWhiteSpace(query) ||
             s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             s.Description.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();

        var mine = filtered.Where(s => !string.IsNullOrEmpty(s.MyRole)).ToList();
        if (mine.Count > 0)
        {
            SpaceGroups.Children.Add(SectionLabel(
                string.Format(Loc.T("space_section_mine", "Мои пространства ({0})"), mine.Count)));
            AddCards(mine);
        }
        var others = filtered.Where(s => string.IsNullOrEmpty(s.MyRole)).ToList();
        if (others.Count > 0)
        {
            SpaceGroups.Children.Add(SectionLabel(
                string.Format(Loc.T("space_section_available", "Доступные ({0})"), others.Count)));
            AddCards(others);
        }

        if (filtered.Count == 0)
        {
            SpaceGroups.Children.Add(new VerticalStackLayout
            {
                Spacing = 6,
                Margin = new Thickness(12, 24),
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("space_nothing_found", "Ничего не найдено"),
                        FontSize = 15,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalTextAlignment = TextAlignment.Center,
                        TextColor = (Color?)Application.Current?.Resources["TextPrimary"] ?? Colors.White
                    },
                    new Label
                    {
                        Text = Loc.T("space_try_other_filter", "Измените запрос или фильтр типа."),
                        FontSize = 12,
                        HorizontalTextAlignment = TextAlignment.Center,
                        TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray
                    }
                }
            });
        }

        var next = filtered.FirstOrDefault(item => item.Id == _selected?.Id)
                   ?? filtered.FirstOrDefault();
        if (next is not null)
        {
            SelectSpace(next);
        }
        else
        {
            _selected = null;
            DetailBody.IsVisible = false;
            DetailTitle.Text = Loc.T("space_title", "Пространства");
            DetailSubtitle.Text = Loc.T("space_pick_hint", "Выберите пространство слева");
        }
    }

    private static Label SectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 13,
        FontAttributes = FontAttributes.Bold,
        TextColor = (Color?)Application.Current?.Resources["TextPrimary"] ?? Colors.White,
        Margin = new Thickness(6, 8, 6, 4)
    };

    private void AddCards(List<SpaceDto> items)
    {
        foreach (var space in items)
        {
            var avatar = new Border
            {
                WidthRequest = 42, HeightRequest = 42,
                BackgroundColor = SecureChat.App.Views.SpaceAvatar.ColorFor(string.IsNullOrEmpty(space.Id) ? space.Name : space.Id),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Content = new Label
                {
                    Text = SecureChat.App.Views.SpaceAvatar.GlyphFor(space.Type),
                    FontSize = 17, FontAttributes = FontAttributes.Bold,
                    TextColor = Colors.White,
                    HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center
                }
            };
            var info = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            info.Children.Add(new Label
            {
                Text = space.Name,
                FontSize = 14, FontAttributes = FontAttributes.Bold,
                TextColor = (Color?)Application.Current?.Resources["TextPrimary"] ?? Colors.White,
                LineBreakMode = LineBreakMode.TailTruncation
            });
            var preview = string.IsNullOrWhiteSpace(space.LastMessageText)
                ? space.Description
                : SecureChat.App.Services.MessagePreview.Build(space.LastMessageText, 70);
            if (!string.IsNullOrWhiteSpace(preview))
            {
                info.Children.Add(new Label
                {
                    Text = preview,
                    FontSize = 11,
                    TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 1
                });
            }
            info.Children.Add(new Label
            {
                Text = $"{TypeLabel(space.Type)} · {MembersText(space.MemberCount)}",
                FontSize = 10,
                TextColor = (Color?)Application.Current?.Resources["TextDisabled"] ?? Colors.DimGray,
                LineBreakMode = LineBreakMode.TailTruncation
            });

            var time = new Label
            {
                Text = space.LastMessageAtUnixMs > 0
                    ? SecureChat.App.Views.ConversationVm.FormatTime(space.LastMessageAtUnixMs)
                    : string.Empty,
                FontSize = 10,
                TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray,
                HorizontalOptions = LayoutOptions.End,
                VerticalOptions = LayoutOptions.Center
            };
            var unread = _unread.TryGetValue(space.Id, out var count) ? count : 0;
            var badge = new Border
            {
                IsVisible = unread > 0,
                BackgroundColor = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue,
                StrokeThickness = 0,
                Padding = new Thickness(6, 1),
                HorizontalOptions = LayoutOptions.End,
                Content = new Label
                {
                    Text = unread > 99 ? "99+" : unread.ToString(),
                    FontSize = 9,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = (Color?)Application.Current?.Resources["AccentText"] ?? Colors.White
                }
            };
            badge.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 9 };

            var meta = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
            meta.Children.Add(time);
            meta.Children.Add(badge);

            var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 4), MinimumHeightRequest = 56 };
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(42)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(avatar, 0); grid.Children.Add(avatar);
            Grid.SetColumn(info, 1); grid.Children.Add(info);
            Grid.SetColumn(meta, 2); grid.Children.Add(meta);

            var row = new Border
            {
                StrokeThickness = 0,
                Padding = 2,
                BackgroundColor = Colors.Transparent,
                Content = grid
            };
            row.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => SelectSpace(space);
            row.GestureRecognizers.Add(tap);
            _rows[space.Id] = row;
            SpaceGroups.Children.Add(row);
        }
    }

    private void SelectSpace(SpaceDto space)
    {
        _selected = space;
        var selectedColor = (Color?)Application.Current?.Resources["AccentSoft"] ?? Colors.Transparent;
        foreach (var pair in _rows)
        {
            pair.Value.BackgroundColor = string.Equals(pair.Key, space.Id, StringComparison.OrdinalIgnoreCase)
                ? selectedColor
                : Colors.Transparent;
        }

        DetailTitle.Text = space.Name;
        DetailSubtitle.Text = $"{TypeLabel(space.Type)} · {MembersText(space.MemberCount)}";
        DetailBody.IsVisible = true;
        DetailName.Text = space.Name;
        DetailType.TextColor = SecureChat.App.Views.SpaceAvatar.ColorFor(string.IsNullOrEmpty(space.Id) ? space.Name : space.Id);
        DetailType.Text = TypeLabel(space.Type);
        DetailMembers.Text = MembersText(space.MemberCount) +
            (space.TopicCount > 0 ? " · " + string.Format(Loc.T("space_topics_count", "{0} тем"), space.TopicCount) : string.Empty);
        DetailDescription.Text = space.Description;
    }

    private async void OnOpenSpaceClicked(object sender, EventArgs e)
    {
        if (_selected is null) return;
        await Navigation.PushAsync(new SpaceChatPage(_selected.Id, _selected.Name, _selected.Type, _selected.CanPost));
    }

    private async void OnDetailMediaClicked(object sender, EventArgs e)
    {
        if (_selected is null) return;
        await Navigation.PushAsync(new SpaceMediaPage(_selected.Id, null));
    }

    private async void OnDetailSettingsClicked(object sender, EventArgs e)
    {
        if (_selected is null) return;
        await Navigation.PushAsync(new SpaceSettingsPage(_selected.Id, _selected.Name, _selected.Type));
    }

    private async void OnDetailStoriesClicked(object sender, EventArgs e)
    {
        if (_selected is null) return;
        var items = (await AppServices.Get<StoryService>().GetAsync())
            .Where(s => s.SpaceId == _selected.Id).OrderByDescending(s => s.CreatedAtUnixMs).ToList();
        if (items.Count == 0)
        {
            await DisplayAlert("Истории", "В этом пространстве пока нет историй.", "OK");
            return;
        }
        await Navigation.PushAsync(new StoryViewerPage(items, 0));
    }

    private async Task RefreshStoriesAsync()
    {
        StoriesStrip.Clear();
        try
        {
            var items = (await AppServices.Get<StoryService>().GetAsync())
                .Where(s => !string.IsNullOrWhiteSpace(s.SpaceId)).ToList();
            if (items.Count == 0)
            {
                StoriesStrip.Children.Add(new Label { Text = "Нет историй", FontSize = 12, TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray, VerticalOptions = LayoutOptions.Center });
                return;
            }
            foreach (var group in items.GroupBy(s => s.SpaceId!, StringComparer.OrdinalIgnoreCase))
            {
                var list = group.OrderByDescending(s => s.CreatedAtUnixMs).ToList();
                var space = _all.FirstOrDefault(s => s.Id == group.Key);
                var btn = new Button
                {
                    Text = SecureChat.App.Views.SpaceAvatar.GlyphFor(space?.Type ?? "group"),
                    WidthRequest = 36, HeightRequest = 36, CornerRadius = 18, Padding = 0, FontSize = 12,
                    TextColor = Colors.White,
                    BackgroundColor = SecureChat.App.Views.SpaceAvatar.ColorFor(
                        string.IsNullOrEmpty(space?.Id) ? (space?.Name ?? group.Key) : space!.Id)
                };
                btn.Clicked += async (_, _) => await Navigation.PushAsync(new StoryViewerPage(list, 0));
                StoriesStrip.Children.Add(btn);
            }
        }
        catch { }
    }

    private async void OnStoriesAddClicked(object sender, EventArgs e)
    {
        var action = await DisplayActionSheet("История пространства", "Отмена", null,
            _all.Where(s => !string.IsNullOrEmpty(s.MyRole)).Select(s => s.Name).ToArray());
        if (string.IsNullOrWhiteSpace(action)) return;
        var space = _all.FirstOrDefault(s => s.Name == action);
        if (space is null) return;
        await Navigation.PushAsync(new StoryCreatePage(space.Id));
    }

    private async void OnCommunitiesClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new CommunitiesPage());
    }

    private async void OnCreateSpaceClicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new SpaceCreatePage());
    }
}
