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
    private IReadOnlyList<string> _pinnedIds = Array.Empty<string>();
    private IReadOnlyList<string> _mutedIds = Array.Empty<string>();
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
        _spaces.Subscribe();
        _spaces.SpaceUpdated += OnSpaceUpdated;
        await LoadAsync();
    }

    protected override void OnDisappearing()
    {
        _spaces.SpaceUpdated -= OnSpaceUpdated;
        base.OnDisappearing();
    }

    private void OnSpaceUpdated(SpaceDto space) =>
        MainThread.BeginInvokeOnMainThread(() => _ = LoadAsync());

    private async Task LoadAsync()
    {
        try
        {
            var listTask = _spaces.ListAsync();
            var unreadTask = _localStore.GetSpaceUnreadCountsAsync(
                AppServices.Get<AppSession>().User?.Id ?? string.Empty);
            var pinnedTask = _localStore.GetPinnedSpaceIdsAsync();
            var mutedTask = _localStore.GetMutedSpaceIdsAsync();
            await Task.WhenAll(listTask, unreadTask, pinnedTask, mutedTask);
            _all = await listTask;
            _unread = await unreadTask;
            _pinnedIds = await pinnedTask;
            _mutedIds = await mutedTask;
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
        SpaceTypes.Channel => Loc.T("rs_065", "Канал"),
        SpaceTypes.Forum => Loc.T("rs_165", "Форум"),
        SpaceTypes.Community => Loc.T("rs_150", "Сообщество"),
        _ => Loc.T("rs_040", "Группа")
    };

    private static string MembersText(int count) => count <= 0
        ? Loc.T("rs_130", "Пока нет участников.")
        : string.Format(Loc.T("uc_000", "{0} участников"), count);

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

        var mine = filtered.Where(s => !string.IsNullOrEmpty(s.MyRole))
            .OrderByDescending(s => IsSpacePinned(s.Id))
            .ThenByDescending(s => s.LastMessageAtUnixMs).ToList();
        if (mine.Count > 0)
        {
            SpaceGroups.Children.Add(SectionLabel(
                $"{Loc.T("spaces_section_my", "Мои пространства")} ({mine.Count})"));
            AddCards(mine);
        }
        var others = filtered.Where(s => string.IsNullOrEmpty(s.MyRole))
            .OrderByDescending(s => IsSpacePinned(s.Id))
            .ThenByDescending(s => s.LastMessageAtUnixMs).ToList();
        if (others.Count > 0)
        {
            SpaceGroups.Children.Add(SectionLabel(
                $"{Loc.T("spaces_section_available", "Доступные")} ({others.Count})"));
            AddCards(others);
        }

        if (filtered.Count == 0)
        {
            SpaceGroups.Children.Add(new Label
            {
                Text = Loc.T("ui_087", "Ничего не найдено"),
                FontSize = 14,
                HorizontalTextAlignment = TextAlignment.Center,
                Margin = new Thickness(12, 24),
                TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray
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
            DetailTitle.Text = Loc.T("spaces_title", "Пространства");
            DetailSubtitle.Text = Loc.T("ui_020", "Выберите чат");
        }
    }

    private static ImageSource AvatarSource(SpaceDto space)
    {
        if (!string.IsNullOrWhiteSpace(space.AvatarBase64))
        {
            try
            {
                return SafeImageSource.FromBytes(Convert.FromBase64String(space.AvatarBase64));
            }
            catch (FormatException)
            {
                // Повреждённый base64 — показываем стандартный значок типа.
            }
        }

        return SecureChat.App.Views.SpaceAvatar.IconSourceFor(space.Type);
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
            var avatarSource = AvatarSource(space);
        var avatar = new Border
            {
                WidthRequest = 42, HeightRequest = 42,
                BackgroundColor = SecureChat.App.Views.SpaceAvatar.ColorFor(string.IsNullOrEmpty(space.Id) ? space.Name : space.Id),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Content = new Image
                {
                    Source = avatarSource,
                    WidthRequest = string.IsNullOrWhiteSpace(space.AvatarBase64) ? 22 : 42,
                    HeightRequest = string.IsNullOrWhiteSpace(space.AvatarBase64) ? 22 : 42,
                    Aspect = Aspect.AspectFill,
                    HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center
                }
            };
            var info = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            info.Children.Add(new Label
            {
                Text = (IsSpacePinned(space.Id) ? "📌 " : string.Empty) + space.Name,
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

            var menuButton = new Button
            {
                Text = "⋮",
                FontSize = 14,
                WidthRequest = 26,
                HeightRequest = 26,
                MinimumWidthRequest = 0,
                MinimumHeightRequest = 0,
                Padding = 0,
                HorizontalOptions = LayoutOptions.End,
                VerticalOptions = LayoutOptions.Center
            };
            menuButton.Clicked += (_, _) => _ = ShowSpaceMenuAsync(space);

            var meta = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
            meta.Children.Add(menuButton);
            meta.Children.Add(time);
            meta.Children.Add(badge);

            var grid = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 4), MinimumHeightRequest = 56 };
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(42)));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(avatar, 0); grid.Children.Add(avatar);
            Grid.SetColumn(info, 1); grid.Children.Add(info);
            Grid.SetColumn(meta, 2); grid.Children.Add(meta);

            var isActive = string.Equals(space.Id, _selected?.Id, StringComparison.OrdinalIgnoreCase);
            var borderColor = (Color?)Application.Current?.Resources["BorderColor"] ?? Colors.Gray;
            var accent = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue;
            var surface = (Color?)Application.Current?.Resources["Surface"] ?? Colors.Transparent;
            var accentSoft = (Color?)Application.Current?.Resources["AccentSoft"] ?? surface;
            var row = new Border
            {
                Margin = new Thickness(4, 2),
                Padding = new Thickness(8, 6),
                StrokeThickness = 1,
                Stroke = isActive ? accent : borderColor,
                BackgroundColor = isActive ? accentSoft : surface,
                Content = grid
            };
            row.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 };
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
        var surface = (Color?)Application.Current?.Resources["Surface"] ?? Colors.Transparent;
        var accent = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue;
        var borderColor = (Color?)Application.Current?.Resources["BorderColor"] ?? Colors.Gray;
        foreach (var pair in _rows)
        {
            var selected = string.Equals(pair.Key, space.Id, StringComparison.OrdinalIgnoreCase);
            pair.Value.BackgroundColor = selected ? selectedColor : surface;
            pair.Value.Stroke = selected ? accent : borderColor;
        }

        DetailTitle.Text = space.Name;
        DetailSubtitle.Text = $"{TypeLabel(space.Type)} · {MembersText(space.MemberCount)}";
        DetailBody.IsVisible = true;

        DetailAvatar.BackgroundColor = SecureChat.App.Views.SpaceAvatar.ColorFor(
            string.IsNullOrEmpty(space.Id) ? space.Name : space.Id);
        DetailAvatarImage.Source = AvatarSource(space);
        DetailName.Text = space.Name;
        DetailType.TextColor = SecureChat.App.Views.SpaceAvatar.ColorFor(
            string.IsNullOrEmpty(space.Id) ? space.Name : space.Id);
        DetailType.Text = TypeLabel(space.Type);
        DetailMembers.Text = space.MemberCount.ToString();
        DetailTopics.Text = space.TopicCount.ToString();
        DetailUnread.Text = _unread.TryGetValue(space.Id, out var unread) && unread > 0
            ? (unread > 99 ? "99+" : unread.ToString())
            : "0";
        DetailDescription.Text = space.Description;
        DetailPinButton.Text = IsSpacePinned(space.Id)
            ? Loc.T("chat_unpin", "📌 Открепить чат")
            : Loc.T("chat_pin", "📌 Закрепить чат");
        DetailMuteButton.Text = IsSpaceMuted(space.Id)
            ? Loc.T("rs_217", "🔔 Включить звук")
            : Loc.T("rs_211", "🔇 Без звука");

        var preview = string.IsNullOrWhiteSpace(space.LastMessageText)
            ? string.Empty
            : MessagePreview.Build(space.LastMessageText, 160);
        DetailPreview.Text = preview;
        DetailPreviewCard.IsVisible = !string.IsNullOrWhiteSpace(preview);
    }

    private bool IsSpacePinned(string? id) =>
        !string.IsNullOrEmpty(id) &&
        _pinnedIds.Any(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase));

    private bool IsSpaceMuted(string? id) =>
        !string.IsNullOrEmpty(id) &&
        _mutedIds.Any(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase));

    private async Task ShowSpaceMenuAsync(SpaceDto space)
    {
        var pinAction = IsSpacePinned(space.Id)
            ? Loc.T("chat_unpin", "📌 Открепить чат")
            : Loc.T("chat_pin", "📌 Закрепить чат");
        var muteAction = IsSpaceMuted(space.Id)
            ? Loc.T("rs_217", "🔔 Включить звук")
            : Loc.T("rs_211", "🔇 Без звука");
        var choice = await DisplayActionSheet(
            space.Name, "Отмена", null,
            Loc.T("ui_097", "Открыть"), pinAction, muteAction,
            Loc.T("ui_062", "Медиа"), Loc.T("common_settings", "Настройки"));
        if (choice == pinAction)
        {
            await _localStore.SetSpacePinnedAsync(space.Id, !IsSpacePinned(space.Id));
            await LoadAsync();
        }
        else if (choice == muteAction)
        {
            await _localStore.SetSpaceMutedAsync(space.Id, !IsSpaceMuted(space.Id));
            await LoadAsync();
        }
        else if (choice == Loc.T("ui_097", "Открыть"))
        {
            await Navigation.PushAsync(new SpaceChatPage(space.Id, space.Name, space.Type, space.CanPost));
        }
        else if (choice == Loc.T("ui_062", "Медиа"))
        {
            await Navigation.PushAsync(new SpaceMediaPage(space.Id, null));
        }
        else if (choice == Loc.T("common_settings", "Настройки"))
        {
            await Navigation.PushAsync(new SpaceSettingsPage(space.Id, space.Name, space.Type));
        }
    }

    private async void OnDetailPinClicked(object sender, EventArgs e)
    {
        if (_selected is null) return;
        await _localStore.SetSpacePinnedAsync(_selected.Id, !IsSpacePinned(_selected.Id));
        await LoadAsync();
    }

    private async void OnDetailMuteClicked(object sender, EventArgs e)
    {
        if (_selected is null) return;
        await _localStore.SetSpaceMutedAsync(_selected.Id, !IsSpaceMuted(_selected.Id));
        await LoadAsync();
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
                    ImageSource = SecureChat.App.Views.SpaceAvatar.IconSourceFor(space?.Type ?? "group"),
                    WidthRequest = 36, HeightRequest = 36, CornerRadius = 18, Padding = 8,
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
