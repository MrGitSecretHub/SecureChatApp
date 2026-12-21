using System.Collections.ObjectModel;
using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;
using SecureChat.App.Views;

namespace SecureChat.App.Pages;

/// <summary>Закладки: сохранённые сообщения из всех чатов.</summary>
public sealed class BookmarksPage : ContentPage
{
    private sealed class Row
    {
        public required StoredMessageSearchResult Message { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Preview { get; init; } = string.Empty;
        public string Time { get; init; } = string.Empty;
    }

    private readonly ChatManager _chat = AppServices.Get<ChatManager>();
    private readonly ObservableCollection<Row> _rows = new();

    public BookmarksPage()
    {
        Title = Loc.T("bookmarks_title", "Закладки");
        BackgroundColor = Res("PageBackground", Colors.Black);

        var list = new CollectionView
        {
            ItemsSource = _rows,
            SelectionMode = SelectionMode.Single,
            Margin = new Thickness(0, 4, 0, 0),
            EmptyView = new VerticalStackLayout
            {
                Spacing = 10,
                Padding = new Thickness(24, 48, 24, 24),
                HorizontalOptions = LayoutOptions.Center,
                Children =
                {
                    new Image
                    {
                        Source = "icon_bookmark_light.png",
                        WidthRequest = 44,
                        HeightRequest = 44,
                        Opacity = 0.8,
                        HorizontalOptions = LayoutOptions.Center
                    }
                }
            }
        };
        list.SelectionChanged += OnSelected;
        list.ItemTemplate = new DataTemplate(() =>
        {
            var title = new Label
            {
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            title.SetBinding(Label.TextProperty, nameof(Row.Title));

            var preview = new Label
            {
                FontSize = 13,
                MaxLines = 2,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            preview.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
            preview.SetBinding(Label.TextProperty, nameof(Row.Preview));

            var time = new Label { FontSize = 11 };
            time.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            time.SetBinding(Label.TextProperty, nameof(Row.Time));

            var text = new VerticalStackLayout
            {
                Spacing = 3,
                Children = { title, preview, time }
            };
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new(GridLength.Star),
                    new(GridLength.Auto)
                },
                ColumnSpacing = 10
            };
            grid.Add(text, 0, 0);
            grid.Add(new Image
            {
                Source = "icon_chevron_right.png",
                WidthRequest = 16,
                HeightRequest = 16,
                Opacity = 0.7,
                VerticalOptions = LayoutOptions.Center
            }, 1, 0);

            var card = new Border
            {
                Style = (Style?)Application.Current?.Resources["Card"],
                Padding = new Thickness(12, 10),
                Margin = new Thickness(12, 4),
                Content = grid
            };
            return card;
        });

        Content = list;
    }

    private static Color Res(string key, Color fallback) =>
        (Color?)Application.Current?.Resources[key] ?? fallback;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var items = await _chat.GetBookmarkedMessagesAsync();
        BookmarkDiag.Log($"PAGE items={items.Count}");
        _rows.Clear();
        foreach (var item in items)
        {
            _rows.Add(new Row
            {
                Message = item,
                Title = item.Username,
                Preview = MessagePreview.Build(item.Text, 140),
                Time = DateTimeOffset.FromUnixTimeMilliseconds(item.SentAtUnixMs)
                    .ToLocalTime().ToString("dd.MM.yyyy HH:mm")
            });
        }
    }

    private async void OnSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not Row row) return;
        var list = (CollectionView)sender!;
        list.SelectedItem = null;
        var desktop = Navigation.NavigationStack.OfType<DesktopMainPage>().LastOrDefault();
        if (desktop is not null)
        {
            await Navigation.PopAsync();
            await desktop.OpenChatAsync(row.Message.Username);
        }
        else
        {
            await Navigation.PushAsync(new ChatPage(row.Message.Username));
        }
    }
}
