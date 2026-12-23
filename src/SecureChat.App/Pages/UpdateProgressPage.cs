using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Модальный экран прогресса загрузки и установки обновления (в стиле Telegram).</summary>
public sealed class UpdateProgressPage : ContentPage
{
    private readonly Label _title;
    private readonly Label _stage;
    private readonly Label _detail;
    private readonly ProgressBar _progress;
    private readonly ActivityIndicator _spinner;

    public UpdateProgressPage()
    {
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = Color.FromArgb("#0F172A");

        var icon = new Label
        {
            Text = "⟳",
            FontSize = 42,
            TextColor = Color.FromArgb("#60A5FA"),
            HorizontalTextAlignment = TextAlignment.Center
        };
        _title = new Label
        {
            Text = Loc.T("update_title", "Обновление"),
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White,
            HorizontalTextAlignment = TextAlignment.Center
        };
        _stage = new Label
        {
            Text = Loc.T("update_downloading", "Загрузка обновления…"),
            FontSize = 15,
            TextColor = Color.FromArgb("#D7E3F4"),
            HorizontalTextAlignment = TextAlignment.Center
        };
        _progress = new ProgressBar
        {
            ProgressColor = Color.FromArgb("#60A5FA"),
            BackgroundColor = Color.FromArgb("#263449"),
            HeightRequest = 6,
            WidthRequest = 280,
            HorizontalOptions = LayoutOptions.Center
        };
        _detail = new Label
        {
            Text = string.Empty,
            FontSize = 12,
            TextColor = Color.FromArgb("#93A4BC"),
            HorizontalTextAlignment = TextAlignment.Center
        };
        _spinner = new ActivityIndicator
        {
            Color = Color.FromArgb("#60A5FA"),
            IsRunning = true,
            WidthRequest = 24,
            HeightRequest = 24,
            HorizontalOptions = LayoutOptions.Center
        };

        Content = new Grid
        {
            Padding = new Thickness(28),
            Children =
            {
                new VerticalStackLayout
                {
                    Spacing = 14,
                    VerticalOptions = LayoutOptions.Center,
                    HorizontalOptions = LayoutOptions.Center,
                    Children = { icon, _title, _stage, _progress, _detail, _spinner }
                }
            }
        };
    }

    public void Apply(string stage, double progress, long received, long total)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _stage.Text = stage;
            _progress.IsVisible = progress >= 0;
            _progress.Progress = progress >= 0 ? Math.Clamp(progress, 0, 1) : 0;
            _spinner.IsVisible = progress < 0;
            if (progress >= 0)
            {
                var pct = (int)Math.Round(Math.Clamp(progress, 0, 1) * 100);
                _title.Text = $"{Loc.T("update_title", "Обновление")} · {pct}%";
            }
            else
            {
                _title.Text = Loc.T("update_title", "Обновление");
            }
            _detail.Text = total > 0
                ? $"{FormatBytes(received)} / {FormatBytes(total)}"
                : received > 0 ? FormatBytes(received) : string.Empty;
            _detail.IsVisible = _detail.Text.Length > 0;
        });
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Б";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} КБ";
        return $"{bytes / (1024.0 * 1024.0):0.0} МБ";
    }
}
