using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Каталог: поиск людей и пространств в современном стиле.</summary>
public sealed class DiscoverPage : ContentPage
{
    private readonly ApiClient _api = AppServices.Get<ApiClient>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();

    private readonly SearchBar _search = new()
    {
        Placeholder = Loc.T("discover_search", "Логин, имя или пространство")
    };
    private readonly VerticalStackLayout _peopleList = new() { Spacing = 0 };
    private readonly VerticalStackLayout _spacesList = new() { Spacing = 0 };
    private readonly VerticalStackLayout _results = new() { Spacing = 0, Padding = new Thickness(0, 0, 0, 24) };
    private readonly List<(int Index, Button Button)> _scopeButtons = new();
    private int _scopeIndex;
    private readonly List<(UserProfileDto User, View Row)> _userRows = new();
    private readonly List<(SpaceDto Space, View Row)> _spaceRows = new();
    private List<UserProfileDto>? _cachedUsers;
    private List<SpaceDto>? _cachedSpaces;
    private int _loadVersion;
    private DateTime _lastLoadUtc;

    public DiscoverPage()
    {
        Title = Loc.T("discover_title", "Каталог");
        BackgroundColor = Res("PageBackground");

        _search.TextChanged += (_, _) => FilterRows();

        var scopeRow = new HorizontalStackLayout { Spacing = 8 };
        foreach (var label in new[]
                 {
                     Loc.T("discover_people", "Люди"),
                     Loc.T("discover_spaces", "Пространства")
                 })
        {
            var index = _scopeButtons.Count;
            var button = new Button
            {
                Text = label,
                Style = (Style)AppResources["ChipButton"]
            };
            button.Clicked += (_, _) =>
            {
                _scopeIndex = index;
                UpdateScopeButtons();
                SwitchScope();
            };
            _scopeButtons.Add((index, button));
            scopeRow.Children.Add(button);
        }

        var scroll = new ScrollView
        {
            Content = _results,
            VerticalOptions = LayoutOptions.FillAndExpand,
            VerticalScrollBarVisibility = ScrollBarVisibility.Never
        };
        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new()
            },
            RowSpacing = 10,
            Padding = new Thickness(12, 8, 12, 0)
        };
        root.Children.Add(scopeRow);
        Grid.SetRow(scopeRow, 0);
        root.Children.Add(_search);
        Grid.SetRow(_search, 1);
        root.Children.Add(scroll);
        Grid.SetRow(scroll, 2);
        Content = root;

        UpdateScopeButtons();
        SwitchScope();
    }

    private static ResourceDictionary AppResources => Application.Current!.Resources;

    private static Color Res(string key) =>
        (Application.Current?.Resources[key] as Color) ?? Colors.Gray;

    private void UpdateScopeButtons()
    {
        foreach (var (index, button) in _scopeButtons)
        {
            button.Style = (Style)AppResources[index == _scopeIndex ? "ChipButtonActive" : "ChipButton"];
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        // Возврат с профиля не должен заново качать каталог.
        if (_cachedUsers is not null &&
            _cachedSpaces is not null &&
            DateTime.UtcNow - _lastLoadUtc < TimeSpan.FromMinutes(2))
        {
            return;
        }

        _cachedUsers = null;
        _cachedSpaces = null;
        _ = LoadAllAsync();
    }

    private async Task LoadAllAsync()
    {
        var version = ++_loadVersion;
        var usersTask = GetUsersAsync();
        var spacesTask = GetSpacesAsync();
        await Task.WhenAll(usersTask, spacesTask);
        if (version != _loadVersion) return;

        BuildPeopleRows(await usersTask);
        BuildSpacesRows(await spacesTask);
        _lastLoadUtc = DateTime.UtcNow;
        SwitchScope();
        FilterRows();
    }

    private async Task<List<UserProfileDto>> GetUsersAsync()
    {
        if (_cachedUsers is not null) return _cachedUsers;
        try
        {
            _cachedUsers = (await _api.ListUsersAsync(_session.ServerUrl, _session.Token!)).ToList();
        }
        catch
        {
            _cachedUsers = new();
        }
        return _cachedUsers;
    }

    private async Task<List<SpaceDto>> GetSpacesAsync()
    {
        if (_cachedSpaces is not null) return _cachedSpaces;
        try
        {
            _cachedSpaces = await _spaces.ListAsync();
        }
        catch
        {
            _cachedSpaces = new();
        }
        return _cachedSpaces;
    }

    private void BuildPeopleRows(IReadOnlyList<UserProfileDto> users)
    {
        _userRows.Clear();
        _peopleList.Children.Clear();
        foreach (var user in users
                     .Where(item => !string.Equals(item.Id, _session.User?.Id, StringComparison.Ordinal))
                     .Take(200))
        {
            var tag = string.IsNullOrWhiteSpace(user.Tag) ? user.Username : user.Tag!;
            var title = string.IsNullOrWhiteSpace(user.Nickname) ? "@" + tag : user.Nickname!;
            var row = BuildRow(
                title,
                "@" + tag,
                user.AvatarBase64,
                isSpace: false,
                async () => await Navigation.PushAsync(new UserProfilePage(user.Username)));
            _userRows.Add((user, row));
            _peopleList.Children.Add(row);
        }
        if (_peopleList.Children.Count == 0)
        {
            _peopleList.Children.Add(BuildEmpty(Loc.T("discover_people", "Люди")));
        }
    }

    private void BuildSpacesRows(IReadOnlyList<SpaceDto> spaces)
    {
        _spaceRows.Clear();
        _spacesList.Children.Clear();
        foreach (var space in spaces.Take(200))
        {
            var spaceRef = space;
            var meta = $"{TypeLabel(space.Type)} · {space.MemberCount}";
            if (space.TopicCount > 0)
            {
                meta += " · " + string.Format(Loc.T("rs_009", "{0} тем"), space.TopicCount);
            }
            var row = BuildRow(
                space.Name,
                meta,
                space.AvatarBase64,
                isSpace: true,
                async () => await Navigation.PushAsync(new SpaceChatPage(
                    spaceRef.Id, spaceRef.Name, spaceRef.Type, spaceRef.CanPost)));
            _spaceRows.Add((space, row));
            _spacesList.Children.Add(row);
        }
        if (_spacesList.Children.Count == 0)
        {
            _spacesList.Children.Add(BuildEmpty(Loc.T("space_empty", "Пространств пока нет.")));
        }
    }

    private static string TypeLabel(string type) => type switch
    {
        var value when string.Equals(value, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("rs_040", "Группа"),
        var value when string.Equals(value, SpaceTypes.Channel, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("rs_065", "Канал"),
        var value when string.Equals(value, SpaceTypes.Forum, StringComparison.OrdinalIgnoreCase) =>
            Loc.T("rs_165", "Форум"),
        _ => Loc.T("rs_150", "Сообщество")
    };

    private View BuildEmpty(string text)
    {
        var label = new Label
        {
            Text = text,
            FontSize = 14,
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 36, 0, 0)
        };
        label.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        return label;
    }

    private void SwitchScope()
    {
        _results.Children.Clear();
        _results.Children.Add(_scopeIndex == 0 ? _peopleList : _spacesList);
    }

    private void FilterRows()
    {
        var query = (_search.Text ?? string.Empty).Trim().TrimStart('@');

        foreach (var (user, row) in _userRows)
        {
            row.IsVisible = string.IsNullOrWhiteSpace(query) ||
                user.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(user.Tag) &&
                 user.Tag!.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(user.Nickname) &&
                 user.Nickname.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var (space, row) in _spaceRows)
        {
            row.IsVisible = string.IsNullOrWhiteSpace(query) ||
                space.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(space.Description) &&
                 space.Description.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
    }

    private View BuildRow(
        string titleText,
        string? subtitle,
        string? avatarBase64,
        bool isSpace,
        Func<Task> onTap)
    {
        var avatar = new Border
        {
            WidthRequest = 46,
            HeightRequest = 46,
            StrokeThickness = 0,
            VerticalOptions = LayoutOptions.Center,
            BackgroundColor = SpaceAvatar.ColorFor(titleText),
            StrokeShape = isSpace
                ? new RoundRectangle { CornerRadius = 14 }
                : new Ellipse()
        };

        ImageSource? imageSource = null;
        if (!string.IsNullOrWhiteSpace(avatarBase64))
        {
            try
            {
                var bytes = Convert.FromBase64String(avatarBase64);
                imageSource = SafeImageSource.FromStream(() => new MemoryStream(bytes));
            }
            catch { imageSource = null; }
        }

        if (imageSource is not null)
        {
            avatar.BackgroundColor = Res("SurfaceAlt");
            avatar.Content = new Image
            {
                Source = imageSource,
                Aspect = Aspect.AspectFill,
                WidthRequest = 46,
                HeightRequest = 46
            };
        }
        else
        {
            avatar.Content = new Label
            {
                Text = string.IsNullOrWhiteSpace(titleText)
                    ? "?"
                    : titleText.Trim()[..1].ToUpperInvariant(),
                FontSize = 18,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            };
        }

        var title = new Label
        {
            Text = titleText,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var second = new Label
        {
            Text = subtitle ?? string.Empty,
            FontSize = 12,
            MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        second.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            Children = { title, second }
        };

        var chevron = new Image
        {
            Source = "icon_chevron_right.png",
            WidthRequest = 18,
            HeightRequest = 18,
            VerticalOptions = LayoutOptions.Center,
            Opacity = 0.7
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)
            },
            ColumnSpacing = 12
        };
        grid.Children.Add(avatar);
        grid.Children.Add(text);
        Grid.SetColumn(text, 1);
        grid.Children.Add(chevron);
        Grid.SetColumn(chevron, 2);

        var row = new Border
        {
            Style = (Style)AppResources["Card"],
            Padding = new Thickness(10, 9),
            Margin = new Thickness(0, 2),
            Content = grid
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await onTap();
        row.GestureRecognizers.Add(tap);
        return row;
    }
}
