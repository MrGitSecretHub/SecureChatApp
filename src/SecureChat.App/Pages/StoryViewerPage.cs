using System.Text.RegularExpressions;
using SecureChat.App.Services;
using SecureChat.App.Views;

namespace SecureChat.App.Pages;

/// <summary>Полноэкранный просмотр историй: фон, медиа, сегменты, ответ.</summary>
public sealed class StoryViewerPage : ContentPage
{
    private readonly StoryService _stories = AppServices.Get<StoryService>();
    private readonly List<StoryItem> _items;
    private readonly Grid _backdrop = new();
    private readonly BoxView _backdropTop = new() { Color = Color.FromArgb("#121826") };
    private readonly BoxView _backdropBottom = new() { Color = Color.FromArgb("#0B1220") };
    private readonly Image _avatar = new() { Aspect = Aspect.AspectFill, WidthRequest = 34, HeightRequest = 34, IsVisible = false };
    private readonly Image _image = new() { Aspect = Aspect.AspectFill, IsVisible = false };
    private readonly GifWebView _video = new()
    {
        MediaKind = "Video",
        SurfaceHex = "#000000",
        IsVisible = false
    };
    private readonly Button _highlight = MakeGhostIcon("icon_star_light.png");
    private readonly Grid _segments = new() { ColumnSpacing = 4, HeightRequest = 4, Margin = new Thickness(12, 10, 12, 0) };
    private readonly Label _name = new() { TextColor = Colors.White, FontAttributes = FontAttributes.Bold, FontSize = 15 };
    private readonly Label _time = new() { TextColor = Color.FromArgb("#CCFFFFFF"), FontSize = 11 };
    private readonly Label _captionLabel = new()
    {
        TextColor = Colors.White,
        HorizontalTextAlignment = TextAlignment.Center,
        VerticalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.WordWrap
    };
    private readonly Border _captionBox = new()
    {
        StrokeThickness = 0,
        Padding = new Thickness(20, 14),
        MaximumWidthRequest = 560,
        HorizontalOptions = LayoutOptions.Center,
        VerticalOptions = LayoutOptions.Center,
        BackgroundColor = Color.FromArgb("#CC0B1220"),
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 }
    };
    private readonly Button _views = MakeGhostWithText("icon_eye_light.png", "0");
    private readonly Button _openLink = MakeGhostIcon("icon_link_light.png");
    private readonly Button _pause = MakeGhostIcon("icon_pause_light.png");
    private readonly Button _save = MakeGhostIcon("icon_save_light.png");
    private readonly Button _delete = MakeGhostWithText("icon_trash_light.png", Loc.T("stories_delete", "Удалить историю"));
    private readonly Button _reply = MakeGhostWithText("icon_reply_light.png", Loc.T("stories_reply", "Ответить"));
    private readonly Entry _replyEntry = new()
    {
        Placeholder = Loc.T("stories_reply_hint", "Reply to story…"),
        TextColor = Colors.White,
        PlaceholderColor = Color.FromArgb("#AAFFFFFF"),
        BackgroundColor = Color.FromArgb("#33FFFFFF"),
        IsVisible = false
    };
    private readonly HorizontalStackLayout _reactions = new()
    {
        Spacing = 6,
        HorizontalOptions = LayoutOptions.Center,
        IsVisible = false
    };
    private readonly Label _interactions = new()
    {
        TextColor = Colors.White,
        FontSize = 12,
        LineBreakMode = LineBreakMode.WordWrap,
        HorizontalTextAlignment = TextAlignment.Center
    };
    private readonly VerticalStackLayout _stickerPanel = new()
    {
        Spacing = 6,
        HorizontalOptions = LayoutOptions.Center,
        IsVisible = false
    };
    private readonly Border _interactionsBox = new()
    {
        StrokeThickness = 0,
        Padding = new Thickness(14, 8),
        MaximumWidthRequest = 520,
        HorizontalOptions = LayoutOptions.Center,
        BackgroundColor = Color.FromArgb("#AA0B1220"),
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
        IsVisible = false
    };
    private const int StoryDurationMs = 5000;

    private CancellationTokenSource? _cts;
    private bool _paused;
    private int _index;
    private int _storyVersion;

    private static FormattedString BuildCaption(string text, double fontSize, Color color)
    {
        var formatted = new FormattedString();
        var accent = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue;
        var mentions = new Regex(@"@[A-Za-z0-9_]{3,32}");
        var last = 0;
        foreach (Match match in mentions.Matches(text))
        {
            if (match.Index > last)
            {
                formatted.Spans.Add(new Span
                {
                    Text = text[last..match.Index],
                    TextColor = color,
                    FontSize = fontSize
                });
            }
            formatted.Spans.Add(new Span
            {
                Text = match.Value,
                TextColor = accent,
                FontSize = fontSize,
                FontAttributes = FontAttributes.Bold
            });
            last = match.Index + match.Length;
        }
        if (last < text.Length)
        {
            formatted.Spans.Add(new Span
            {
                Text = text[last..],
                TextColor = color,
                FontSize = fontSize
            });
        }
        return formatted;
    }

    private static Button MakeAction(string text) => new()
    {
        Text = text,
        TextColor = Colors.White,
        BackgroundColor = Color.FromArgb("#44000000"),
        FontSize = 11,
        HeightRequest = 30,
        Padding = new Thickness(10, 0)
    };

    private static Button MakeGhostIcon(string iconSource) => new()
    {
        ImageSource = iconSource,
        BackgroundColor = Color.FromArgb("#44000000"),
        WidthRequest = 34,
        HeightRequest = 34,
        Padding = 8,
        MinimumWidthRequest = 34,
        MinimumHeightRequest = 34,
        CornerRadius = 17
    };

    private static Button MakeGhostWithText(string iconSource, string text) => new()
    {
        Text = text,
        ImageSource = iconSource,
        ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 5),
        TextColor = Color.FromArgb("#E6FFFFFF"),
        BackgroundColor = Color.FromArgb("#44000000"),
        FontSize = 11,
        HeightRequest = 34,
        Padding = new Thickness(11, 0),
        MinimumHeightRequest = 34,
        CornerRadius = 17
    };

    private static Button MakeIconAction(string iconSource) => new()
    {
        ImageSource = iconSource,
        BackgroundColor = Color.FromArgb("#66000000"),
        WidthRequest = 34,
        HeightRequest = 34,
        Padding = 8,
        MinimumWidthRequest = 34,
        MinimumHeightRequest = 34,
        CornerRadius = 17
    };

    public StoryViewerPage(StoryItem story) : this(new List<StoryItem> { story }, 0) { }

    public StoryViewerPage(IReadOnlyList<StoryItem> items, int startIndex)
    {
        _items = items.ToList();
        _index = Math.Clamp(startIndex, 0, _items.Count - 1);
        _delete.IsVisible = false;
        _reply.IsVisible = false;
        _captionBox.Content = _captionLabel;
        _interactionsBox.Content = _interactions;
        BackgroundColor = Colors.Black;
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);

        var close = new Button
        {
            ImageSource = "icon_close_light.png",
            BackgroundColor = Color.FromArgb("#33000000"),
            WidthRequest = 36,
            HeightRequest = 36,
            Padding = 8,
            MinimumWidthRequest = 36,
            MinimumHeightRequest = 36,
            CornerRadius = 18
        };
        close.Clicked += async (_, _) => await Navigation.PopAsync();

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            Padding = new Thickness(12, 0, 8, 0)
        };
        var headerLeft = new HorizontalStackLayout
        {
            Spacing = 8,
            VerticalOptions = LayoutOptions.Center,
            Children = { _avatar, _name, _time }
        };
        var headerRight = new HorizontalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center,
            Children = { _views, _delete, close }
        };
        Grid.SetRow(headerLeft, 0); Grid.SetColumn(headerLeft, 0); header.Children.Add(headerLeft);
        Grid.SetRow(headerRight, 0); Grid.SetColumn(headerRight, 1); header.Children.Add(headerRight);

        var prev = new BoxView { Color = Colors.Transparent };
        var next = new BoxView { Color = Colors.Transparent };
        prev.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(Previous) });
        next.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(Next) });
        var taps = new Grid
        {
            RowDefinitions = new RowDefinitionCollection { new RowDefinition(GridLength.Star) },
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            }
        };
        Grid.SetRow(prev, 0); Grid.SetColumn(prev, 0);
        taps.Children.Add(prev);
        Grid.SetRow(next, 0); Grid.SetColumn(next, 1);
        taps.Children.Add(next);

        _views.Clicked += OnViewsClicked;
        _openLink.Clicked += OnOpenLinkClicked;
        _pause.Clicked += OnPauseClicked;
        _save.Clicked += OnSaveImageClicked;
        _highlight.Clicked += OnHighlightClicked;
        _delete.Clicked += OnDeleteClicked;
        _reply.Clicked += OnReplyClicked;
        _replyEntry.Completed += OnReplyCompleted;
        foreach (var emoji in new[] { "❤️", "😂", "😮", "🔥", "👏", "😢" })
        {
            var button = MakeAction(emoji);
            button.Clicked += OnReactionClicked;
            _reactions.Children.Add(button);
        }
        var actions = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.Center,
            Children = { _pause, _highlight, _openLink, _save, _reply }
        };

        var bottom = new VerticalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.End,
            Padding = new Thickness(12, 0, 12, 16),
            Children = { _interactionsBox, _stickerPanel, _replyEntry, _reactions, actions }
        };

        var overlay = new VerticalStackLayout
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            InputTransparent = true,
            CascadeInputTransparent = false
        };
        overlay.Add(_segments);
        overlay.Add(header);
        overlay.Add(new ContentView
        {
            Content = _captionBox,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.FillAndExpand,
            MinimumHeightRequest = 160,
            InputTransparent = true,
            CascadeInputTransparent = false
        });
        overlay.Add(bottom);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection { new RowDefinition(GridLength.Star) },
            ColumnDefinitions = new ColumnDefinitionCollection { new ColumnDefinition(GridLength.Star) }
        };
        _backdrop.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        _backdrop.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        Grid.SetRow(_backdropTop, 0); Grid.SetColumn(_backdropTop, 0);
        _backdrop.Children.Add(_backdropTop);
        Grid.SetRow(_backdropBottom, 1); Grid.SetColumn(_backdropBottom, 0);
        _backdrop.Children.Add(_backdropBottom);
        Grid.SetRow(_backdrop, 0); Grid.SetColumn(_backdrop, 0); root.Children.Add(_backdrop);
        Grid.SetRow(_image, 0); Grid.SetColumn(_image, 0); root.Children.Add(_image);
        Grid.SetRow(_video, 0); Grid.SetColumn(_video, 0); root.Children.Add(_video);
        Grid.SetRow(taps, 0); Grid.SetColumn(taps, 0); root.Children.Add(taps);
        Grid.SetRow(overlay, 0); Grid.SetColumn(overlay, 0); root.Children.Add(overlay);
        Content = root;
        BuildSegments();
        ShowCurrent();
    }

    private void BuildSegments()
    {
        _segments.Clear();
        _segments.ColumnDefinitions.Clear();
        for (var i = 0; i < _items.Count; i++)
        {
            var track = new Grid { HorizontalOptions = LayoutOptions.Fill };
            track.Add(new BoxView
            {
                Color = Color.FromArgb("#66FFFFFF"),
                HeightRequest = 3,
                HorizontalOptions = LayoutOptions.Fill
            });
            var fill = new BoxView
            {
                Color = Colors.White,
                HeightRequest = 3,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
                AnchorX = 0,
                ScaleX = i < _index ? 1 : 0
            };
            track.Add(fill);
            _segments.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Grid.SetRow(track, 0);
            Grid.SetColumn(track, i);
            _segments.Children.Add(track);
        }
    }

    private void UpdateSegmentColors()
    {
        for (var i = 0; i < _segments.Children.Count; i++)
        {
            if (_segments.Children[i] is not Grid track) continue;
            if (track.Children.FirstOrDefault() is BoxView bg)
                bg.Color = i < _index ? Colors.White : Color.FromArgb("#66FFFFFF");
            if (track.Children.LastOrDefault() is BoxView fill)
                fill.ScaleX = i < _index ? 1 : (i == _index ? fill.ScaleX : 0);
        }
    }

    /// <summary>Плавно заполняет текущий сегмент за оставшееся время.</summary>
    private void AnimateCurrentSegment(CancellationToken token, double from = 0, int remainingMs = StoryDurationMs)
    {
        if (_index < 0 || _index >= _segments.Children.Count ||
            _segments.Children[_index] is not Grid track ||
            track.Children.LastOrDefault() is not BoxView fill)
        {
            return;
        }

        from = Math.Clamp(from, 0, 1);
        remainingMs = Math.Max(1, remainingMs);
        fill.ScaleX = from;
        var animation = new Animation(v => fill.ScaleX = v, from, 1, Easing.Linear);
        animation.Commit(this, "story_progress", 16, (uint)remainingMs, Easing.Linear);
        _ = CompleteAfterAsync(token, remainingMs);
    }

    private async Task CompleteAfterAsync(CancellationToken token, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs, token);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!token.IsCancellationRequested)
                {
                    Next();
                }
            });
        }
        catch (TaskCanceledException) { }
    }

    private void ShowCurrent()
    {
        if (_items.Count == 0) return;
        var story = _items[_index];
        var avatarSource = string.IsNullOrWhiteSpace(story.AvatarBase64) ? null : story.AvatarBase64;
        _avatar.IsVisible = avatarSource is not null;
        if (avatarSource is not null)
        {
            try { _avatar.Source = SafeImageSource.FromStream(() => new MemoryStream(Convert.FromBase64String(avatarSource))); }
            catch (FormatException) { _avatar.IsVisible = false; }
        }

        var author = string.IsNullOrWhiteSpace(story.OwnerUsername)
            ? Loc.T("stories_my", "Мои истории")
            : "@" + story.OwnerUsername;
        _name.Text = string.IsNullOrWhiteSpace(story.SpaceName)
            ? author
            : story.SpaceName + " • " + author;
        _time.Text = DateTimeOffset.FromUnixTimeMilliseconds(story.CreatedAtUnixMs)
            .ToLocalTime().ToString("dd.MM HH:mm");

        _captionBox.IsVisible = !string.IsNullOrWhiteSpace(story.Text);
        var captionSize = story.FontSize > 0 ? story.FontSize : 18;
        var captionColor = string.IsNullOrEmpty(story.TextHex)
            ? Colors.White
            : Color.FromArgb(story.TextHex);
        _captionLabel.FormattedText = BuildCaption(story.Text, captionSize, captionColor);

        var hasImage = !string.IsNullOrEmpty(story.ImageBase64);
        var hasVideo = !string.IsNullOrEmpty(story.VideoBase64);
        _image.IsVisible = hasImage && !hasVideo;
        _video.IsVisible = hasVideo;
        _video.Bytes = hasVideo
            ? Convert.FromBase64String(story.VideoBase64)
            : null;
        _video.MediaContentType = string.IsNullOrWhiteSpace(story.VideoContentType)
            ? "video/mp4"
            : story.VideoContentType;
        if (hasVideo)
        {
            _video.Opacity = 0;
            _ = UiMotion.ShowAsync(_video, UiMotion.Fast);
        }
        _save.IsVisible = hasImage || hasVideo;
        _highlight.IsVisible = story.IsMine;
        _openLink.IsVisible = !string.IsNullOrWhiteSpace(story.LinkUrl);
        _paused = false;
        _pause.ImageSource = "icon_pause_light.png";
        var bg = Color.FromArgb(string.IsNullOrEmpty(story.BackgroundHex) ? "#3B6FE8" : story.BackgroundHex);
        _backdropTop.Color = bg;
        _backdropBottom.Color = Color.FromArgb("#0B1220");
        if (hasImage)
        {
            try
            {
                // Не обнуляем Source заранее: иначе между историями
                // появляется пустой кадр.
                _image.Source = SafeImageSource.FromStream(
                    () => new MemoryStream(Convert.FromBase64String(story.ImageBase64)));
                _image.Opacity = 0;
                _ = UiMotion.ShowAsync(_image, UiMotion.Fast);
            }
            catch (FormatException) { _image.IsVisible = false; }
        }

        _views.Text = story.ViewCount.ToString();
        _delete.IsVisible = story.IsMine;
        _reply.IsVisible = !story.IsMine;
        _reactions.IsVisible = !story.IsMine;
        _interactionsBox.IsVisible = false;
        _replyEntry.IsVisible = false;
        _replyEntry.Text = string.Empty;
        UpdateSegmentColors();
        var version = ++_storyVersion;
        _ = LoadInteractionsAsync(story, version);
        _ = RenderStickerAsync(story, version);

        if (!story.ViewedByMe)
        {
            _ = _stories.MarkViewedAsync(story.Id);
            story.ViewedByMe = true;
        }
    }

    private void Previous()
    {
        if (_index <= 0) return;
        _index--;
        ShowCurrent();
        RestartTimer();
    }

    private void Next()
    {
        if (_index < _items.Count - 1)
        {
            _index++;
            ShowCurrent();
            RestartTimer();
        }
        else
        {
            Dispatcher.Dispatch(async () => await Navigation.PopAsync());
        }
    }

    private async void OnViewsClicked(object? sender, EventArgs e)
    {
        var viewers = await _stories.GetViewersAsync(_items[_index].Id);
        if (viewers.Count == 0)
        {
            await DisplayAlert(Loc.T("stories_viewers", "Просмотрели"),
                Loc.T("stories_no_viewers", "Пока никто"), Loc.T("stories_close", "Закрыть"));
            return;
        }

        await Navigation.PushAsync(new StoryViewersPage(viewers));
    }

    private void OnPauseClicked(object? sender, EventArgs e)
    {
        _paused = !_paused;
        _pause.ImageSource = _paused ? "icon_play_light.png" : "icon_pause_light.png";
        if (_paused)
        {
            _cts?.Cancel();
            this.AbortAnimation("story_progress");
        }
        else
        {
            ResumeTimer();
        }
    }

    private async void OnOpenLinkClicked(object? sender, EventArgs e)
    {
        var link = _items[_index].LinkUrl?.Trim();
        if (string.IsNullOrWhiteSpace(link)) return;
        if (!link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !link.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            link = "https://" + link;
        }
        try
        {
            await Launcher.Default.OpenAsync(new Uri(link));
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnHighlightClicked(object? sender, EventArgs e)
    {
        var story = _items[_index];
        if (!story.IsMine) return;
        try
        {
            await _stories.SaveHighlightAsync(story);
            await DisplayAlert(Loc.T("common_ok", "OK"),
                Loc.T("stories_highlight_saved", "Добавлено в избранные истории."), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnSaveImageClicked(object? sender, EventArgs e)
    {
        var story = _items[_index];
        var isVideo = !string.IsNullOrWhiteSpace(story.VideoBase64);
        if (string.IsNullOrWhiteSpace(story.ImageBase64) && !isVideo) return;
        try
        {
            var bytes = isVideo
                ? Convert.FromBase64String(story.VideoBase64)
                : Convert.FromBase64String(story.ImageBase64);
            var extension = isVideo ? "mp4" : "jpg";
            var contentType = isVideo
                ? (string.IsNullOrWhiteSpace(story.VideoContentType) ? "video/mp4" : story.VideoContentType)
                : "image/jpeg";
            var path = await AppServices.Get<MediaSaveService>().SaveAsync(
                $"securechat-story-{story.Id}.{extension}", contentType, bytes);
            await DisplayAlert(Loc.T("common_ok", "OK"), path, "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnDeleteClicked(object? sender, EventArgs e)
    {
        var story = _items[_index];
        if (!story.IsMine) return;
        await _stories.DeleteAsync(story.Id);
        _items.RemoveAt(_index);
        if (_items.Count == 0)
        {
            await Navigation.PopAsync();
            return;
        }
        if (_index >= _items.Count) _index = _items.Count - 1;
        ShowCurrent();
        RestartTimer();
    }

    private async Task RenderStickerAsync(StoryItem story, int version)
    {
        _stickerPanel.Children.Clear();
        var sticker = story.Sticker;
        if (sticker is null)
        {
            _stickerPanel.IsVisible = false;
            return;
        }

        _stickerPanel.IsVisible = true;
        _stickerPanel.Children.Add(new Label
        {
            Text = sticker.Question,
            TextColor = Colors.White,
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap
        });

        if (story.IsMine)
        {
            var stats = await _stories.GetStickerResponsesAsync(story.Id);
            if (version != _storyVersion)
            {
                return;
            }

            var summary = sticker.Type switch
            {
                "poll" => string.Join("  ", stats.PollVotes
                    .OrderByDescending(pair => pair.Value)
                    .Select(pair => $"{pair.Key + 1}: {pair.Value}")),
                "question" => stats.Answers.Count == 0
                    ? "Ответов пока нет"
                    : string.Join("\n", stats.Answers.TakeLast(5)),
                _ => stats.Sliders.Count == 0
                    ? "Оценок пока нет"
                    : $"Средняя оценка: {stats.Sliders.Average():0}"
            };
            _stickerPanel.Children.Add(new Label
            {
                Text = summary,
                TextColor = Color.FromArgb("#CCFFFFFF"),
                FontSize = 12,
                HorizontalTextAlignment = TextAlignment.Center
            });
            return;
        }

        if (sticker.Type == "poll")
        {
            for (var i = 0; i < sticker.Options.Count; i++)
            {
                var index = i;
                var button = MakeAction(sticker.Options[i]);
                button.Clicked += async (_, _) => await SendStickerAsync(story, "poll", index.ToString());
                _stickerPanel.Children.Add(button);
            }
        }
        else if (sticker.Type == "question")
        {
            var answer = new Entry
            {
                Placeholder = Loc.T("stories_reply_hint", "Ваш ответ…"),
                TextColor = Colors.White,
                PlaceholderColor = Color.FromArgb("#AAFFFFFF"),
                BackgroundColor = Color.FromArgb("#33FFFFFF"),
                WidthRequest = 260
            };
            var send = MakeIconAction("icon_send_white.png");
            send.Clicked += async (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(answer.Text))
                {
                    await SendStickerAsync(story, "answer", answer.Text!.Trim());
                    answer.Text = string.Empty;
                }
            };
            _stickerPanel.Children.Add(answer);
            _stickerPanel.Children.Add(send);
        }
        else
        {
            var slider = new Slider { Minimum = 0, Maximum = 100, Value = 50, WidthRequest = 240 };
            var send = MakeIconAction("icon_send_white.png");
            send.Clicked += async (_, _) =>
                await SendStickerAsync(story, "slider", ((int)slider.Value).ToString());
            _stickerPanel.Children.Add(slider);
            _stickerPanel.Children.Add(send);
        }
    }

    private async Task SendStickerAsync(StoryItem story, string kind, string value)
    {
        try
        {
            await _stories.SendStickerResponseAsync(story.Id, story.OwnerUsername, kind, value);
            await DisplayAlert(Loc.T("common_ok", "OK"),
                Loc.T("stories_reply_sent", "Ответ отправлен"), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async Task LoadInteractionsAsync(StoryItem story, int version)
    {
        if (!story.IsMine)
        {
            _interactionsBox.IsVisible = false;
            return;
        }
        try
        {
            var (reactions, replies) = await _stories.GetInteractionsAsync(story.Id);
            if (version != _storyVersion)
            {
                return;
            }

            var lines = new List<string>();
            if (reactions.Count > 0)
            {
                lines.Add("Реакции: " + string.Join(" ", reactions.GroupBy(r => r.Emoji)
                    .Select(g => $"{g.Key} ×{g.Count()}")));
            }
            foreach (var reply in replies.TakeLast(5))
            {
                lines.Add($"{reply.Author}: {reply.Text}");
            }
            _interactions.Text = string.Join(Environment.NewLine, lines);
            _interactionsBox.IsVisible = lines.Count > 0;
        }
        catch
        {
            _interactionsBox.IsVisible = false;
        }
    }

    private async void OnReactionClicked(object? sender, EventArgs e)
    {
        if (sender is not Button button || _index < 0 || _index >= _items.Count) return;
        var story = _items[_index];
        if (story.IsMine) return;
        try
        {
            await _stories.SendReactionAsync(story.Id, story.OwnerUsername, button.Text ?? "❤️");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private void OnReplyClicked(object? sender, EventArgs e)
    {
        _cts?.Cancel();
        _replyEntry.IsVisible = true;
        _replyEntry.Focus();
    }

    private async void OnReplyCompleted(object? sender, EventArgs e) => await SendReplyAsync();

    private async Task SendReplyAsync()
    {
        var text = _replyEntry.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        var story = _items[_index];
        _replyEntry.IsVisible = false;
        _replyEntry.Text = string.Empty;
        try
        {
            await _stories.SendReplyAsync(story.Id, story.OwnerUsername, text);
            await DisplayAlert(Loc.T("stories_reply", "Reply"), Loc.T("stories_reply_sent", "Ответ отправлен"), "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
        ResumeTimer();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ResumeTimer();
    }

    private void RestartTimer()
    {
        StopProgress();
        _cts = new CancellationTokenSource();
        AnimateCurrentSegment(_cts.Token);
    }

    /// <summary>Продолжает прогресс с текущей позиции, не начиная историю заново.</summary>
    private void ResumeTimer()
    {
        var from = 0d;
        if (_index >= 0 && _index < _segments.Children.Count &&
            _segments.Children[_index] is Grid track &&
            track.Children.LastOrDefault() is BoxView fill)
        {
            from = Math.Clamp(fill.ScaleX, 0, 1);
        }

        if (from >= 0.999)
        {
            Next();
            return;
        }

        StopProgress();
        _cts = new CancellationTokenSource();
        var remaining = (int)(StoryDurationMs * (1 - from));
        AnimateCurrentSegment(_cts.Token, from, remaining);
    }

    private void StopProgress()
    {
        _cts?.Cancel();
        this.AbortAnimation("story_progress");
    }



    protected override void OnDisappearing()
    {
        StopProgress();
        base.OnDisappearing();
    }
}
