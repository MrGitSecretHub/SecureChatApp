using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Телефонное меню настроек: сгруппированные карточки-строки, каждая
/// открывает отдельный экран с соответствующими параметрами.
/// </summary>
public partial class SettingsHubPage : ContentPage
{
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly UpdateService _updates = AppServices.Get<UpdateService>();
    private bool _versionSubscribed;

    public SettingsHubPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_versionSubscribed)
        {
            _versionSubscribed = true;
            _updates.StateChanged += OnVersionStateChanged;
        }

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

        RefreshVersionUi();
        _ = RefreshVersionsAsync();
    }

    protected override void OnDisappearing()
    {
        if (_versionSubscribed)
        {
            _versionSubscribed = false;
            _updates.StateChanged -= OnVersionStateChanged;
        }

        base.OnDisappearing();
    }

    private void OnVersionStateChanged() =>
        MainThread.BeginInvokeOnMainThread(RefreshVersionUi);

    private async Task RefreshVersionsAsync()
    {
        try
        {
            await _updates.RefreshServerInfoAsync();
        }
        catch
        {
            // Состояние покажет RefreshVersionUi.
        }

        MainThread.BeginInvokeOnMainThread(RefreshVersionUi);
    }

    private void RefreshVersionUi()
    {
        ClientVersionLabel.Text = _updates.CurrentVersion;

        if (_updates.ServerVersionKnown)
        {
            ServerVersionLabel.Text = _updates.ServerVersion;
        }
        else if (_updates.ServerCheckFailed)
        {
            ServerVersionLabel.Text = Loc.T("version_server_unknown", "Версия сервера не определена");
        }
        else if (_updates.ServerVersionChecked)
        {
            ServerVersionLabel.Text = Loc.T("version_server_unknown", "Версия сервера не определена");
        }
        else
        {
            ServerVersionLabel.Text = "…";
        }

        if (_updates.ServerRequiresNewerClient)
        {
            VersionStatusLabel.Text = string.Format(
                Loc.T("version_server_requires_newer",
                    "Сервер требует версию клиента {0} или новее. Обновите приложение."),
                _updates.MinClientVersion);
            VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Danger");
            return;
        }

        switch (_updates.ClientState)
        {
            case UpdateClientState.UpdateAvailable:
                VersionStatusLabel.Text = string.Format(
                    Loc.T("version_status_update_available", "Доступно обновление {0}"),
                    _updates.LatestVersion);
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Accent");
                break;
            case UpdateClientState.UpToDate:
                VersionStatusLabel.Text = Loc.T("version_status_up_to_date", "Актуальная версия");
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Success");
                break;
            case UpdateClientState.Failed:
                VersionStatusLabel.Text = Loc.T("version_status_check_failed", "Не удалось проверить обновления");
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "Warning");
                break;
            default:
                VersionStatusLabel.Text = Loc.T("version_status_unchecked", "Версия ещё не проверялась");
                VersionStatusLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
                break;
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

    private async void OnLinkCallClicked(object? sender, EventArgs e)
    {
        var title = Loc.T("call_link_title", "Звонок по ссылке");
        var audio = Loc.T("call_audio", "Аудиозвонок");
        var video = Loc.T("call_video", "Видеозвонок");
        var choice = await DisplayActionSheet(
            title,
            Loc.T("common_cancel", "Отмена"),
            null,
            audio,
            video);
        if (string.IsNullOrWhiteSpace(choice) || choice == Loc.T("common_cancel", "Отмена"))
        {
            return;
        }

        var ok = await AppServices.Get<CallService>().StartLinkCallAsync(
            title,
            string.Equals(choice, video, StringComparison.Ordinal));
        if (!ok)
        {
            await DisplayAlert(
                title,
                Loc.T("call_no_connection", "Нет соединения с сервером."),
                Loc.T("common_ok", "ОК"));
        }
    }

    private async void OnUpdateClicked(object sender, EventArgs e)
    {
        await _updates.CheckManuallyAsync(this);
        RefreshVersionUi();
    }

    private async void OnSectionTapped(object? sender, TappedEventArgs e)
    {
        var section = e.Parameter as string ??
                      (sender as TapGestureRecognizer)?.CommandParameter as string;
        if (string.IsNullOrWhiteSpace(section))
        {
            return;
        }

        if (string.Equals(section, "devices", StringComparison.OrdinalIgnoreCase))
        {
            await Navigation.PushAsync(new SessionsPage());
            return;
        }

        if (string.Equals(section, "about", StringComparison.OrdinalIgnoreCase))
        {
            await Navigation.PushAsync(AppServices.Get<AboutSupportPage>());
            return;
        }

        await Navigation.PushAsync(new SettingsPage(section));
    }
}
