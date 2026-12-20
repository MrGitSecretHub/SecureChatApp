using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Телефонное меню настроек: сгруппированные карточки-строки, каждая
/// открывает отдельный экран с соответствующими параметрами.
/// </summary>
public partial class SettingsHubPage : ContentPage
{
    private readonly AppSession _session = AppServices.Get<AppSession>();

    public SettingsHubPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        var username = _session.Username ?? string.Empty;
        var tag = string.IsNullOrWhiteSpace(_session.User?.Tag) ? _session.Username : _session.Tag;
        var nickname = string.IsNullOrWhiteSpace(_session.Nickname) ? username : _session.Nickname;
        HubNicknameLabel.Text = string.IsNullOrWhiteSpace(nickname)
            ? Loc.T("s_settings_profile", "Профиль")
            : nickname;
        HubUsernameLabel.Text = string.IsNullOrWhiteSpace(tag) ? string.Empty : "@" + tag;
        HubAvatarInitial.Text = string.IsNullOrWhiteSpace(username)
            ? "?"
            : username[..1].ToUpperInvariant();

        var avatar = _session.AvatarBase64 ?? _session.User?.AvatarBase64;
        ImageSource? image = null;
        if (!string.IsNullOrWhiteSpace(avatar))
        {
            try
            {
                image = SafeImageSource.FromBytes(Convert.FromBase64String(avatar));
            }
            catch (FormatException)
            {
                image = null;
            }
        }

        if (image is not null)
        {
            HubAvatarImage.Source = image;
            HubAvatarImage.IsVisible = true;
            HubAvatarInitial.IsVisible = false;
        }
        else
        {
            HubAvatarImage.Source = null;
            HubAvatarImage.IsVisible = false;
            HubAvatarInitial.IsVisible = true;
        }
    }

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        if (Navigation.NavigationStack.Count > 1)
        {
            await Navigation.PopAsync();
            return;
        }

        if (Shell.Current is not null)
        {
            await Shell.Current.GoToAsync("//chats");
        }
    }

    private async void OnUpdateClicked(object sender, EventArgs e)
    {
        await AppServices.Get<UpdateService>().CheckManuallyAsync(this);
    }

    private async void OnSectionTapped(object? sender, TappedEventArgs e)
    {
        var section = e.Parameter as string ??
                      (sender as TapGestureRecognizer)?.CommandParameter as string;
        if (string.IsNullOrWhiteSpace(section))
        {
            return;
        }

        await Navigation.PushAsync(new SettingsPage(section));
    }
}
