using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>
/// Глобальный баннер процессов: «Соединение…» и «Обновление…» с прогресс-баром.
/// Вставляется поверх корневого Grid основных страниц.
/// </summary>
public sealed class ProcessStatusView : ContentView
{
    private readonly Label _title;
    private readonly Label _detail;
    private readonly ProgressBar _progress;
    private readonly ActivityIndicator _spinner;
    private UpdateService? _updates;
    private ChatManager? _chat;
    private AppSession? _session;
    private bool _attached;

    public ProcessStatusView()
    {
        IsVisible = false;
        InputTransparent = true;
        HorizontalOptions = LayoutOptions.End;
        VerticalOptions = LayoutOptions.Start;
        MaximumWidthRequest = 340;
        Margin = new Thickness(12, DeviceInfo.Platform == DevicePlatform.WinUI ? 64 : 56, 12, 0);
        ZIndex = 500;

        _spinner = new ActivityIndicator
        {
            Color = Colors.White,
            WidthRequest = 20,
            HeightRequest = 20,
            IsRunning = true,
            VerticalOptions = LayoutOptions.Center
        };
        _title = new Label
        {
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White,
            VerticalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        _detail = new Label
        {
            FontSize = 12,
            TextColor = Color.FromArgb("#D7E3F4"),
            IsVisible = false,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        _progress = new ProgressBar
        {
            ProgressColor = Color.FromArgb("#93C5FD"),
            BackgroundColor = Color.FromArgb("#334155"),
            HeightRequest = 4,
            IsVisible = false
        };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 10
        };
        header.Add(_spinner, 0, 0);
        header.Add(_title, 1, 0);

        var layout = new VerticalStackLayout { Spacing = 6 };
        layout.Add(header);
        layout.Add(_detail);
        layout.Add(_progress);

        Content = new Border
        {
            BackgroundColor = Color.FromArgb("#E61E3A5F"),
            Stroke = Color.FromArgb("#334155"),
            StrokeThickness = 1,
            Padding = new Thickness(14, 10),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Content = layout
        };

        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        if (_attached) return;
        try
        {
            _updates = AppServices.Get<UpdateService>();
            _chat = AppServices.Get<ChatManager>();
            _session = AppServices.Get<AppSession>();
            _updates.ProgressChanged += OnStateChanged;
            _updates.StateChanged += OnStateChanged;
            _chat.ConnectionStateChanged += OnConnectionChanged;
            _chat.ReconnectStarted += OnStateChanged;
            _attached = true;
            Refresh();
        }
        catch
        {
            // Сервисы ещё не готовы.
        }
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        try { if (_updates is not null) { _updates.ProgressChanged -= OnStateChanged; _updates.StateChanged -= OnStateChanged; } } catch { }
        try { if (_chat is not null) { _chat.ConnectionStateChanged -= OnConnectionChanged; _chat.ReconnectStarted -= OnStateChanged; } } catch { }
    }

    private void OnConnectionChanged(bool _) => MainThread.BeginInvokeOnMainThread(Refresh);

    private void OnStateChanged() => MainThread.BeginInvokeOnMainThread(Refresh);

    private void Refresh()
    {
        try
        {
            if (_updates is null || _chat is null || _session is null || !_session.IsAuthenticated)
            {
                IsVisible = false;
                return;
            }

            if (_updates.IsBusy)
            {
                var pct = _updates.Progress >= 0
                    ? $" · {(int)Math.Round(Math.Clamp(_updates.Progress, 0, 1) * 100)}%"
                    : string.Empty;
                _title.Text = (_updates.BusyStage.Length > 0
                    ? _updates.BusyStage
                    : Loc.T("update_downloading", "Загрузка обновления…")) + pct;
                _detail.Text = _updates.BytesTotal > 0
                    ? $"{FormatBytes(_updates.BytesReceived)} / {FormatBytes(_updates.BytesTotal)}"
                    : string.Empty;
                _detail.IsVisible = _detail.Text.Length > 0;
                _progress.IsVisible = _updates.Progress >= 0;
                _progress.Progress = _updates.Progress >= 0 ? Math.Clamp(_updates.Progress, 0, 1) : 0;
                _spinner.IsVisible = _updates.Progress < 0;
                IsVisible = true;
                return;
            }

            if (!_chat.IsOnline)
            {
                _title.Text = Loc.T("chat_status_connecting", "Соединение…");
                _detail.Text = string.Empty;
                _detail.IsVisible = false;
                _progress.IsVisible = false;
                _spinner.IsVisible = true;
                IsVisible = true;
                return;
            }

            IsVisible = false;
        }
        catch
        {
            IsVisible = false;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Б";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} КБ";
        return $"{bytes / (1024.0 * 1024.0):0.0} МБ";
    }
}
