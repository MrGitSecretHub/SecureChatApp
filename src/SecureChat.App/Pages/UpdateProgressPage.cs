using System.Globalization;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Graphics;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Живой экран загрузки обновления: плавный прогресс, анимированное кольцо,
/// скорость, оставшееся время и этапы установки.
/// </summary>
public sealed class UpdateProgressPage : ContentPage
{
    private static readonly Color PageBackground = Color.FromArgb("#08101C");
    private static readonly Color CardBackground = Color.FromArgb("#101B2B");
    private static readonly Color CardStroke = Color.FromArgb("#22324A");
    private static readonly Color Accent = Color.FromArgb("#60A5FA");
    private static readonly Color AccentStrong = Color.FromArgb("#3B82F6");
    private static readonly Color Track = Color.FromArgb("#25364D");
    private static readonly Color TextPrimary = Color.FromArgb("#F8FAFC");
    private static readonly Color TextSecondary = Color.FromArgb("#C7D2E2");
    private static readonly Color TextMuted = Color.FromArgb("#8496AF");

    private readonly object _stateLock = new();
    private readonly List<(DateTime At, long Bytes)> _speedSamples = new();
    private readonly UpdateRingDrawable _ringDrawable = new();
    private readonly UpdateBarDrawable _barDrawable = new();

    private readonly GraphicsView _ringView;
    private readonly GraphicsView _barView;
    private readonly Label _percentLabel;
    private readonly Label _titleLabel;
    private readonly Label _stageLabel;
    private readonly Label _bytesLabel;
    private readonly Label _speedLabel;
    private readonly Label _etaLabel;
    private readonly Label _elapsedLabel;
    private readonly Label _brandLabel;

    private IDispatcherTimer? _timer;
    private DateTime _startedAt = DateTime.UtcNow;
    private double _phase;
    private double _targetProgress = -1;
    private double _displayedProgress;
    private bool _indeterminate = true;
    private string _stage = Loc.T("update_progress_preparing", "Подготовка обновления…");
    private long _received;
    private long _total;
    private double _speedBytesPerSecond;
    private string _lastStageApplied = string.Empty;

