using System.Diagnostics;
using Microsoft.Maui.Controls.Shapes;

namespace SecureChat.App.Services;

/// <summary>
/// Общий экран записи голосового сообщения: нижняя панель с таймером,
/// живой волной, паузой, свайпом для отмены и ограничением длительности.
/// </summary>
public sealed class VoiceRecorderUi
{
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(5);
    private const int BarCount = 24;

    public sealed record Result(bool Send, string? Path);

    public static async Task<Result?> ShowAsync(
        Microsoft.Maui.Controls.Page page,
        IAudioRecorder recorder)
    {
        var cts = new CancellationTokenSource();
        var recordingTask = recorder.RecordAsync(cts.Token);
        var elapsed = Stopwatch.StartNew();

        var timerLabel = new Label
        {
            Text = "0:00",
            FontSize = 34,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White,
            HorizontalOptions = LayoutOptions.Center
        };
        var statusLabel = new Label
        {
            Text = Loc.T("rs_053", "Идёт запись"),
            FontSize = 13,
            TextColor = Color.FromArgb("#B3FFFFFF"),
            HorizontalOptions = LayoutOptions.Center
        };
        var hintLabel = new Label
        {
            Text = Loc.T("voice_recording_hint", "Свайп влево — отмена"),
            FontSize = 11,
            TextColor = Color.FromArgb("#8C9BAA"),
            HorizontalOptions = LayoutOptions.Center
        };

        var bars = new List<BoxView>();
        var barLayout = new HorizontalStackLayout
        {
            Spacing = 3,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };
        for (var i = 0; i < BarCount; i++)
        {
            var bar = new BoxView
            {
                WidthRequest = 3,
                HeightRequest = 6,
                CornerRadius = 2,
                VerticalOptions = LayoutOptions.Center
            };
            bar.SetDynamicResource(BoxView.ColorProperty, "Accent");
            bars.Add(bar);
            barLayout.Children.Add(bar);
        }

        var dot = new BoxView
        {
            WidthRequest = 9,
            HeightRequest = 9,
            CornerRadius = 5,
            Color = Color.FromArgb("#F87171"),
            VerticalOptions = LayoutOptions.Center
        };

        var pauseButton = new Button
        {
            Text = Loc.T("voice_recording_pause", "Пауза"),
            BackgroundColor = Color.FromArgb("#2A3746"),
            TextColor = Colors.White,
            CornerRadius = 18,
            HeightRequest = 38,
            FontSize = 13,
            Padding = new Thickness(16, 0)
        };
        var cancelButton = new Button
        {
            Text = Loc.T("common_cancel", "Отмена"),
            BackgroundColor = Colors.Transparent,
            TextColor = Color.FromArgb("#B3FFFFFF"),
            CornerRadius = 18,
            HeightRequest = 38,
            FontSize = 13,
            Padding = new Thickness(16, 0)
        };
        var sendButton = new Button
        {
            Text = Loc.T("rs_114", "Отправить"),
            BackgroundColor = Color.FromArgb("#2563EB"),
            TextColor = Colors.White,
            CornerRadius = 18,
            HeightRequest = 38,
            FontSize = 13,
            Padding = new Thickness(16, 0)
        };

        var card = new Border
        {
            MaximumWidthRequest = 400,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(16, 0, 16, 28),
            Padding = new Thickness(20, 18),
            BackgroundColor = Color.FromArgb("#17212B"),
            Stroke = new SolidColorBrush(Color.FromArgb("#35485C")),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 24 },
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        HorizontalOptions = LayoutOptions.Center,
                        Children = { dot, statusLabel }
                    },
                    timerLabel,
                    barLayout,
                    hintLabel,
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        HorizontalOptions = LayoutOptions.Center,
                        Children = { cancelButton, pauseButton, sendButton }
                    }
                }
            }
        };

        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = false;
        var timer = page.Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(120);

        timer.Tick += (_, _) =>
        {
            if (finished)
            {
                return;
            }

            var span = elapsed.Elapsed;
            timerLabel.Text = span.TotalHours >= 1
                ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{(int)span.TotalMinutes}:{span.Seconds:00}";

            var seconds = span.TotalSeconds;
            for (var i = 0; i < bars.Count; i++)
            {
                var wave = (Math.Sin(seconds * 3.2 + i * 0.65) + 1) / 2.0;
                bars[i].HeightRequest = 6 + (int)(wave * 16);
            }

            if (span >= MaxDuration)
            {
                statusLabel.Text = Loc.T("voice_recording_limit", "Лимит 5 минут достигнут");
                _ = FinishAsync(send: true);
            }
        };

        async Task FinishAsync(bool send)
        {
            if (finished)
            {
                return;
            }

            finished = true;
            timer.Stop();
            try
            {
                await recorder.ResumeAsync();
            }
            catch
            {
                // Плеер/рекордер мог уже освободиться.
            }
            cts.Cancel();
            result.TrySetResult(send);
        }

        pauseButton.Clicked += async (_, _) =>
        {
            try
            {
                if (recorder.IsPaused)
                {
                    await recorder.ResumeAsync();
                    elapsed.Start();
                    pauseButton.Text = Loc.T("voice_recording_pause", "Пауза");
                    statusLabel.Text = Loc.T("rs_053", "Идёт запись");
                }
                else
                {
                    await recorder.PauseAsync();
                    elapsed.Stop();
                    pauseButton.Text = Loc.T("voice_recording_resume", "Продолжить");
                    statusLabel.Text = Loc.T("voice_recording_pause", "Пауза");
                }
            }
            catch
            {
                // Состояние кнопки оставляем прежним.
            }
        };
        cancelButton.Clicked += async (_, _) => await FinishAsync(false);
        sendButton.Clicked += async (_, _) => await FinishAsync(true);

        var pan = new PanGestureRecognizer();
        pan.PanUpdated += (_, args) =>
        {
            if (args.StatusType == GestureStatus.Running)
            {
                card.TranslationX = Math.Max(-150, Math.Min(0, args.TotalX));
            }
            else if (args.StatusType is GestureStatus.Completed or GestureStatus.Canceled)
            {
                var cancelled = args.TotalX < -110;
                card.TranslationX = 0;
                if (cancelled)
                {
                    _ = FinishAsync(false);
                }
            }
        };
        card.GestureRecognizers.Add(pan);

        var recordPage = new ContentPage
        {
            BackgroundColor = Color.FromArgb("#B3000000"),
            Content = new Grid { Children = { card } }
        };
        recordPage.Disappearing += (_, _) => _ = FinishAsync(false);

        timer.Start();
        await page.Navigation.PushModalAsync(recordPage);
        var send = await result.Task;
        timer.Stop();
        if (recordPage.Navigation.ModalStack.Contains(recordPage))
        {
            await page.Navigation.PopModalAsync();
        }

        string? path = null;
        try
        {
            path = await recordingTask;
        }
        catch
        {
            // Ошибка записи обрабатывается вызывающим кодом.
        }

        if (!send || string.IsNullOrEmpty(path))
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Временный файл удалить не удалось.
            }
            return null;
        }

        return new Result(send, path);
    }
}
