using System.Collections.ObjectModel;
using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Избранное: отдельный вид сохранённых сообщений из всех чатов.</summary>
public sealed class BookmarksPage : ContentPage
{
    private sealed class Row
    {
        public required StoredMessageSearchResult Message { get; init; }
        public string Username { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public ImageSource? Avatar { get; init; }
        public string Preview { get; init; } = string.Empty;
        public string Time { get; init; } = string.Empty;
        public string Category { get; init; } = "other";
    }

    private readonly ChatManager _chat = AppServices.Get<ChatManager>();
    private readonly List<Row> _allRows = new();
    private readonly ObservableCollection<Row> _rows = new();
    private readonly List<Button> _filterButtons = new();
    private string _filter = "all";
    private string _query = string.Empty;

    private readonly Label _countLabel;
    private readonly HorizontalStackLayout _filterBar;
    private readonly CollectionView _list;

    public BookmarksPage()
    {
        Title = Loc.T("vs_favorites", "Избранное");
        BackgroundColor = Res("PageBackground", Colors.Black);
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star),
                new(GridLength.Auto)
            },
            Padding = new Thickness(16, 12, 10, 8),
            BackgroundColor = Res("SurfaceAlt", Color.FromArgb("#202B38"))
        };
        var headerText = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        headerText.Add(new Label
        {
            Text = Loc.T("vs_favorites", "Избранное"),
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            TextColor = Res("TextPrimary", Colors.White)
        });
        _countLabel = new Label
        {
            FontSize = 12,
            TextColor = Res("TextMuted", Color.FromArgb("#8C9BAA"))
        };
        headerText.Add(_countLabel);
        header.Add(headerText, 0, 0);
        var close = new Button
        {
            ImageSource = "icon_close_light.png",
            Style = (Style?)Application.Current?.Resources["IconButton"],
            Padding = 8,
            WidthRequest = 36,
            HeightRequest = 36
        };
        close.Clicked += async (_, _) => await Navigation.PopAsync();
        header.Add(close, 1, 0);

        // Отдельная карточка «Мои заметки»
        var notesCard = new Border
        {
            Margin = new Thickness(12, 10, 12, 2),
            Padding = new Thickness(14, 12),
            BackgroundColor = Res("SurfaceAlt", Color.FromArgb("#202B38")),
            StrokeThickness = 0
        };
        notesCard.StrokeShape = new RoundRectangle { CornerRadius = 12 };
        var notesGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Star),
                new(GridLength.Auto)
            },
            ColumnSpacing = 12
        };
        var notesIcon = new Border
        {
            WidthRequest = 40,
            HeightRequest = 40,
            BackgroundColor = Res("AccentSoft", Color.FromArgb("#2563EB24")),
            StrokeThickness = 0,
            Content = new Image
            {
                Source = "icon_bookmark_light.png",
                WidthRequest = 20,
                HeightRequest = 20,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            }
        };
        notesIcon.StrokeShape = new RoundRectangle { CornerRadius = 12 };
        notesGrid.Add(notesIcon, 0, 0);
        notesGrid.Add(new Label
        {
            Text = Loc.T("my_notes", "Мои заметки"),
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            TextColor = Res("TextPrimary", Colors.White),
            VerticalOptions = LayoutOptions.Center
        }, 1, 0);
        notesGrid.Add(new Image
        {
            Source = "icon_chevron_right.png",
            WidthRequest = 16,
            HeightRequest = 16,
            Opacity = 0.6,
            VerticalOptions = LayoutOptions.Center
        }, 2, 0);
        notesCard.Content = notesGrid;
        var notesTap = new TapGestureRecognizer();
        notesTap.Tapped += async (_, _) =>
        {
            if (Navigation.NavigationStack.OfType<DesktopMainPage>().LastOrDefault() is { } desktop)
            {
                await Navigation.PopAsync();
                await desktop.OpenChatAsync(ChatManager.SelfChatUsername);
            }
            else
            {
                await Navigation.PushAsync(new ChatPage(ChatManager.SelfChatUsername));
            }
        };
        notesCard.GestureRecognizers.Add(notesTap);

        var searchBar = new SearchBar
        {
            Placeholder = Loc.T("common_search", "Поиск"),
            FontSize = 12,
            Margin = new Thickness(12, 6, 12, 0)
        };
        searchBar.TextChanged += (_, e) =>
        {
            _query = (e.NewTextValue ?? string.Empty).Trim();
            ApplyFilter();
        };

        _filterBar = new HorizontalStackLayout
        {
            Spacing = 6,
            Padding = new Thickness(12, 8, 12, 4)
        };
        AddFilter("all", Loc.T("chats_all", "Все"));
        AddFilter("photo", Loc.T("media_type_photos", "Фото"));
        AddFilter("video", Loc.T("media_type_videos", "Видео"));
        AddFilter("file", Loc.T("media_type_files", "Файлы"));
        AddFilter("audio", Loc.T("media_type_voice", "Голосовые"));
        AddFilter("link", Loc.T("browser_copy_link", "Ссылки"));

        _list = new CollectionView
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
                    },
                    new Label
                    {
                        Text = Loc.T("bookmarks_empty", "Нет сохранённых сообщений."),
                        FontSize = 13,
                        TextColor = Res("TextMuted", Color.FromArgb("#8C9BAA")),
                        HorizontalTextAlignment = TextAlignment.Center
                    }
                }
            }
        };
        _list.SelectionChanged += OnSelected;
        _list.ItemTemplate = new DataTemplate(() => BuildRowCard());

        Content = new VerticalStackLayout
        {
            Spacing = 0,
            Children = { header, notesCard, searchBar, _filterBar, _list }
        };
    }

    private void AddFilter(string key, string label)
    {
        var button = new Button
        {
            ClassId = key,
            Text = label,
            FontSize = 11,
            Padding = new Thickness(10, 0),
            HeightRequest = 28,
            CornerRadius = 14,
            MinimumWidthRequest = 0,
            MinimumHeightRequest = 0
        };
        button.Clicked += OnFilterClicked;
        _filterButtons.Add(button);
        _filterBar.Children.Add(button);
    }

    private static Color Res(string key, Color fallback) =>
        (Color?)Application.Current?.Resources[key] ?? fallback;

    private View BuildRowCard()
    {
        var avatarBorder = new Border
        {
            WidthRequest = 42,
            HeightRequest = 42,
            Padding = 0,
            BackgroundColor = Res("Surface", Color.FromArgb("#17212B")),
            StrokeThickness = 0,
            VerticalOptions = LayoutOptions.Center
        };
        avatarBorder.StrokeShape = new Ellipse();
        var avatarImage = new Image { Aspect = Aspect.AspectFill };
        avatarImage.SetBinding(Image.SourceProperty, nameof(Row.Avatar));
        avatarBorder.Content = avatarImage;

        var title = new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        title.SetBinding(Label.TextProperty, nameof(Row.DisplayName));

        var preview = new Label
        {
            FontSize = 12,
            MaxLines = 2,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        preview.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        preview.SetBinding(Label.TextProperty, nameof(Row.Preview));

        var time = new Label { FontSize = 10 };
        time.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        time.SetBinding(Label.TextProperty, nameof(Row.Time));

        var text = new VerticalStackLayout
        {
            Spacing = 2,
            Children = { title, preview, time }
        };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Star),
                new(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        grid.Add(avatarBorder, 0, 0);
        grid.Add(text, 1, 0);
        var remove = new Button
        {
            ImageSource = "icon_close_light.png",
            WidthRequest = 28,
            HeightRequest = 28,
            Padding = 7,
            BackgroundColor = Colors.Transparent,
            CornerRadius = 14,
            VerticalOptions = LayoutOptions.Center
        };
        remove.SetBinding(Button.CommandParameterProperty, ".");
        remove.Clicked += OnRemoveBookmarkClicked;
        grid.Add(remove, 2, 0);

        return new Border
        {
            Style = (Style?)Application.Current?.Resources["Card"],
            Padding = new Thickness(12, 10),
            Margin = new Thickness(12, 4),
            Content = grid
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var items = await _chat.GetBookmarkedMessagesAsync();
        BookmarkDiag.Log($"PAGE items={items.Count}");
        var conversations = await _chat.GetConversationsAsync();
        var byName = conversations.ToDictionary(
            item => item.Username,
            item => item,
            StringComparer.OrdinalIgnoreCase);

        _allRows.Clear();
        foreach (var item in items)
        {
            byName.TryGetValue(item.Username, out var conversation);
            _allRows.Add(new Row
            {
                Message = item,
                Username = item.Username,
                DisplayName = conversation?.DisplayName ?? item.Username,
                Avatar = AvatarSource(conversation?.AvatarBase64),
                Preview = MessagePreview.Build(item.Text, 140),
                Time = DateTimeOffset.FromUnixTimeMilliseconds(item.SentAtUnixMs)
                    .ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
                Category = CategoryOf(item)
            });
        }

        _countLabel.Text = string.Format(
            Loc.T("bookmarks_count", "{0} сохранённых сообщений"),
            _allRows.Count);
        UpdateFilterLabels();
        ApplyFilter();
    }

    private static string CategoryOf(StoredMessageSearchResult item)
    {
        if (string.Equals(item.Kind, MessageKinds.Image, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Kind, MessageKinds.Sticker, StringComparison.OrdinalIgnoreCase))
            return "photo";
        if (string.Equals(item.Kind, MessageKinds.VideoCircle, StringComparison.OrdinalIgnoreCase))
            return "video";
        if (string.Equals(item.Kind, MessageKinds.Voice, StringComparison.OrdinalIgnoreCase))
            return "audio";
        if (item.Text.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
            item.Text.Contains("http://", StringComparison.OrdinalIgnoreCase))
            return "link";
        if (string.Equals(item.Kind, MessageKinds.File, StringComparison.OrdinalIgnoreCase))
            return "file";
        return "other";
    }

    private static ImageSource? AvatarSource(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            return SafeImageSource.FromBytes(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private void UpdateFilterLabels()
    {
        foreach (var button in _filterButtons)
        {
            var key = button.ClassId ?? "all";
            var count = key == "all"
                ? _allRows.Count
                : _allRows.Count(row => row.Category == key);
            button.Text = $"{button.Text?.Split(" · ")[0]} · {count}";
            var active = key == _filter;
            if (active)
            {
                button.SetDynamicResource(Button.BackgroundColorProperty, "AccentSoft");
                button.SetDynamicResource(Button.TextColorProperty, "Accent");
                button.FontAttributes = FontAttributes.Bold;
            }
            else
            {
                button.BackgroundColor = Colors.Transparent;
                button.SetDynamicResource(Button.TextColorProperty, "TextMuted");
                button.FontAttributes = FontAttributes.None;
            }
        }
    }

    private void OnFilterClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { ClassId: { Length: > 0 } key })
        {
            return;
        }

        _filter = key;
        UpdateFilterLabels();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        _rows.Clear();
        foreach (var row in _allRows.Where(item =>
                     (_filter == "all" || item.Category == _filter) &&
                     (string.IsNullOrWhiteSpace(_query) ||
                      item.Preview.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
                      item.DisplayName.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
                      item.Username.Contains(_query, StringComparison.OrdinalIgnoreCase))))
        {
            _rows.Add(row);
        }
    }

    private async void OnRemoveBookmarkClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: Row row })
        {
            return;
        }

        var store = AppServices.Get<LocalStore>();
        if (await store.ToggleBookmarkAsync(row.Username, row.Message.MessageId) == false)
        {
            _allRows.Remove(row);
            _rows.Remove(row);
            _countLabel.Text = string.Format(
                Loc.T("bookmarks_count", "{0} сохранённых сообщений"),
                _allRows.Count);
            UpdateFilterLabels();
            ApplyFilter();
        }
    }

    private async void OnSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not Row row)
        {
            return;
        }

        _list.SelectedItem = null;
        var desktop = Navigation.NavigationStack.OfType<DesktopMainPage>().LastOrDefault();
        if (desktop is not null)
        {
            await Navigation.PopAsync();
            await desktop.OpenChatAsync(row.Username, row.Message.MessageId);
        }
        else
        {
            await Navigation.PushAsync(new ChatPage(row.Message.Username, row.Message.MessageId));
        }
    }
}
