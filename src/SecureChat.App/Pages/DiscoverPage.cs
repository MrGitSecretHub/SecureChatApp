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
    private readonly VerticalStackLayout _results = new() { Spacing = 4, Padding = 12 };
    private CancellationTokenSource? _debounce;
    private List<UserProfileDto>? _cachedUsers;
    private List<SpaceDto>? _cachedSpaces;
    private int _applyVersion;

    public DiscoverPage()
    {
        Title = Loc.T("discover_title", "Каталог");

        _scope.Items.Add(Loc.T("discover_people", "Люди"));
        _scope.Items.Add(Loc.T("discover_spaces", "Пространства"));
        _scope.SelectedIndex = 0;
        _scope.SelectedIndexChanged += (_, _) => _ = ApplyAsync();

        _search.TextChanged += (_, _) => Debounced();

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
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _cachedUsers = null;
        _cachedSpaces = null;
        _ = ApplyAsync();
    }

    private async void Debounced()
    {
        _debounce?.Cancel();
        var cts = new CancellationTokenSource();
        _debounce = cts;
        try
        {
            await Task.Delay(250, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        await ApplyAsync();
    }

    private async Task ApplyAsync()
    {
        var version = ++_applyVersion;
        _results.Children.Clear();
        var query = (_search.Text ?? string.Empty).Trim().TrimStart('@');

        if (_scope.SelectedIndex == 0)
        {
            await RenderPeopleAsync(query, version);
        }
        else
        {
            await RenderSpacesAsync(query, version);
        }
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

    private async Task RenderPeopleAsync(string query, int version)
    {
        var users = await GetUsersAsync();
        if (version != _applyVersion) return;

        var matches = users
            .Where(item => !string.Equals(item.Id, _session.User?.Id, StringComparison.Ordinal))
            .Where(item => string.IsNullOrWhiteSpace(query) ||
                item.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(item.Nickname) &&
                 item.Nickname.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Take(50)
            .ToList();

        foreach (var user in matches)
        {
            if (version != _applyVersion) return;
            _results.Children.Add(BuildRow(
                "@" + user.Username,
                user.Nickname,
                user.AvatarBase64,
                async () => await Navigation.PushAsync(new UserProfilePage(user.Username))));
        }
    }

    private async Task RenderSpacesAsync(string query, int version)
    {
        var spaces = await GetSpacesAsync();
        if (version != _applyVersion) return;

        var matches = spaces
            .Where(item => string.IsNullOrWhiteSpace(query) ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(item.Description) &&
                 item.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Take(50)
            .ToList();

        foreach (var space in matches)
        {
            if (version != _applyVersion) return;
            var spaceRef = space;
            _results.Children.Add(BuildRow(
                space.Name,
                $"{space.Type} · {space.MemberCount} · {space.TopicCount}",
                null,
                async () => await Navigation.PushAsync(new SpaceChatPage(
                    spaceRef.Id, spaceRef.Name, spaceRef.Type, spaceRef.CanPost))));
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
                    Source = ImageSource.FromStream(() => new MemoryStream(bytes)),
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
