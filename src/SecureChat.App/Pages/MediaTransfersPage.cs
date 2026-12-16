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
        BackgroundColor = (Color?)Application.Current?.Resources["PageBackground"] ?? Colors.Transparent;

        _empty = new Label
        {
            Text = Loc.T("media_manager_empty", "Нет активных загрузок"),
            FontSize = 14,
            TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            IsVisible = true
        };

        var list = new CollectionView
        {
            ItemsSource = _chat.ActiveTransfers,
            SelectionMode = SelectionMode.None,
            EmptyView = _empty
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
                    new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)
                },
                ColumnSpacing = 10,
                RowSpacing = 4,
                Padding = new Thickness(14, 10)
            };

            var name = new Label
            {
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation,
                TextColor = (Color?)Application.Current?.Resources["TextPrimary"] ?? Colors.White
            };
            name.SetBinding(Label.TextProperty, nameof(MediaTransferVm.FileName));
            grid.Add(name, 0, 0);

            var percent = new Label
            {
                FontSize = 12,
                TextColor = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue,
                VerticalOptions = LayoutOptions.Center
            };
            percent.SetBinding(Label.TextProperty, nameof(MediaTransferVm.ProgressText));
            grid.Add(percent, 1, 0);

            var progress = new ProgressBar
            {
                HeightRequest = 5,
                ProgressColor = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue
            };
            progress.SetBinding(ProgressBar.ProgressProperty, nameof(MediaTransferVm.Progress));
            Grid.SetRow(progress, 1);
            Grid.SetColumnSpan(progress, 2);
            grid.Add(progress);

            var user = new Label
            {
                FontSize = 11,
                TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray
            };
            user.SetBinding(Label.TextProperty, nameof(MediaTransferVm.Username));
            Grid.SetRow(user, 2);
            grid.Add(user);

            var cancel = new Button
            {
                Text = Loc.T("common_cancel", "Отмена"),
                FontSize = 12,
                VerticalOptions = LayoutOptions.Center
            };
            cancel.SetBinding(Button.CommandParameterProperty, nameof(MediaTransferVm.MessageId));
            cancel.Clicked += (sender, _) =>
            {
                if (sender is Button { CommandParameter: string id })
                {
                    _chat.CancelMediaDownload(id);
                }
            };
            Grid.SetRow(cancel, 2);
            Grid.SetColumn(cancel, 1);
            grid.Add(cancel);
            return grid;
        });

        Content = new Grid
        {
            Padding = 12,
            Children = { list }
        };
    }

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
