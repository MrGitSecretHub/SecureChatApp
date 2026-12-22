using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>Плавающая мини-панель воспроизведения голосовых между экранами.</summary>
public sealed class VoiceMiniPlayer : Grid
{
    private readonly VoicePlaybackService _service;
    private readonly Action<string>? _onNavigate;
    private readonly Label _title;
    private readonly Label _subtitle;
    private readonly Button _play;
    private readonly Button _next;
    private readonly ProgressBar _progress;

    public VoiceMiniPlayer(
        VoicePlaybackService service,
        Action<string>? onNavigate = null)
    {
        _service = service;
        _onNavigate = onNavigate;

        IsVisible = false;
        VerticalOptions = LayoutOptions.End;
        Margin = new Thickness(12, 0, 12, 12);
        InputTransparent = true;
        CascadeInputTransparent = false;

        _title = new Label
        {
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        _title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _subtitle = new Label
        {
            FontSize = 10,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        _subtitle.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var text = new VerticalStackLayout { Spacing = 1, Children = { _title, _subtitle } };
        _play = new Button
        {
            ImageSource = "icon_play_white.png",
            BackgroundColor = Color.FromArgb("#2563EB"),
            WidthRequest = 34,
            HeightRequest = 34,
            CornerRadius = 17,
            Padding = 8,
            MinimumWidthRequest = 0,
            MinimumHeightRequest = 0
        };
        _play.Clicked += (_, _) => _service.Toggle();

        _next = new Button
        {
            Text = "›",
            FontSize = 22,
            BackgroundColor = Colors.Transparent,
            WidthRequest = 30,
            HeightRequest = 34,
            Padding = 0,
            MinimumWidthRequest = 0,
            MinimumHeightRequest = 0
        };
        _next.SetDynamicResource(Button.TextColorProperty, "Accent");
        _next.Clicked += async (_, _) => await _service.NextAsync();

        var close = new Button
        {
            ImageSource = "icon_close_light.png",
            BackgroundColor = Colors.Transparent,
            WidthRequest = 30,
            HeightRequest = 34,
            Padding = 8,
            MinimumWidthRequest = 0,
            MinimumHeightRequest = 0
        };
        close.Clicked += (_, _) => _service.Stop();

        _progress = new ProgressBar
        {
            HeightRequest = 3,
            Progress = 0
        };
        _progress.SetDynamicResource(ProgressBar.ProgressColorProperty, "Accent");
        _progress.SetDynamicResource(ProgressBar.BackgroundColorProperty, "BorderColor");

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Star),
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Children =
            {
                new Image
                {
                    Source = "icon_mic_light.png",
                    WidthRequest = 18,
                    HeightRequest = 18,
                    VerticalOptions = LayoutOptions.Center
                },
                text,
                _play,
                _next,
                close
            }
        };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(_play, 2);
        Grid.SetColumn(_next, 3);
        Grid.SetColumn(close, 4);

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_service.State.ItemId))
            {
                _onNavigate?.Invoke(_service.State.ItemId!);
            }
        };
        body.GestureRecognizers.Add(tap);

        var card = new Border
        {
            Padding = new Thickness(12, 8),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 }
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "SurfaceElevated");
        card.SetDynamicResource(Border.StrokeProperty, "BorderColor");
        card.Content = new VerticalStackLayout
        {
            Spacing = 6,
            Children = { body, _progress }
        };

        Children.Add(card);
        _service.StateChanged += OnStateChanged;
        Update(_service.State);
    }

    private Grid? _host;

    /// <summary>Показывает мини-плеер поверх указанной корневой сетки.</summary>
    public void AttachTo(Grid host)
    {
        if (ReferenceEquals(_host, host))
        {
            return;
        }

        if (Parent is Grid oldParent)
        {
            oldParent.Children.Remove(this);
        }

        _host = host;
        if (!host.Children.Contains(this))
        {
            host.Children.Add(this);
        }
        Grid.SetRow(this, 0);
        Grid.SetColumn(this, 0);
        Grid.SetRowSpan(this, Math.Max(1, host.RowDefinitions.Count));
        Grid.SetColumnSpan(this, Math.Max(1, host.ColumnDefinitions.Count));
        ZIndex = 1000;
        Update(_service.State);
    }

    public void DetachFrom(Grid host)
    {
        if (ReferenceEquals(_host, host))
        {
            host.Children.Remove(this);
            _host = null;
        }
    }

    public void Detach() => _service.StateChanged -= OnStateChanged;

    private void OnStateChanged(object? sender, VoicePlaybackState state) =>
        MainThread.BeginInvokeOnMainThread(() => Update(state));

    private void Update(VoicePlaybackState state)
    {
        IsVisible = state.HasItem;
        _title.Text = state.Title ?? string.Empty;
        _subtitle.Text = state.Subtitle ?? string.Empty;
        _play.ImageSource = state.IsPlaying ? "icon_pause_white.png" : "icon_play_white.png";
        _next.IsVisible = state.HasNext;
        _progress.Progress = state.Progress;
    }
}