    public UpdateProgressPage()
    {
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = PageBackground;

        _brandLabel = new Label
        {
            Text = Loc.T("app_name", "SecureChat"),
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 2.2,
            TextColor = Accent,
            HorizontalTextAlignment = TextAlignment.Center
        };

        _ringDrawable.Phase = 0;
        _ringDrawable.Indeterminate = true;
        _ringView = new GraphicsView
        {
            Drawable = _ringDrawable,
            WidthRequest = 116,
            HeightRequest = 116,
            BackgroundColor = Colors.Transparent,
            HorizontalOptions = LayoutOptions.Center,
            InputTransparent = true
        };

        _percentLabel = new Label
        {
            Text = "…",
            FontSize = 22,
            FontAttributes = FontAttributes.Bold,
            TextColor = TextPrimary,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        };

        var ringGrid = new Grid
        {
            WidthRequest = 116,
            HeightRequest = 116,
            HorizontalOptions = LayoutOptions.Center,
            Children = { _ringView, _percentLabel }
        };

        _titleLabel = new Label
        {
            Text = Loc.T("update_title", "Обновление"),
            FontSize = 25,
            FontAttributes = FontAttributes.Bold,
            TextColor = TextPrimary,
            HorizontalTextAlignment = TextAlignment.Center
        };

        _stageLabel = new Label
        {
            Text = _stage,
            FontSize = 15,
            TextColor = TextSecondary,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2
        };

        _barDrawable.Phase = 0;
        _barDrawable.Indeterminate = true;
        _barView = new GraphicsView
        {
            Drawable = _barDrawable,
            HeightRequest = 22,
            WidthRequest = 300,
            HorizontalOptions = LayoutOptions.Fill,
            BackgroundColor = Colors.Transparent,
            InputTransparent = true
        };

        _bytesLabel = new Label
        {
            Text = string.Empty,
            FontSize = 12,
            TextColor = TextMuted,
            HorizontalTextAlignment = TextAlignment.Center,
            IsVisible = false
        };

        _speedLabel = new Label
        {
            Text = string.Empty,
            FontSize = 12,
            TextColor = TextSecondary,
            HorizontalTextAlignment = TextAlignment.Start,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };

        _etaLabel = new Label
        {
            Text = string.Empty,
            FontSize = 12,
            TextColor = TextSecondary,
            HorizontalTextAlignment = TextAlignment.End,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };

        var stats = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star), new(GridLength.Star)
            },
            ColumnSpacing = 12,
            Children = { _speedLabel, _etaLabel }
        };
        Grid.SetColumn(_etaLabel, 1);

        _elapsedLabel = new Label
        {
            Text = string.Empty,
            FontSize = 11,
            TextColor = TextMuted,
            HorizontalTextAlignment = TextAlignment.Center
        };

        var note = new Label
        {
            Text = Loc.T(
                "update_progress_note",
                "Не закрывайте приложение — установка начнётся автоматически."),
            FontSize = 11,
            TextColor = TextMuted,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap,
            MaxLines = 3,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var content = new VerticalStackLayout
        {
            Spacing = 10,
            HorizontalOptions = LayoutOptions.Fill,
            Children =
            {
                _brandLabel,
                ringGrid,
                _titleLabel,
                _stageLabel,
                _barView,
                _bytesLabel,
                stats,
                _elapsedLabel,
                note
            }
        };

        var card = new Border
        {
            BackgroundColor = CardBackground,
            Stroke = CardStroke,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle
            {
                CornerRadius = new CornerRadius(26)
            },
            Padding = new Thickness(24, 26, 24, 22),
            MaximumWidthRequest = 430,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = content
        };

        Content = new Grid
        {
            Padding = new Thickness(20),
            Children = { card }
        };

        ApplyTexts();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _startedAt = DateTime.UtcNow;
        lock (_stateLock)
        {
            _speedSamples.Clear();
        }

        if (_timer is null)
        {
            _timer = Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(33);
            _timer.Tick += OnAnimationTick;
        }
        _timer.Start();
        OnAnimationTick(this, EventArgs.Empty);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _timer?.Stop();
    }

    /// <summary>Обновляет цель прогресса и этап; анимация сама плавно догонит значение.</summary>
    public void Apply(string stage, double progress, long received, long total)
    {
        var now = DateTime.UtcNow;
        var stageChanged = false;
        lock (_stateLock)
        {
            if (!string.IsNullOrWhiteSpace(stage) &&
                !string.Equals(_stage, stage, StringComparison.Ordinal))
            {
                stageChanged = true;
                _lastStageApplied = _stage;
                _stage = stage;
            }

            var previousReceived = _received;
            _received = Math.Max(0, received);
            _total = Math.Max(0, total);
            if (_received == 0 || stageChanged || _received < previousReceived)
            {
                _speedSamples.Clear();
                _speedBytesPerSecond = 0;
            }
            if (_received > 0)
            {
                _speedSamples.Add((now, _received));
                while (_speedSamples.Count > 2 &&
                       (now - _speedSamples[0].At).TotalSeconds > 3.0)
                {
                    _speedSamples.RemoveAt(0);
                }
                if (_speedSamples.Count >= 2)
                {
                    var first = _speedSamples[0];
                    var last = _speedSamples[^1];
                    var seconds = (last.At - first.At).TotalSeconds;
                    if (seconds >= 0.18)
                    {
                        _speedBytesPerSecond = Math.Max(
                            0,
                            (last.Bytes - first.Bytes) / seconds);
                    }
                }
            }

            var hadProgress = _targetProgress >= 0;
            _indeterminate = progress < 0;
            _targetProgress = progress >= 0 ? Math.Clamp(progress, 0, 1) : 0;
            if (!_indeterminate && !hadProgress)
            {
                _displayedProgress = Math.Min(_targetProgress, 0.03);
            }
            else if (!_indeterminate && progress >= 0.999 && received == 0 && total == 0)
            {
                // Этапы установки/распаковки без байтов: сразу показываем 100%.
                _displayedProgress = 1;
            }
        }

        MainThread.BeginInvokeOnMainThread(ApplyTexts);
    }

    private void ApplyTexts()
    {
        string stage;
        long received;
        long total;
        bool indeterminate;
        double target;
        lock (_stateLock)
        {
            stage = _stage;
            received = _received;
            total = _total;
            indeterminate = _indeterminate;
            target = _targetProgress;
        }

        if (_stageLabel.Text != stage)
        {
            _stageLabel.Text = stage;
        }

        if (received > 0 || total > 0)
        {
            var bytesText = total > 0
                ? string.Format(
                    Loc.T("update_progress_bytes_fmt", "{0} из {1}"),
                    FormatBytes(received),
                    FormatBytes(total))
                : FormatBytes(received);
            _bytesLabel.Text = bytesText;
            _bytesLabel.IsVisible = true;
        }
        else
        {
            _bytesLabel.Text = string.Empty;
            _bytesLabel.IsVisible = false;
        }

        if (indeterminate)
        {
            _percentLabel.Text = "…";
        }
        else
        {
            var percent = (int)Math.Round(Math.Clamp(target, 0, 1) * 100);
            _percentLabel.Text = $"{percent}%";
            _barDrawable.Indeterminate = false;
            _ringDrawable.Indeterminate = false;
        }
        _titleLabel.Text = Loc.T("update_title", "Обновление");
        _brandLabel.Text = Loc.T("app_name", "SecureChat");
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        string stage;
        long received;
        long total;
        bool indeterminate;
        double target;
        double speed;
        lock (_stateLock)
        {
            stage = _stage;
            received = _received;
            total = _total;
            indeterminate = _indeterminate;
            target = _targetProgress;
            speed = _speedBytesPerSecond;
        }

        _phase += 0.033;
        if (_phase >= 1000) _phase -= 1000;

        if (indeterminate)
        {
            _displayedProgress = 0;
        }
        else
        {
            var delta = target - _displayedProgress;
            if (Math.Abs(delta) < 0.0008)
            {
                _displayedProgress = target;
            }
            else
            {
                _displayedProgress += delta * (delta > 0 ? 0.2 : 0.35);
            }
        }

        _ringDrawable.Phase = _phase;
        _ringDrawable.Progress = _displayedProgress;
        _ringDrawable.Indeterminate = indeterminate;
        _ringDrawable.Complete = !indeterminate && target >= 0.999;
        _ringView.Invalidate();

        _barDrawable.Phase = _phase;
        _barDrawable.Progress = _displayedProgress;
        _barDrawable.Indeterminate = indeterminate;
        _barView.Invalidate();

        if (indeterminate)
        {
            _percentLabel.Text = "…";
        }
        else
        {
            _percentLabel.Text =
                $"{(int)Math.Round(Math.Clamp(_displayedProgress, 0, 1) * 100)}%";
        }

        var now = DateTime.UtcNow;
        if (received > 0 && speed > 0.5)
        {
            _speedLabel.Text = string.Format(
                Loc.T("update_progress_speed_fmt", "Скорость: {0}"),
                FormatSpeed(speed));
            if (total > received)
            {
                var remaining = TimeSpan.FromSeconds((total - received) / speed);
                _etaLabel.Text = string.Format(
                    Loc.T("update_progress_eta_fmt", "Осталось: ~{0}"),
                    FormatDuration(remaining));
            }
            else
            {
                _etaLabel.Text = string.Empty;
            }
        }
        else
        {
            _speedLabel.Text = string.Empty;
            _etaLabel.Text = string.Empty;
        }

        _elapsedLabel.Text = string.Format(
            Loc.T("update_progress_elapsed_fmt", "Прошло: {0}"),
            FormatDuration(now - _startedAt));
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        var mb = bytesPerSecond / (1024.0 * 1024.0);
        if (mb >= 1.0)
        {
            return $"{mb.ToString("0.0", CultureInfo.CurrentCulture)} " +
                   Loc.T("update_progress_mb_s", "МБ/с");
        }
        var kb = bytesPerSecond / 1024.0;
        return $"{Math.Max(1, kb).ToString("0", CultureInfo.CurrentCulture)} " +
               Loc.T("update_progress_kb_s", "КБ/с");
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} {Loc.T("update_unit_b", "Б")}";
        }
        if (bytes < 1024 * 1024)
        {
            return $"{(bytes / 1024.0).ToString("0.0", CultureInfo.CurrentCulture)} " +
                   Loc.T("update_unit_kb", "КБ");
        }
        return $"{(bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.CurrentCulture)} " +
               Loc.T("update_unit_mb", "МБ");
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
        }
        return $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private sealed class UpdateRingDrawable : IDrawable
    {
        public double Progress { get; set; }
        public double Phase { get; set; }
        public bool Indeterminate { get; set; }
        public bool Complete { get; set; }

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            float side = MathF.Min(dirtyRect.Width, dirtyRect.Height);
            if (side <= 0) return;
            float cx = dirtyRect.Left + dirtyRect.Width / 2f;
            float cy = dirtyRect.Top + dirtyRect.Height / 2f;
            float radius = side / 2f - 10f;
            if (radius <= 0) return;

            canvas.SaveState();
            canvas.StrokeLineCap = LineCap.Round;
            canvas.StrokeSize = 7f;

            // Мягкое пульсирующее ядро.
            float pulse = 0.06f + 0.04f * (float)((Math.Sin(Phase * Math.PI * 2) + 1) / 2);
            canvas.FillColor = Accent.WithAlpha(pulse);
            canvas.FillCircle(cx, cy, radius - 8);

            // Трек.
            canvas.StrokeColor = Track;
            DrawArc(canvas, cx, cy, radius, 0, 359.5f);

            if (Indeterminate)
            {
                var start = (float)((Phase * 240) % 360) - 90;
                canvas.StrokeColor = Accent;
                DrawArc(canvas, cx, cy, radius, start, 105);
                canvas.StrokeColor = Accent.WithAlpha(0.45f);
                DrawArc(canvas, cx, cy, radius, start + 170, 58);
            }
            else
            {
                var swept = (float)(Math.Clamp(Progress, 0, 1) * 360);
                if (swept > 0.5f)
                {
                    canvas.StrokeColor = Complete ? AccentStrong : Accent;
                    DrawArc(canvas, cx, cy, radius, -90, Math.Min(swept, 359.5f));
                    var endRad = (-90f + swept) * MathF.PI / 180f;
                    var ex = cx + radius * MathF.Cos(endRad);
                    var ey = cy + radius * MathF.Sin(endRad);
                    canvas.FillColor = Accent.WithAlpha(0.3f);
                    canvas.FillCircle(ex, ey, 8);
                    canvas.FillColor = TextPrimary;
                    canvas.FillCircle(ex, ey, 3.5f);
                }
            }

            canvas.RestoreState();
        }

        private static void DrawArc(
            ICanvas canvas,
            float cx,
            float cy,
            float radius,
            float startDegrees,
            float sweepDegrees)
        {
            if (Math.Abs(sweepDegrees) < 0.01f) return;
            var steps = Math.Max(6, (int)Math.Ceiling(Math.Abs(sweepDegrees) / 6f));
            var path = new PathF();
            for (var i = 0; i <= steps; i++)
            {
                var angle = (startDegrees + sweepDegrees * i / steps) * MathF.PI / 180f;
                var x = cx + radius * MathF.Cos(angle);
                var y = cy + radius * MathF.Sin(angle);
                if (i == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }
            canvas.DrawPath(path);
        }
    }

    private sealed class UpdateBarDrawable : IDrawable
    {
        public double Progress { get; set; }
        public double Phase { get; set; }
        public bool Indeterminate { get; set; }

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            if (dirtyRect.Width <= 0) return;
            const float barHeight = 9f;
            float y = dirtyRect.Top + (dirtyRect.Height - barHeight) / 2f;
            float left = dirtyRect.Left;
            float width = dirtyRect.Width;
            const float radius = barHeight / 2f;

            canvas.SaveState();
            canvas.FillColor = Track;
            canvas.FillRoundedRectangle(left, y, width, barHeight, radius);

            if (Indeterminate)
            {
                var segment = MathF.Min(width * 0.3f, 96f);
                var t = (float)((Math.Sin(Phase * Math.PI * 1.55 - Math.PI / 2) + 1) / 2);
                var x = left + (width - segment) * t;
                canvas.FillColor = Accent;
                canvas.FillRoundedRectangle(x, y, segment, barHeight, radius);
                canvas.FillColor = Colors.White.WithAlpha(0.22f);
                var shine = segment * 0.38f;
                canvas.FillRoundedRectangle(
                    x + segment * 0.15f, y + 1.5f, shine, barHeight - 3f, radius * 0.5f);
            }
            else
            {
                var fillWidth = (float)(width * Math.Clamp(Progress, 0, 1));
                if (fillWidth > 1f)
                {
                    canvas.FillColor = Accent;
                    canvas.FillRoundedRectangle(
                        left, y, Math.Max(fillWidth, barHeight), barHeight, radius);

                    var highlight = MathF.Min(fillWidth * 0.55f, 70f);
                    if (highlight > 4f)
                    {
                        var travel = MathF.Max(0f, fillWidth - highlight);
                        var shineT = (float)((Phase * 0.85) % 1.0);
                        var hx = left + travel * shineT;
                        canvas.FillColor = Colors.White.WithAlpha(0.2f);
                        canvas.FillRoundedRectangle(
                            hx, y + 1.5f, highlight, barHeight - 3f, radius * 0.5f);
                    }
                }

                if (fillWidth > 2f)
                {
                    var endX = left + Math.Min(fillWidth, width);
                    canvas.FillColor = Accent.WithAlpha(0.28f);
                    canvas.FillCircle(endX, y + barHeight / 2f, 6f);
                    canvas.FillColor = TextPrimary;
                    canvas.FillCircle(endX, y + barHeight / 2f, 2.5f);
                }
            }
            canvas.RestoreState();
        }
    }
}
