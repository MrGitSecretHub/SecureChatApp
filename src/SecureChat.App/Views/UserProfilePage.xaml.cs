using SecureChat.App.Pages;
using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Views;

/// <summary>
/// Публичный профиль участника: аватар, имя, статус, «о себе», отпечаток
/// ключа и кнопка «Начать чат». Открывается по нажатию на @упоминание
/// в сообщениях пространств и комментариях.
/// </summary>
public partial class UserProfilePage : ContentPage
{
    private readonly ApiClient _api = AppServices.Get<ApiClient>();
    private readonly string _username;
    private UserProfileDto? _profile;
    private readonly List<string> _avatars = new();
    private int _avatarIndex;

    public UserProfilePage(string username)
    {
        InitializeComponent();
        _username = username.Trim();
        Title = "Профиль";
        UsernameLabel.Text = "@" + _username;
        InitialLabel.Text = _username.Length == 0 ? "?" : _username[..1].ToUpperInvariant();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        StartChatButton.IsEnabled = false;

        try
        {
            var session = AppServices.Get<AppSession>();
            if (string.IsNullOrWhiteSpace(session.Token))
            {
                ErrorLabel.Text = Loc.T("uc_052", "Нет подключения к серверу — данные профиля недоступны.");
                ErrorLabel.IsVisible = true;
                StartChatButton.IsEnabled = true;
                return;
            }

            var profile = await _api.GetUserAsync(session.ServerUrl, session.Token, _username);
            ApplyProfile(profile);
            await LoadAvatarHistoryAsync(profile);
        }
        catch (Exception ex)
        {
            // Профиль не загрузился (нет сети и т.п.) — чат всё равно доступен.
            ErrorLabel.Text = string.Format(Loc.T("uc_028"), ex.Message);
            ErrorLabel.IsVisible = true;
            StatusLabel.Text = Loc.T("uc_050", "Неизвестно");
            StatusDot.IsVisible = false;
        }
        finally
        {
            StartChatButton.IsEnabled = true;
        }
    }

    private async Task LoadAvatarHistoryAsync(UserProfileDto profile)
    {
        _avatars.Clear();
        try
        {
            var session = AppServices.Get<AppSession>();
            var history = await _api.GetAvatarHistoryAsync(
                session.ServerUrl, session.Token, profile.Username);
            _avatars.AddRange(history);
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(profile.AvatarBase64) &&
            !_avatars.Contains(profile.AvatarBase64!, StringComparer.Ordinal))
        {
            _avatars.Insert(0, profile.AvatarBase64!);
        }

        _avatarIndex = 0;
        ShowAvatar(_avatarIndex);
    }

    private void ShowAvatar(int index)
    {
        var hasMany = _avatars.Count > 1;
        AvatarPrevButton.IsVisible = hasMany;
        AvatarNextButton.IsVisible = hasMany;
        AvatarCounterLabel.IsVisible = hasMany;
        if (!hasMany)
        {
            AvatarCounterLabel.Text = string.Empty;
            return;
        }

        _avatarIndex = (index + _avatars.Count) % _avatars.Count;
        AvatarCounterLabel.Text = $"{_avatarIndex + 1} / {_avatars.Count}";
        try
        {
            var bytes = Convert.FromBase64String(_avatars[_avatarIndex]);
            AvatarImage.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
        }
        catch { }
    }

    private void OnAvatarPrevClicked(object? sender, EventArgs e) => ShowAvatar(_avatarIndex - 1);

    private void OnAvatarNextClicked(object? sender, EventArgs e) => ShowAvatar(_avatarIndex + 1);

