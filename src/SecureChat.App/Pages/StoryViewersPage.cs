using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Полный список просмотревших историю, с аватарами и профилями.</summary>
public sealed class StoryViewersPage : ContentPage
{
    private readonly ApiClient _api = AppServices.Get<ApiClient>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly string[] _viewers;
    private readonly VerticalStackLayout _list = new() { Spacing = 4, Padding = 12 };

    public StoryViewersPage(IReadOnlyList<string> viewers)
    {
        _viewers = viewers.ToArray();
        Title = Loc.T("stories_viewers", "Просмотрели");
        Content = new ScrollView { Content = _list };
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var profiles = new List<UserProfileDto>();
        try
        {
            var all = await _api.ListUsersAsync(_session.ServerUrl, _session.Token!);
            var names = _viewers.ToHashSet(StringComparer.OrdinalIgnoreCase);
            profiles = all.Where(item => names.Contains(item.Username)).ToList();
        }
        catch { }

        foreach (var viewer in _viewers)
        {
            var profile = profiles.FirstOrDefault(item =>
                string.Equals(item.Username, viewer, StringComparison.OrdinalIgnoreCase));
            _list.Children.Add(BuildRow(viewer, profile?.AvatarBase64));
        }
    }

    private View BuildRow(string username, string? avatarBase64)
    {
        var avatar = new Border
        {
            WidthRequest = 42,
            HeightRequest = 42,
            StrokeThickness = 0,
            BackgroundColor = (Color)Application.Current!.Resources["AccentSoft"],
            VerticalOptions = LayoutOptions.Center
        };
        avatar.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 21 };
        if (!string.IsNullOrWhiteSpace(avatarBase64))
        {
            try
            {
                var bytes = Convert.FromBase64String(avatarBase64);
                avatar.Content = new Image
                {
                    Source = SafeImageSource.FromStream(() => new MemoryStream(bytes)),
                    Aspect = Aspect.AspectFill
                };
            }
            catch { }
        }
        avatar.Content ??= new Label
        {
            Text = username.Length > 0 ? username[..1].ToUpperInvariant() : "?",
            TextColor = Colors.White,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };

        var row = new Border
        {
            Style = (Style)Application.Current!.Resources["Card"],
            Padding = 8,
            Content = new HorizontalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    avatar,
                    new Label
                    {
                        Text = "@" + username,
                        FontSize = 14,
                        VerticalOptions = LayoutOptions.Center
                    }
                }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            try { await Navigation.PushAsync(new UserProfilePage(username)); }
            catch { }
        };
        row.GestureRecognizers.Add(tap);
        return row;
    }
}
