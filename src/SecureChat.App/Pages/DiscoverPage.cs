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

    public DiscoverPage()
    {
        Title = Loc.T("discover_title", "Каталог");

        _scope.Items.Add(Loc.T("discover_people", "Люди"));
        _scope.Items.Add(Loc.T("discover_spaces", "Пространства"));
        _scope.SelectedIndex = 0;
        _scope.SelectedIndexChanged += (_, _) => _ = ApplyAsync();

        _search.TextChanged += (_, _) => Debounced();

        Content = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                _scope,
                _search,
                new ScrollView { Content = _results, VerticalOptions = LayoutOptions.FillAndExpand }
            }
        };

        _ = ApplyAsync();
    }

    private void Debounced()
    {
        _debounce?.Cancel();
        _debounce = new CancellationTokenSource();
        var token = _debounce.Token;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(300, token); }
            catch (TaskCanceledException) { return; }
            if (token.IsCancellationRequested) return;
            MainThread.BeginInvokeOnMainThread(() => _ = ApplyAsync());
        });
    }

    private async Task ApplyAsync()
    {
        _results.Children.Clear();
        var query = (_search.Text ?? string.Empty).Trim().TrimStart('@');

        if (_scope.SelectedIndex == 0)
        {
            await RenderPeopleAsync(query);
        }
        else
        {
            await RenderSpacesAsync(query);
        }
    }

    private async Task RenderPeopleAsync(string query)
    {
        List<UserProfileDto> users;
        try
        {
            users = (await _api.ListUsersAsync(_session.ServerUrl, _session.Token!)).ToList();
        }
        catch
        {
            users = new();
        }

        var matches = users
            .Where(item => !string.Equals(item.Id, _session.User?.Id, StringComparison.Ordinal))
            .Where(item => string.IsNullOrWhiteSpace(query) ||
                item.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(item.Nickname) &&
                 item.Nickname.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Take(100);

        foreach (var user in matches)
        {
            _results.Children.Add(BuildRow(
                "@" + user.Username,
                user.Nickname,
                user.AvatarBase64,
                async () => await Navigation.PushAsync(new UserProfilePage(user.Username))));
        }
    }

    private async Task RenderSpacesAsync(string query)
    {
        List<SpaceDto> spaces;
        try
        {
            spaces = await _spaces.ListAsync();
        }
        catch
        {
            spaces = new();
        }

        var matches = spaces
            .Where(item => string.IsNullOrWhiteSpace(query) ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(item.Description) &&
                 item.Description.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Take(100);

        foreach (var space in matches)
        {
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
