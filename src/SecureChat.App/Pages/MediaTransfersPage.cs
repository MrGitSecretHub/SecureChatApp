using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Глобальный менеджер активных загрузок вложений.</summary>
public sealed class MediaTransfersPage : ContentPage
{
    private readonly ChatManager _chat = AppServices.Get<ChatManager>();
    private readonly Label _empty;
    private bool _subscribed;

    public MediaTransfersPage()
    {
        Title = Loc.T("media_transfers_title", "Загрузки");
        BackgroundColor = Res("PageBackground", Colors.Black);

        _empty = new Label
        {
            Text = Loc.T("media_manager_empty", "Нет активных загрузок"),
            FontSize = 14,
            TextColor = Res("TextMuted", Colors.Gray),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            IsVisible = true
        };

        var list = new CollectionView
        {
            ItemsSource = _chat.ActiveTransfers,
            SelectionMode = SelectionMode.None,
            EmptyView = new VerticalStackLayout
            {
                Spacing = 10,
                Padding = new Thickness(24, 48, 24, 24),
                HorizontalOptions = LayoutOptions.Center,
                Children =
                {
                    new Image
                    {
                        Source = "icon_file_light.png",
                        WidthRequest = 42,
                        HeightRequest = 42,
                        Opacity = 0.8,
                        HorizontalOptions = LayoutOptions.Center
                    },
                    _empty
                }
            }
        };
        list.ItemTemplate = new DataTemplate(() =>
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new(GridLength.Star), new(GridLength.Auto)
                },
                RowDefinitions = new RowDefinitionCollection
                {
                    new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)
                },
                ColumnSpacing = 10,
                RowSpacing = 4
            };

            var name = new Label
            {
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            name.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            name.SetBinding(Label.TextProperty, nameof(MediaTransferVm.FileName));
            grid.Add(name, 0, 0);

            var percent = new Label
            {
                FontSize = 12,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center
            };
            percent.SetDynamicResource(Label.TextColorProperty, "Accent");
            percent.SetBinding(Label.TextProperty, nameof(MediaTransferVm.ProgressText));
            grid.Add(percent, 1, 0);

            var progress = new ProgressBar
            {
                HeightRequest = 5,
                ProgressColor = Res("Accent", Colors.CornflowerBlue)
            };
            progress.SetBinding(ProgressBar.ProgressProperty, nameof(MediaTransferVm.Progress));
            grid.Add(progress, 0, 1);
            Grid.SetColumnSpan(progress, 2);

            var user = new Label { FontSize = 11 };
            user.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            user.SetBinding(Label.TextProperty, nameof(MediaTransferVm.Username));
            grid.Add(user, 0, 2);

            var cancel = new Button
            {
                Text = Loc.T("common_cancel", "Отмена"),
                FontSize = 12,
                HeightRequest = 32,
                MinimumHeightRequest = 32,
                Padding = new Thickness(12, 0),
                VerticalOptions = LayoutOptions.Center
            };
            cancel.SetDynamicResource(Button.BackgroundColorProperty, "SurfaceAlt");
            cancel.SetDynamicResource(Button.TextColorProperty, "TextPrimary");
            cancel.SetDynamicResource(Button.BorderColorProperty, "BorderColor");
            cancel.BorderWidth = 1;
            cancel.CornerRadius = 12;
            cancel.SetBinding(Button.CommandParameterProperty, nameof(MediaTransferVm.MessageId));
            cancel.Clicked += (sender, _) =>
            {
                if (sender is Button { CommandParameter: string id })
                {
                    _chat.CancelMediaDownload(id);
                }
            };
            grid.Add(cancel, 1, 2);
            var divider = new BoxView { HeightRequest = 1, Color = Res("BorderColor", Colors.DimGray) };
            grid.Add(divider, 0, 3);
            Grid.SetColumnSpan(divider, 2);

            return new Border
            {
                Style = (Style?)Application.Current?.Resources["Card"],
                Padding = new Thickness(12, 10),
                Margin = new Thickness(12, 4),
                Content = grid
            };
        });

        Content = list;
    }

    private static Color Res(string key, Color fallback) =>
        (Color?)Application.Current?.Resources[key] ?? fallback;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_subscribed)
        {
            _subscribed = true;
            _chat.TransfersChanged += OnTransfersChanged;
        }
        UpdateEmpty();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_subscribed)
        {
            _subscribed = false;
            _chat.TransfersChanged -= OnTransfersChanged;
        }
    }

    private void OnTransfersChanged() =>
        MainThread.BeginInvokeOnMainThread(UpdateEmpty);

    private void UpdateEmpty() => _empty.IsVisible = _chat.ActiveTransfers.Count == 0;
}
