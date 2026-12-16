using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Каталог: поиск людей и пространств/каналов.</summary>
public sealed class DiscoverPage : ContentPage
{
    private readonly ApiClient _api = AppServices.Get<ApiClient>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();

    private readonly SearchBar _search = new() { Placeholder = Loc.T("discover_search", "Логин, имя или пространство") };
    private readonly Picker _scope = new() { Title = Loc.T("discover_scope", "Искать") };
    private readonly VerticalStackLayout _peopleList = new() { Spacing = 4 };
    private readonly VerticalStackLayout _spacesList = new() { Spacing = 4 };
    private readonly VerticalStackLayout _results = new() { Spacing = 4, Padding = 12 };

    private readonly List<(UserProfileDto User, View Row)> _userRows = new();
    private readonly List<(SpaceDto Space, View Row)> _spaceRows = new();
    private List<UserProfileDto>? _cachedUsers;
    private List<SpaceDto>? _cachedSpaces;
    private int _loadVersion;
    private DateTime _lastLoadUtc;

    public DiscoverPage()
    {
        Title = Loc.T("discover_title", "Каталог");

        _scope.Items.Add(Loc.T("discover_people", "Люди"));
        _scope.Items.Add(Loc.T("discover_spaces", "Пространства"));
        _scope.SelectedIndex = 0;
        _scope.SelectedIndexChanged += (_, _) => SwitchScope();

        // Фильтр только переключает IsVisible уже созданных строк —
        // никаких запросов и пересборки списка на каждую букву.
        _search.TextChanged += (_, _) => FilterRows();

        var scroll = new ScrollView
        {
            Content = _results,
            VerticalOptions = LayoutOptions.FillAndExpand
        };
        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new()
            },
            RowSpacing = 8,
            Padding = 6
        };
        root.Children.Add(_scope);
        Grid.SetRow(_scope, 0);
        root.Children.Add(_search);
        Grid.SetRow(_search, 1);
        root.Children.Add(scroll);
        Grid.SetRow(scroll, 2);
        Content = root;

        SwitchScope();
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
            var row = BuildRow(
                "@" + user.Username,
                user.Nickname,
                user.AvatarBase64,
                async () => await Navigation.PushAsync(new UserProfilePage(user.Username)));
            _userRows.Add((user, row));
            _peopleList.Children.Add(row);
        }
    }

    private void BuildSpacesRows(IReadOnlyList<SpaceDto> spaces)
    {
        _spaceRows.Clear();
        _spacesList.Children.Clear();
        foreach (var space in spaces.Take(200))
        {
            var spaceRef = space;
            var row = BuildRow(
                space.Name,
                $"{space.Type} · {space.MemberCount} · {space.TopicCount}",
                null,
                async () => await Navigation.PushAsync(new SpaceChatPage(
                    spaceRef.Id, spaceRef.Name, spaceRef.Type, spaceRef.CanPost)));
            _spaceRows.Add((space, row));
            _spacesList.Children.Add(row);
        }
    }

    private void SwitchScope()
    {
        _results.Children.Clear();
        _results.Children.Add(_scope.SelectedIndex == 0 ? _peopleList : _spacesList);
    }

    private void FilterRows()
    {
        var query = (_search.Text ?? string.Empty).Trim().TrimStart('@');

        foreach (var (user, row) in _userRows)
        {
            row.IsVisible = string.IsNullOrWhiteSpace(query) ||
                user.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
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

    private View BuildRow(string title, string? subtitle, string? avatarBase64, Func<Task> onTap)
    {
        var row = new Border
        {
            Style = (Style)Application.Current!.Resources["Card"],
            Padding = 10,
            Margin = new Thickness(0, 2)
        };

        View avatar;
        if (!string.IsNullOrWhiteSpace(avatarBase64))
        {
            try
            {
                var bytes = Convert.FromBase64String(avatarBase64);
                avatar = new Image
                {
                    Source = SafeImageSource.FromStream(() => new MemoryStream(bytes)),
                    Aspect = Aspect.AspectFill,
                    WidthRequest = 40,
                    HeightRequest = 40
                };
            }
            catch { avatar = new Label { Text = "👤", FontSize = 22 }; }
        }
        else
        {
            avatar = new Label { Text = "👥", FontSize = 22 };
        }

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = title, FontSize = 14, FontAttributes = FontAttributes.Bold },
                new Label
                {
                    Text = subtitle ?? string.Empty,
                    FontSize = 11,
                    TextColor = (Color)Application.Current!.Resources["TextMuted"]
                }
            }
        };

        row.Content = new HorizontalStackLayout
        {
            Spacing = 10,
            Children = { avatar, text }
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await onTap();
        row.GestureRecognizers.Add(tap);
        return row;
    }
}
