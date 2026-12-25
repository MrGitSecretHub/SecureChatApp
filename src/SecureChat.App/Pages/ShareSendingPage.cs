using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Модальное окно прогресса массовой отправки через «Поделиться».</summary>
public sealed class ShareSendingPage : ContentPage
{
    private readonly Label _statusLabel;
    private readonly Label _counterLabel;
    private readonly ProgressBar _progress;
    private readonly Button _cancelButton;

    public event Action? CancelRequested;

    public ShareSendingPage(int chatCount, int itemCount)
    {
        var chats = Math.Max(1, chatCount);
        _ = itemCount;
        BackgroundColor = Res("PageBackground", Colors.Black);
        Shell.SetNavBarIsVisible(this, false);

        var title = new Label
        {
            Text = Loc.T("share_sending_title", "Поделиться"),
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _statusLabel = new Label
        {
            Text = string.Format(Loc.T("share_sending_chats_fmt", "Чатов выбрано: {0}"), chats),
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2
        };
        _statusLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

        _progress = new ProgressBar
        {
            Progress = 0,
            HeightRequest = 6,
            ProgressColor = Res("Accent", Colors.CornflowerBlue)
        };

        _counterLabel = new Label
        {
            Text = Loc.T("upload_status_preparing", "Подготовка…"),
            FontSize = 11,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2
        };
        _counterLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _cancelButton = new Button
        {
            Text = Loc.T("common_cancel", "Отмена"),
            HorizontalOptions = LayoutOptions.Center,
            MinimumWidthRequest = 130
        };
        _cancelButton.SetDynamicResource(Button.BackgroundColorProperty, "SurfaceAlt");
        _cancelButton.SetDynamicResource(Button.TextColorProperty, "TextPrimary");
        _cancelButton.SetDynamicResource(Button.BorderColorProperty, "BorderColor");
        _cancelButton.BorderWidth = 1;
        _cancelButton.CornerRadius = 12;
        _cancelButton.Clicked += OnCancelClicked;

        var card = new Border
        {
            BackgroundColor = Res("Surface", Colors.DimGray),
            Stroke = Res("BorderColor", Colors.DimGray),
            StrokeThickness = 1,
            Padding = new Thickness(20),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            MaximumWidthRequest = 420,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(16) },
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children = { title, _statusLabel, _progress, _counterLabel, _cancelButton }
            }
        };

        Content = new Grid
        {
            Padding = new Thickness(20),
            Children = { card }
        };
    }

    public void Update(ShareSendProgress progress)
    {
        if (progress is null)
        {
            return;
        }

        _progress.Progress = progress.Overall;
        var index = Math.Clamp(progress.Completed + 1, 1, Math.Max(1, progress.Total));
        _statusLabel.Text = $"{Math.Round(progress.Overall * 100):0}%";
        _counterLabel.Text = string.Format(
            Loc.T("share_sending_status_fmt", "Отправка {0} из {1}: {2}"),
            index,
            Math.Max(1, progress.Total),
            progress.Label);
    }

    private void OnCancelClicked(object? sender, EventArgs e)
    {
        if (!_cancelButton.IsEnabled)
        {
            return;
        }

        _cancelButton.IsEnabled = false;
        _cancelButton.Text = Loc.T("share_cancelling", "Отмена…");
        CancelRequested?.Invoke();
    }

    protected override bool OnBackButtonPressed()
    {
        OnCancelClicked(this, EventArgs.Empty);
        return true;
    }

    private static Color Res(string key, Color fallback) =>
        (Color?)Application.Current?.Resources[key] ?? fallback;
}
