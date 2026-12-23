using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Активные устройства (сессии) аккаунта и отзыв чужих сессий.</summary>
public sealed class SessionsPage : ContentPage
{
    private readonly SessionManagementService _sessions = AppServices.Get<SessionManagementService>();
    private readonly VerticalStackLayout _list = new() { Spacing = 10 };
    private readonly Label _status = new() { FontSize = 13, LineBreakMode = LineBreakMode.WordWrap };
    private readonly ActivityIndicator _busy = new() { IsRunning = false, IsVisible = false };
    private readonly Button _revokeOthers;
    private readonly Button _pairButton;
    private bool _refreshing;

    public SessionsPage()
    {
        Title = Loc.T("sessions_title", "Устройства и сеансы");

        _revokeOthers = MakeButton(
            Loc.T("sessions_revoke_others", "Завершить все другие сеансы"),
            "DangerButton");
        _revokeOthers.Clicked += OnRevokeOthersClicked;
        _revokeOthers.IsVisible = false;
        _pairButton = MakeButton(
            Loc.T("sessions_pair_new", "Привязать новое устройство"),
            "SecondaryButton");
        _pairButton.Clicked += OnPairClicked;

        var resources = Application.Current!.Resources;
        var cardStyle = resources["Card"] as Style;
        var header = new Border
        {
            Style = cardStyle,
            Content = new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("sessions_intro",
                            "Здесь перечислены устройства, на которых выполнен вход. Новое устройство можно подключить по QR-коду без ввода пароля."),
                        FontSize = 13,
                        LineBreakMode = LineBreakMode.WordWrap
                    },
                    _pairButton
                }
            }
        };

        _status.TextColor = resources["Danger"] as Color ?? Colors.IndianRed;
        _status.IsVisible = false;

        var root = new VerticalStackLayout
        {
            Padding = new Thickness(16, 14, 16, 28),
            Spacing = 12,
            MaximumWidthRequest = 760,
            HorizontalOptions = LayoutOptions.Center,
            Children =
            {
                header,
                _busy,
                _status,
                _list,
                _revokeOthers
            }
        };
        Content = new ScrollView { Content = root };
    }

    private static Button MakeButton(string text, string styleKey)
    {
        var button = new Button { Text = text };
        if (Application.Current?.Resources.TryGetValue(styleKey, out var style) == true &&
            style is Style s)
        {
            button.Style = s;
        }
        return button;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }
        _refreshing = true;
        _busy.IsRunning = true;
        _busy.IsVisible = true;
        _status.IsVisible = false;
        try
        {
            var result = await _sessions.GetSessionsAsync();
            Render(result);
        }
        catch (ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            ShowError(Loc.T("sessions_unauthorized",
                "Сессия недействительна. Выйдите из аккаунта и войдите заново."));
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _refreshing = false;
            _busy.IsRunning = false;
            _busy.IsVisible = false;
        }
    }

    private void Render(SessionListResponse result)
    {
        _list.Children.Clear();
        var resources = Application.Current!.Resources;
        var cardStyle = resources["Card"] as Style;
        var accent = resources["Accent"] as Color ?? Colors.DodgerBlue;
        var muted = resources["TextMuted"] as Color ?? Colors.Gray;
        var danger = resources["Danger"] as Color ?? Colors.IndianRed;

        var active = result.Sessions
            .Where(session => !string.IsNullOrWhiteSpace(session.Id))
            .OrderByDescending(session => session.IsCurrent)
            .ThenByDescending(session => session.LastSeenAtUnixMs)
            .ToList();

        if (active.Count == 0)
        {
            _list.Children.Add(new Label
            {
                Text = Loc.T("sessions_empty",
                    "Активных сеансов пока нет. Если вы вошли до обновления приложения, выйдите и войдите снова — устройство появится в списке."),
                FontSize = 13,
                TextColor = muted,
                LineBreakMode = LineBreakMode.WordWrap
            });
        }

        foreach (var session in active)
        {
            var title = string.IsNullOrWhiteSpace(session.DeviceName)
                ? Loc.T("sessions_unknown_device", "Неизвестное устройство")
                : session.DeviceName;
            var details = string.Join(" • ", new[]
            {
                string.IsNullOrWhiteSpace(session.Platform) ? null : session.Platform,
                string.IsNullOrWhiteSpace(session.AppVersion)
                    ? null
                    : "v" + session.AppVersion.TrimStart('v', 'V'),
                FormatLastSeen(session.LastSeenAtUnixMs)
            }.Where(part => !string.IsNullOrWhiteSpace(part)));

            var row = new VerticalStackLayout { Spacing = 4 };
            row.Children.Add(new HorizontalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    new Label
                    {
                        Text = title,
                        FontSize = 15,
                        FontAttributes = FontAttributes.Bold,
                        LineBreakMode = LineBreakMode.TailTruncation,
                        VerticalOptions = LayoutOptions.Center
                    },
                    new Label
                    {
                        Text = session.IsCurrent
                            ? Loc.T("sessions_current_badge", "Это устройство")
                            : string.Empty,
                        FontSize = 11,
                        TextColor = accent,
                        IsVisible = session.IsCurrent,
                        VerticalOptions = LayoutOptions.Center
                    }
                }
            });
            row.Children.Add(new Label
            {
                Text = details,
                FontSize = 12,
                TextColor = muted,
                LineBreakMode = LineBreakMode.WordWrap
            });

            if (!session.IsCurrent)
            {
                var revoke = new Button
                {
                    Text = Loc.T("sessions_revoke", "Завершить сеанс"),
                    TextColor = danger,
                    BackgroundColor = Colors.Transparent,
                    HorizontalOptions = LayoutOptions.Start,
                    Padding = new Thickness(0, 4),
                    MinimumHeightRequest = 34,
                    FontSize = 13
                };
                var id = session.Id;
                revoke.Clicked += async (_, _) => await RevokeOneAsync(id, title);
                row.Children.Add(revoke);
            }

            _list.Children.Add(new Border { Style = cardStyle, Content = row });
        }

        _revokeOthers.IsVisible = active.Any(session => !session.IsCurrent);
    }

    private static string FormatLastSeen(long unixMs)
    {
        if (unixMs <= 0)
        {
            return Loc.T("sessions_last_seen_unknown", "активность неизвестна");
        }
        var local = DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime();
        var delta = DateTimeOffset.UtcNow - local.ToUniversalTime();
        if (delta.TotalMinutes < 1)
        {
            return Loc.T("sessions_last_seen_now", "в сети только что");
        }
        if (delta.TotalHours < 1)
        {
            return string.Format(Loc.T("sessions_last_seen_min", "был(а) {0} мин назад"),
                Math.Max(1, (int)delta.TotalMinutes));
        }
        if (delta.TotalDays < 1)
        {
            return string.Format(Loc.T("sessions_last_seen_hour", "был(а) {0} ч назад"),
                Math.Max(1, (int)delta.TotalHours));
        }
        return string.Format(Loc.T("sessions_last_seen_at", "последняя активность {0}"),
            local.ToString("g"));
    }

    private async Task RevokeOneAsync(string sessionId, string title)
    {
        var confirmed = await DisplayAlert(
            Loc.T("sessions_revoke_title", "Завершить сеанс"),
            string.Format(Loc.T("sessions_revoke_confirm",
                "Завершить сеанс на устройстве «{0}»? Потребуется повторный вход."), title),
            Loc.T("sessions_revoke", "Завершить сеанс"),
            Loc.T("common_cancel", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _sessions.RevokeSessionAsync(sessionId);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private async void OnRevokeOthersClicked(object? sender, EventArgs e)
    {
        var confirmed = await DisplayAlert(
            Loc.T("sessions_revoke_others", "Завершить все другие сеансы"),
            Loc.T("sessions_revoke_others_confirm",
                "Завершить все сеансы, кроме текущего? На других устройствах потребуется повторный вход."),
            Loc.T("sessions_revoke_others", "Завершить все другие сеансы"),
            Loc.T("common_cancel", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        _busy.IsRunning = true;
        _busy.IsVisible = true;
        try
        {
            await _sessions.RevokeOtherSessionsAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _busy.IsRunning = false;
            _busy.IsVisible = false;
        }
    }

    private async void OnPairClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new PairDeviceScanPage());
    }

    private void ShowError(string message)
    {
        _status.Text = message;
        _status.IsVisible = true;
    }
}
