using System.Collections.Specialized;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Глобальные передачи: очередь исходящих загрузок и активные скачивания.</summary>
public sealed class MediaTransfersPage : ContentPage
{
    private readonly ChatManager _chat = AppServices.Get<ChatManager>();
    private readonly MediaUploadQueueService _uploads = AppServices.Get<MediaUploadQueueService>();
    private readonly Label _empty;
    private readonly Label _uploadsTitle;
    private readonly VerticalStackLayout _uploadsList;
    private readonly Label _downloadsTitle;
    private readonly VerticalStackLayout _downloadsList;
    private bool _subscribed;

    public MediaTransfersPage()
    {
        Title = Loc.T("media_transfers_title", "Передачи");
        BackgroundColor = Res("PageBackground", Colors.Black);

        _empty = new Label
        {
            Text = Loc.T("media_manager_empty", "Нет активных передач"),
            FontSize = 14,
            TextColor = Res("TextMuted", Colors.Gray),
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(16, 40, 16, 16),
            IsVisible = true
        };

        _uploadsTitle = new Label
        {
            Text = Loc.T("upload_queue_title", "Очередь загрузок"),
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            TextColor = Res("TextPrimary", Colors.White),
            Margin = new Thickness(4, 6, 4, 0)
        };

        _uploadsList = new VerticalStackLayout { Spacing = 4 };
        BindableLayout.SetItemTemplate(_uploadsList, new DataTemplate(BuildUploadTemplate));

        _downloadsTitle = new Label
        {
            Text = Loc.T("media_downloads_title", "Загрузки файлов"),
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            TextColor = Res("TextPrimary", Colors.White),
            Margin = new Thickness(4, 10, 4, 0)
        };

        _downloadsList = new VerticalStackLayout { Spacing = 4 };
        BindableLayout.SetItemTemplate(_downloadsList, new DataTemplate(BuildDownloadTemplate));

        var root = new VerticalStackLayout
        {
            Padding = new Thickness(12, 8, 12, 24),
            Spacing = 4,
            Children =
            {
                _empty,
                _uploadsTitle,
                _uploadsList,
                _downloadsTitle,
                _downloadsList
            }
        };

        Content = new ScrollView { Content = root };
        BindableLayout.SetItemsSource(_uploadsList, _uploads.Items);
        BindableLayout.SetItemsSource(_downloadsList, _chat.ActiveTransfers);
    }

