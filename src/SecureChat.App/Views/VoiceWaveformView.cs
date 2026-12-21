using System.Security.Cryptography;
using System.Text;

namespace SecureChat.App.Views;

/// <summary>Параметры перемотки голосового сообщения.</summary>
public sealed class VoiceSeekEventArgs : EventArgs
{
    public VoiceSeekEventArgs(double ratio) => Ratio = ratio;

    /// <summary>Позиция в долях от 0 до 1.</summary>
    public double Ratio { get; }
}

/// <summary>
/// Волновая дорожка голосового сообщения: проигранные полоски выделяются,
/// по дорожке можно нажать или провести пальцем/мышью для перемотки.
/// </summary>
public sealed class VoiceWaveformView : ContentView
{
    private const int BarCount = 36;

    public static readonly BindableProperty SeedProperty = BindableProperty.Create(
        nameof(Seed),
        typeof(string),
        typeof(VoiceWaveformView),
        string.Empty,
        propertyChanged: OnSeedChanged);

    public static readonly BindableProperty ProgressProperty = BindableProperty.Create(
        nameof(Progress),
        typeof(double),
        typeof(VoiceWaveformView),
        0d,
        propertyChanged: OnProgressChanged);

    private readonly HorizontalStackLayout _bars = new()
    {
        Spacing = 2,
        VerticalOptions = LayoutOptions.Center
    };
    private readonly List<BoxView> _barViews = new();
    private int _playedBars = -1;
    private double _panStartRatio;

    public VoiceWaveformView()
    {
        Padding = new Thickness(2, 3);
        MinimumHeightRequest = 30;
        HeightRequest = 30;
        Content = _bars;

        var tap = new TapGestureRecognizer();
        tap.Tapped += OnTapped;
        GestureRecognizers.Add(tap);

        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPanUpdated;
        GestureRecognizers.Add(pan);

        RebuildBars();
    }

    public string Seed
    {
        get => (string)GetValue(SeedProperty);
        set => SetValue(SeedProperty, value);
    }

    /// <summary>Прогресс воспроизведения в процентах (0–100).</summary>
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public event EventHandler<VoiceSeekEventArgs>? SeekRequested;

    private static void OnSeedChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is VoiceWaveformView view && !Equals(oldValue, newValue))
        {
            view.RebuildBars();
        }
    }

    private static void OnProgressChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is VoiceWaveformView view)
        {
            view.ApplyProgress(force: false);
        }
    }

    private void RebuildBars()
    {
        _bars.Children.Clear();
        _barViews.Clear();
        _playedBars = -1;

        var bytes = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(Seed) ? "voice" : Seed);
        var hash = SHA256.HashData(bytes);
        for (var i = 0; i < BarCount; i++)
        {
            var first = hash[i % hash.Length];
            var second = hash[(i * 7 + 3) % hash.Length];
            var height = 6 + (first % 14) + (second % 5);
            var bar = new BoxView
            {
                WidthRequest = 3,
                HeightRequest = height,
                CornerRadius = 2,
                VerticalOptions = LayoutOptions.Center
            };
            _barViews.Add(bar);
            _bars.Children.Add(bar);
        }

        ApplyProgress(force: true);
    }

    private void ApplyProgress(bool force)
    {
        if (_barViews.Count == 0)
        {
            return;
        }

        var ratio = Math.Clamp(Progress, 0, 100) / 100.0;
        var played = (int)Math.Round(ratio * _barViews.Count);
        if (!force && played == _playedBars)
        {
            return;
        }

        _playedBars = played;
        for (var i = 0; i < _barViews.Count; i++)
        {
            var isPlayed = i < played;
            _barViews[i].SetDynamicResource(
                BoxView.ColorProperty,
                isPlayed ? "Accent" : "TextDisabled");
            _barViews[i].Opacity = isPlayed ? 1 : 0.7;
        }
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        var point = e.GetPosition(this);
        if (point is null || Width <= 0)
        {
            return;
        }

        RaiseSeek(point.Value.X / Width);
    }

    private void OnPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _panStartRatio = Math.Clamp(Progress, 0, 100) / 100.0;
                break;
            case GestureStatus.Running:
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                if (Width > 0)
                {
                    RaiseSeek(_panStartRatio + e.TotalX / Width);
                }
                break;
        }
    }

    private void RaiseSeek(double ratio)
    {
        SeekRequested?.Invoke(
            this,
            new VoiceSeekEventArgs(Math.Clamp(double.IsFinite(ratio) ? ratio : 0, 0, 1)));
    }
}