    private void ApplyProfile(UserProfileDto profile)
    {
        _profile = profile;

        var displayName = !string.IsNullOrWhiteSpace(profile.Nickname)
            ? profile.Nickname!
            : profile.Username;
        NicknameLabel.Text = displayName;
        UsernameLabel.Text = "@" + profile.Username;
        InitialLabel.Text = displayName[..1].ToUpperInvariant();

        if (!string.IsNullOrWhiteSpace(profile.StatusMessage))
        {
            StatusLabel.Text = profile.StatusMessage!;
            StatusDot.IsVisible = true;
            StatusDot.BackgroundColor = ParseColor(profile.OnlineStatusColor, "#3BA55D");
            if (profile.LastSeenUnixMs > 0)
            {
                StatusLabel.Text += $" · был в сети {FormatLastSeen(profile.LastSeenUnixMs)}";
            }
        }
        else
        {
            StatusLabel.Text = "Онлайн";
            StatusDot.IsVisible = true;
            StatusDot.BackgroundColor = ParseColor(profile.OnlineStatusColor, "#3BA55D");
        }

        if (!string.IsNullOrWhiteSpace(profile.StatusText))
        {
            StatusTextLabel.Text = profile.StatusText;
            StatusTextLabel.IsVisible = true;
        }

        if (!string.IsNullOrWhiteSpace(profile.CoverBase64))
        {
            try
            {
                var bytes = Convert.FromBase64String(profile.CoverBase64);
                CoverImage.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
                CoverImage.IsVisible = true;
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(profile.Bio))
        {
            BioSection.IsVisible = true;
            BioLabel.Text = profile.Bio!;
        }

        if (!string.IsNullOrWhiteSpace(profile.Fingerprint))
        {
            FingerprintCard.IsVisible = true;
            FingerprintLabel.Text = FormatFingerprint(profile.Fingerprint!);
        }

        if (!string.IsNullOrWhiteSpace(profile.AvatarBase64))
        {
            try
            {
                var bytes = Convert.FromBase64String(profile.AvatarBase64!);
                AvatarImage.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
            }
            catch (FormatException)
            {
                // Битый аватар — остаётся заглушка с буквой.
            }
        }

        _ = RenderHighlightsAsync(profile);
    }

    private async Task RenderHighlightsAsync(UserProfileDto profile)
    {
        HighlightsRow.Children.Clear();
        HighlightsRow.IsVisible = false;
        if (!string.Equals(profile.Username, AppServices.Get<AppSession>().Username,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var highlights = await AppServices.Get<StoryService>().GetHighlightsAsync();
            if (highlights.Count == 0) return;

            for (var i = 0; i < highlights.Count; i++)
            {
                var item = highlights[i];
                var content = new Border
                {
                    WidthRequest = 64,
                    HeightRequest = 64,
                    StrokeThickness = 2,
                    Stroke = (Color)Application.Current!.Resources["Accent"],
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 32 },
                    BackgroundColor = Color.FromArgb(item.BackgroundHex),
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                };
                if (!string.IsNullOrWhiteSpace(item.ImageBase64))
                {
                    try
                    {
                        var bytes = Convert.FromBase64String(item.ImageBase64);
                        content.Content = new Image
                        {
                            Source = ImageSource.FromStream(() => new MemoryStream(bytes)),
                            Aspect = Aspect.AspectFill
                        };
                    }
                    catch { }
                }
                content.Content ??= new Label
                {
                    Text = string.IsNullOrWhiteSpace(item.Text) ? "⭐" : item.Text[..1].ToUpperInvariant(),
                    FontSize = 20,
                    TextColor = Colors.White,
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalTextAlignment = TextAlignment.Center
                };

                var index = i;
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) =>
                    await Navigation.PushAsync(new StoryViewerPage(highlights, index));
                content.GestureRecognizers.Add(tap);
                HighlightsRow.Children.Add(content);
            }
            HighlightsRow.IsVisible = true;
        }
        catch { }
    }

    /// <summary>
    /// Начать чат: профиль подтвердили — открываем личный чат.
    /// </summary>
    private async void OnStartChatClicked(object sender, EventArgs e)
    {
        try
        {
            await Navigation.PushAsync(new ChatPage(_username));
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
    }

    private static Color ParseColor(string? hex, string fallback)
    {
        try
        {
            return Color.FromArgb(string.IsNullOrWhiteSpace(hex) ? fallback : hex!);
        }
        catch
        {
            return Color.FromArgb(fallback);
        }
    }

    /// <summary>Отпечаток в группы по 8 символов для удобной сверки.</summary>
    private static string FormatFingerprint(string fingerprint)
    {
        var clean = fingerprint.Replace(":", string.Empty).Replace(" ", string.Empty);
        return string.Join(" ",
            Enumerable.Range(0, (int)Math.Ceiling(clean.Length / 8.0))
                .Select(i => string.Concat(clean.Skip(i * 8).Take(8))));
    }

    private static string FormatLastSeen(long unixMs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(unixMs)
            .ToLocalTime()
            .ToString("dd.MM HH:mm");
}
