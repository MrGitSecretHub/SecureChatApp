using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>
/// Мини-плеер аудио и голосовых сообщений в стиле Telegram: полоса с предыдущим/воспроизведением/
/// следующим треком, названием файла, временем, звуком, скоростью, повтором и закрытием.
/// Отображается поверх чата на всех основных экранах.
/// </summary>
public sealed class VoiceMiniPlayer : Grid
{
    private static readonly Color AccentOrange = Color.FromArgb("#F59E0B");
    private readonly VoicePlaybackService _service;
    private readonly Action<string>? _onNavigate;
    private readonly Label _title;
    private readonly Label _subtitle;
    private readonly Label _time;
    private readonly Button _play;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _volume;
    private readonly Button _speed;
    private readonly Button _loop;
    private readonly Slider _progress;
    private bool _updatingSeek;
    private bool _draggingSeek;
    private Grid? _host;
    private static readonly HashSet<Grid> FlowPrepared = new();
    private static readonly Dictionary<Grid, int> FlowRows = new();

    public VoiceMiniPlayer(
        VoicePlaybackService service,
        Action<string>? onNavigate = null)
    {
        _service = service;
        _onNavigate = onNavigate;

        IsVisible = false;
        VerticalOptions = LayoutOptions.Start;
        HorizontalOptions = LayoutOptions.Fill;
        Margin = new Thickness(10, 6, 10, 0);
        Padding = 0;
        InputTransparent = false;

        Button MakeIconButton(string glyph, double size, Color color, Action action)
        {
            var button = new Button
            {
                Text = glyph,
                FontSize = size,
                FontAttributes = FontAttributes.Bold,
                BackgroundColor = Colors.Transparent,
                TextColor = color,
                WidthRequest = 32,
                HeightRequest = 32,
                MinimumWidthRequest = 0,
                MinimumHeightRequest = 0,
                Padding = 0,
                CornerRadius = 16,
                VerticalOptions = LayoutOptions.Center
            };
            button.Clicked += (_, _) => action();
            return button;
        }

        _previous = MakeIconButton("⏮", 15, AccentOrange, () => _ = _service.PreviousAsync());
        _play = MakeIconButton("▶", 18, AccentOrange, _service.Toggle);
        _next = MakeIconButton("⏭", 15, Color.FromArgb("#94A3B8"), () => _ = _service.NextAsync());
        _volume = MakeIconButton("🔊", 15, AccentOrange, _service.ToggleMute);
        _speed = MakeIconButton("1x", 12, AccentOrange, _service.CycleSpeed);
        _loop = MakeIconButton("🔁", 14, Color.FromArgb("#94A3B8"), _service.ToggleLoop);
        var close = MakeIconButton("✕", 14, Color.FromArgb("#94A3B8"), _service.Stop);

        _title = new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            VerticalOptions = LayoutOptions.Center
        };
        _title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _subtitle = new Label
        {
            FontSize = 10,
            LineBreakMode = LineBreakMode.TailTruncation,
            IsVisible = false
        };
        _subtitle.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _time = new Label
        {
            Text = "00:00",
            FontSize = 11,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(4, 0)
        };
        _time.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _progress = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            HeightRequest = 28,
            MinimumHeightRequest = 0,
            Margin = new Thickness(8, -8, 8, -2)
        };
        SemanticProperties.SetDescription(_progress, "Позиция воспроизведения");
        _progress.SetDynamicResource(Slider.MinimumTrackColorProperty, "Accent");
        _progress.SetDynamicResource(Slider.MaximumTrackColorProperty, "BorderColor");
        _progress.SetDynamicResource(Slider.ThumbColorProperty, "Accent");
        _progress.DragStarted += (_, _) => _draggingSeek = true;
        _progress.DragCompleted += (_, _) =>
        {
            _draggingSeek = false;
            if (!_updatingSeek)
            {
                _service.SeekRatio(_progress.Value);
            }
        };
        _progress.ValueChanged += (_, e) =>
        {
            if (_updatingSeek || _draggingSeek)
            {
                return;
            }
            if (Math.Abs(e.NewValue - _service.State.Progress) > 0.004)
            {
                _service.SeekRatio(e.NewValue);
            }
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto),
                new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto),
                new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto),
                new(GridLength.Auto)
            },
            ColumnSpacing = 2,
            Padding = new Thickness(6, 3, 4, 3)
        };
        var col = 0;
        void Add(View view)
        {
            row.Children.Add(view);
            Grid.SetColumn(view, col++);
        }
        Add(_previous);
        Add(_play);
        Add(_next);
        var titles = new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(6, 0) };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        Add(titles);
        Add(_time);
        Add(_volume);
        Add(_speed);
        Add(_loop);
        Add(close);

        var card = new Border
        {
            Padding = 0,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Content = new VerticalStackLayout { Spacing = 2, Children = { row, _progress } }
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "SurfaceElevated");
        card.SetDynamicResource(Border.StrokeProperty, "BorderColor");

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_service.State.ItemId))
            {
                _onNavigate?.Invoke(_service.State.ItemId!);
            }
        };
        titles.GestureRecognizers.Add(tap);
        _title.GestureRecognizers.Add(tap);

        Children.Add(card);
        _service.StateChanged += OnStateChanged;
        Update(_service.State);
    }

    /// <summary>Закрепляет мини-плеер поверх переданного Grid.</summary>
    public void AttachTo(Grid host, int? flowRow = null)
    {
        if (ReferenceEquals(_host, host) && flowRow is null)
        {
            return;
        }
        if (ReferenceEquals(_host, host) && flowRow is not null &&
            FlowRows.TryGetValue(host, out var existingRow) && existingRow == flowRow.Value)
        {
            Update(_service.State);
            return;
        }

        if (Parent is Grid oldParent)
        {
            oldParent.Children.Remove(this);
        }

        _host = host;
        if (flowRow is int rowIndex)
        {
            if (!FlowPrepared.Contains(host))
            {
                FlowPrepared.Add(host);
                if (host.RowDefinitions.Count == 0)
                {
                    host.RowDefinitions.Add(new RowDefinition(GridLength.Star));
                }
                rowIndex = Math.Clamp(rowIndex, 0, host.RowDefinitions.Count);
                host.RowDefinitions.Insert(rowIndex, new RowDefinition(GridLength.Auto));
                FlowRows[host] = rowIndex;
                foreach (var child in host.Children.ToList())
                {
                    if (child is not BindableObject bindable) continue;
                    var childRow = Grid.GetRow(bindable);
                    var span = Math.Max(1, Grid.GetRowSpan(bindable));
                    if (childRow >= rowIndex)
                    {
                        Grid.SetRow(bindable, childRow + 1);
                    }
                    else if (childRow + span > rowIndex)
                    {
                        Grid.SetRowSpan(bindable, span + 1);
                    }
                }
            }
            rowIndex = FlowRows.TryGetValue(host, out var inserted) ? inserted : rowIndex;
            if (!host.Children.Contains(this))
            {
                host.Children.Add(this);
            }
            VerticalOptions = LayoutOptions.Fill;
            Margin = new Thickness(0, 4, 0, 0);
            Grid.SetRow(this, rowIndex);
            Grid.SetRowSpan(this, 1);
            Grid.SetColumn(this, 0);
            Grid.SetColumnSpan(this, Math.Max(1, host.ColumnDefinitions.Count));
        }
        else
        {
            if (!host.Children.Contains(this))
            {
                host.Children.Add(this);
            }
            Grid.SetRow(this, 0);
            Grid.SetColumn(this, 0);
            Grid.SetRowSpan(this, Math.Max(1, host.RowDefinitions.Count));
            Grid.SetColumnSpan(this, Math.Max(1, host.ColumnDefinitions.Count));
        }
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
        _subtitle.IsVisible = _subtitle.Text.Length > 0;
        _play.Text = state.IsPlaying ? "⏸" : "▶";
        _previous.Opacity = state.HasPrevious ? 1 : 0.4;
        _next.Opacity = state.HasNext ? 1 : 0.4;
        _next.TextColor = state.HasNext ? AccentOrange : Color.FromArgb("#64748B");
        _volume.Text = state.IsMuted ? "🔇" : "🔊";
        _speed.Text = state.SpeedLabel.ToUpperInvariant();
        _loop.TextColor = state.LoopEnabled ? AccentOrange : Color.FromArgb("#64748B");
        _updatingSeek = true;
        try
        {
            if (!_draggingSeek)
            {
                var progress = double.IsFinite(state.Progress)
                    ? Math.Clamp(state.Progress, 0, 1)
                    : 0;
                if (Math.Abs(_progress.Value - progress) > 0.0005)
                {
                    _progress.Value = progress;
                }
            }
        }
        finally
        {
            _updatingSeek = false;
        }
        var seconds = Math.Max(0, (int)state.PositionSeconds);
        _time.Text = $"{seconds / 60:00}:{seconds % 60:00}";
    }
}