    private View BuildUploadTemplate()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)
            },
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Auto), new(GridLength.Auto)
            },
            ColumnSpacing = 8,
            RowSpacing = 4,
            Padding = new Thickness(10, 8)
        };

        var icon = new Image
        {
            Source = "icon_file_light.png",
            WidthRequest = 24,
            HeightRequest = 24,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center
        };
        icon.SetBinding(Image.SourceProperty, nameof(MediaUploadItem.KindIconSource));
        grid.Add(icon, 0, 0);

        var text = new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center };
        var name = new Label
        {
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };
        name.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        name.SetBinding(Label.TextProperty, nameof(MediaUploadItem.FileName));
        text.Children.Add(name);

        var user = new Label
        {
            FontSize = 11,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };
        user.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        user.SetBinding(Label.TextProperty, new Binding(nameof(MediaUploadItem.Username), stringFormat: "@{0}"));
        text.Children.Add(user);

        var status = new Label { FontSize = 11, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
        status.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        status.SetBinding(Label.TextProperty, nameof(MediaUploadItem.Status));
        text.Children.Add(status);

        var quality = new Label { FontSize = 10, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
        quality.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        quality.SetBinding(Label.TextProperty, nameof(MediaUploadItem.QualityText));
        text.Children.Add(quality);
        grid.Add(text, 1, 0);

        var actions = new HorizontalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        var pause = CreateIconButton("icon_pause_light.png", nameof(MediaUploadItem.PauseButtonIcon));
        pause.SetBinding(IsVisibleProperty, nameof(MediaUploadItem.ShowPauseButton));
        pause.SetBinding(Button.CommandParameterProperty, nameof(MediaUploadItem.Id));
        pause.Clicked += OnToggleUploadPauseClicked;
        actions.Children.Add(pause);

        var retry = CreateIconButton("icon_reload_light.png", staticIcon: true);
        retry.SetBinding(IsVisibleProperty, nameof(MediaUploadItem.CanRetry));
        retry.SetBinding(Button.CommandParameterProperty, nameof(MediaUploadItem.Id));
        retry.Clicked += OnRetryUploadClicked;
        actions.Children.Add(retry);

        var cancel = CreateIconButton("icon_close_light.png", staticIcon: true);
        cancel.SetBinding(Button.CommandParameterProperty, nameof(MediaUploadItem.Id));
        cancel.Clicked += OnCancelUploadClicked;
        actions.Children.Add(cancel);
        grid.Add(actions, 2, 0);

        var progress = new ProgressBar { HeightRequest = 5, VerticalOptions = LayoutOptions.Center };
        progress.SetDynamicResource(ProgressBar.ProgressColorProperty, "Accent");
        progress.SetBinding(ProgressBar.ProgressProperty, new Binding(
            nameof(MediaUploadItem.Progress),
            converter: new SecureChat.App.Views.PercentToDoubleConverter()));
        grid.Add(progress, 0, 1);
        Grid.SetColumnSpan(progress, 2);

        var percent = new Label
        {
            FontSize = 10,
            HorizontalTextAlignment = TextAlignment.End,
            VerticalOptions = LayoutOptions.Center
        };
        percent.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        percent.SetBinding(Label.TextProperty, nameof(MediaUploadItem.ProgressPercentText));
        grid.Add(percent, 2, 1);

        return CreateCard(grid);
    }

    private View BuildDownloadTemplate()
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
            Padding = new Thickness(10, 8)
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

        var progress = new ProgressBar { HeightRequest = 5 };
        progress.SetDynamicResource(ProgressBar.ProgressColorProperty, "Accent");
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
            VerticalOptions = LayoutOptions.Center,
            CornerRadius = 12,
            BorderWidth = 1
        };
        cancel.SetDynamicResource(Button.BackgroundColorProperty, "SurfaceAlt");
        cancel.SetDynamicResource(Button.TextColorProperty, "TextPrimary");
        cancel.SetDynamicResource(Button.BorderColorProperty, "BorderColor");
        cancel.SetBinding(Button.CommandParameterProperty, nameof(MediaTransferVm.MessageId));
        cancel.Clicked += (sender, _) =>
        {
            if (sender is Button { CommandParameter: string id })
            {
                _chat.CancelMediaDownload(id);
            }
        };
        grid.Add(cancel, 1, 2);

        return CreateCard(grid);
    }

    private Border CreateCard(View content) => new()
    {
        Style = (Style?)Application.Current?.Resources["Card"],
        Padding = 0,
        Margin = new Thickness(0, 2),
        Content = content
    };

    private Button CreateIconButton(string fallbackIcon, string? iconBinding = null, bool staticIcon = false)
    {
        var button = new Button
        {
            WidthRequest = 30,
            HeightRequest = 30,
            MinimumWidthRequest = 30,
            MinimumHeightRequest = 30,
            Padding = new Thickness(6),
            CornerRadius = 15,
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0
        };
        if (staticIcon)
        {
            button.ImageSource = fallbackIcon;
        }
        else if (iconBinding is not null)
        {
            button.SetBinding(Button.ImageSourceProperty, iconBinding);
        }
        return button;
    }

    private void OnToggleUploadPauseClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: string id })
        {
            _uploads.TogglePauseItem(id);
        }
    }

    private void OnRetryUploadClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: string id })
        {
            _uploads.RetryItem(id);
        }
    }

    private void OnCancelUploadClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: string id })
        {
            _uploads.CancelItem(id);
        }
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
            _uploads.Changed += OnTransfersChanged;
            _uploads.Items.CollectionChanged += OnUploadItemsChanged;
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
            _uploads.Changed -= OnTransfersChanged;
            _uploads.Items.CollectionChanged -= OnUploadItemsChanged;
        }
    }

    private void OnUploadItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(UpdateEmpty);

    private void OnTransfersChanged() =>
        MainThread.BeginInvokeOnMainThread(UpdateEmpty);

    private void UpdateEmpty()
    {
        var hasUploads = _uploads.Items.Count > 0;
        var hasDownloads = _chat.ActiveTransfers.Count > 0;
        _uploadsTitle.IsVisible = hasUploads;
        _uploadsList.IsVisible = hasUploads;
        _downloadsTitle.IsVisible = hasDownloads;
        _downloadsList.IsVisible = hasDownloads;
        _empty.IsVisible = !hasUploads && !hasDownloads;
    }
}
