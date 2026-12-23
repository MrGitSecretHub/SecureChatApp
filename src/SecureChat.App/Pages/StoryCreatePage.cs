using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Создание истории: фото, подпись, оформление, срок жизни и аудитория.</summary>
public sealed class StoryCreatePage : ContentPage
{
    private static readonly string[] Backgrounds =
    {
        "#3B6FE8", "#9B6FE8", "#E8A33D", "#5FBF6A", "#E2705A", "#1F2937", "#0F766E", "#B8336A"
    };

    private readonly StoryService _stories = AppServices.Get<StoryService>();
    private readonly Entry _text = new() { Placeholder = Loc.T("stories_question", "Подпись истории") };
    private readonly Entry _link = new()
    {
        Placeholder = Loc.T("stories_link_placeholder", "Ссылка (необязательно)"),
        Keyboard = Keyboard.Url
    };
    private readonly Button _excludeButton = new()
    {
        Text = Loc.T("stories_exclude", "Исключить людей")
    };
    private readonly List<string> _excluded = new();
    private readonly Picker _stickerType = new() { Title = Loc.T("stories_sticker", "Наклейка") };
    private readonly Entry _stickerQuestion = new()
    {
        Placeholder = Loc.T("stories_sticker_question", "Вопрос или подсказка")
    };
    private readonly Entry _stickerOptions = new()
    {
        Placeholder = Loc.T("stories_sticker_options", "Варианты через запятую")
    };
    private readonly CheckBox _contactsOnly = new() { IsChecked = true };
    private readonly Picker _audience = new() { Title = Loc.T("story_audience", "Аудитория") };
    private readonly Picker _spacePicker = new() { Title = Loc.T("story_space", "Пространство"), IsVisible = false };
    private readonly List<SpaceDto> _spaces = new();
    private readonly Border _previewFrame = new();
    private readonly Image _preview = new() { Aspect = Aspect.AspectFit, HeightRequest = 200, IsVisible = false };
    private readonly HorizontalStackLayout _palette = new() { Spacing = 8 };
    private readonly HorizontalStackLayout _stickers = new() { Spacing = 6 };
    private readonly Label _fontValue = new() { Text = "18", WidthRequest = 36, HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center };
    private readonly Picker _lifetime = new() { Title = Loc.T("stories_lifetime", "Время жизни") };
    private readonly Button _removePhoto = new() { Text = Loc.T("stories_remove_photo", "Убрать фото"), IsVisible = false };
    private readonly Button _pickPhoto = new() { Text = Loc.T("stories_choose_photo", "Выбрать фото") };
    private readonly Button _pickVideo = new() { Text = Loc.T("stories_choose_video", "Видео") };
    private readonly Label _videoInfo = new() { IsVisible = false, FontSize = 12 };
    private string _image = string.Empty;
    private string _video = string.Empty;
    private string _videoContentType = string.Empty;
    private string _background = Backgrounds[0];
    private readonly string? _spaceId;
    private int _fontSize = 18;

    public StoryCreatePage(string? spaceId = null)
    {
        _spaceId = spaceId;
        Title = Loc.T("stories_new", "Новая история");
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = Res("PageBackground", Colors.Black);

        var topPadding = DeviceInfo.Platform == DevicePlatform.Android ? 26d : 14d;
        var back = new Button
        {
            ImageSource = "icon_back_light.png",
            Style = AppStyle("IconButton"),
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 8
        };
        back.Clicked += async (_, _) => await Navigation.PopAsync();

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Star)
            },
            ColumnSpacing = 8
        };
        header.Add(back, 0, 0);
        var titleLabel = new Label
        {
            Text = Loc.T("stories_new", "Новая история"),
            VerticalOptions = LayoutOptions.Center
        };
        titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        titleLabel.SetDynamicResource(Label.FontSizeProperty, "FontSizeH2");
        titleLabel.FontAttributes = FontAttributes.Bold;
        header.Add(titleLabel, 1, 0);

        foreach (var hex in Backgrounds)
        {
            var swatch = new Button
            {
                BackgroundColor = Color.FromArgb(hex),
                WidthRequest = 34,
                HeightRequest = 34,
                CornerRadius = 17,
                Padding = 0,
                BorderColor = hex == _background ? Colors.White : Colors.Transparent,
                BorderWidth = 2
            };
            swatch.Clicked += (_, _) =>
            {
                _background = hex;
                foreach (var child in _palette.Children.OfType<Button>())
                    child.BorderWidth = child.BackgroundColor == Color.FromArgb(hex) ? 2 : 0;
                UpdatePreviewBackground();
            };
            _palette.Add(swatch);
        }

        foreach (var hours in new[] { 1, 6, 12, 24 })
            _lifetime.Items.Add($"{hours} {Loc.T("stories_hours", "часов")}");
        _lifetime.SelectedIndex = 3;

        foreach (var label in new[]
                 {
                     Loc.T("stories_sticker_none", "Без наклейки"),
                     Loc.T("stories_sticker_poll", "Опрос"),
                     Loc.T("stories_sticker_question", "Вопрос"),
                     Loc.T("stories_sticker_slider", "Слайдер")
                 })
        {
            _stickerType.Items.Add(label);
        }
        _stickerType.SelectedIndex = 0;

        _pickPhoto.ImageSource = "icon_image_light.png";
        _pickPhoto.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6);
        _pickPhoto.Style = AppStyle("SecondaryButton");
        _pickPhoto.FontSize = 13;
        _pickPhoto.Clicked += OnPickClicked;

        _pickVideo.ImageSource = "icon_video_light.png";
        _pickVideo.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6);
        _pickVideo.Style = AppStyle("SecondaryButton");
        _pickVideo.FontSize = 13;
        _pickVideo.Clicked += OnPickVideoClicked;

        _removePhoto.ImageSource = "icon_trash_light.png";
        _removePhoto.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6);
        _removePhoto.Style = AppStyle("GhostButton");
        _removePhoto.FontSize = 12;
        _removePhoto.Clicked += (_, _) =>
        {
            _image = string.Empty;
            _preview.IsVisible = false;
            _previewFrame.IsVisible = false;
            _removePhoto.IsVisible = false;
            UpdatePreviewBackground();
        };

        _excludeButton.ImageSource = "icon_user_light.png";
        _excludeButton.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6);
        _excludeButton.Style = AppStyle("SecondaryButton");
        _excludeButton.FontSize = 13;
        _excludeButton.Clicked += async (_, _) =>
        {
            await Navigation.PushAsync(new StoryExcludePage(_excluded, selected =>
            {
                _excluded.Clear();
                _excluded.AddRange(selected);
                _excludeButton.Text = _excluded.Count == 0
                    ? Loc.T("stories_exclude", "Исключить людей")
                    : $"{Loc.T("stories_excluded_count", "Исключено")}: {_excluded.Count}";
            }));
        };
        _ = LoadSpacesAsync();

        foreach (var sticker in new[] { "❤️", "🔥", "🎉", "👍", "😂", "✨", "🌈", "⭐" })
        {
            var button = new Button
            {
                Text = sticker,
                FontSize = 19,
                WidthRequest = 38,
                HeightRequest = 38,
                Padding = 0,
                CornerRadius = 12,
                BackgroundColor = Res("SurfaceAlt", Colors.DimGray)
            };
            button.Clicked += (_, _) => _text.Text = (_text.Text ?? string.Empty) + sticker;
            _stickers.Add(button);
        }

        var plus = new Button { Text = "+", Style = AppStyle("SecondaryButton"), WidthRequest = 40, Padding = 0 };
        var minus = new Button { Text = "−", Style = AppStyle("SecondaryButton"), WidthRequest = 40, Padding = 0 };
        minus.Clicked += (_, _) => SetFontSize(_fontSize - 2);
        plus.Clicked += (_, _) => SetFontSize(_fontSize + 2);

        var publish = new Button
        {
            Text = Loc.T("stories_publish", "Опубликовать"),
            Style = AppStyle("PrimaryButton"),
            ImageSource = "icon_send_white.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8),
            HeightRequest = 46
        };
        publish.Clicked += OnPublishClicked;

        _audience.Items.Add(Loc.T("story_everyone", "Все"));
        _audience.Items.Add(Loc.T("story_contacts", "Только контакты"));
        _audience.Items.Add(Loc.T("story_space", "Пространство"));
        _audience.SelectedIndex = string.IsNullOrWhiteSpace(_spaceId) ? 1 : 2;
        _audience.SelectedIndexChanged += (_, _) =>
        {
            _spacePicker.IsVisible = _audience.SelectedIndex == 2;
            _contactsOnly.IsVisible = false;
        };

        _previewFrame.BackgroundColor = Res("SurfaceAlt", Colors.DimGray);
        _previewFrame.StrokeThickness = 0;
        _previewFrame.Padding = 0;
        _previewFrame.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 };
        _previewFrame.Content = _preview;
        _previewFrame.IsVisible = false;

        _videoInfo.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var mediaButtons = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start
        };
        foreach (var button in new[] { _pickPhoto, _pickVideo, _removePhoto })
        {
            button.Margin = new Thickness(0, 0, 8, 6);
            mediaButtons.Children.Add(button);
        }

        var mediaCard = Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                FieldLabel(Loc.T("stories_media", "Фото или видео")),
                mediaButtons,
                _videoInfo,
                _previewFrame
            }
        });

        _palette.WidthRequest = 320;
        var paletteScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            Content = _palette
        };
        var stickerScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            Content = _stickers
        };
        var designCard = Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                FieldLabel(Loc.T("stories_stickers", "Стикеры")),
                stickerScroll,
                FieldLabel(Loc.T("stories_sticker", "Наклейка")),
                _stickerType,
                _stickerQuestion,
                _stickerOptions,
                FieldLabel(Loc.T("stories_bg", "Цвет фона")),
                paletteScroll,
                FieldLabel(Loc.T("stories_font", "Размер текста")),
                new HorizontalStackLayout { Spacing = 8, Children = { minus, _fontValue, plus } }
            }
        });

        var audienceCard = Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                FieldLabel(Loc.T("stories_lifetime", "Время жизни")),
                _lifetime,
                FieldLabel(Loc.T("story_audience", "Аудитория")),
                _audience,
                _spacePicker,
                _excludeButton
            }
        });

        var textCard = Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                FieldLabel(Loc.T("stories_question", "Подпись истории")),
                _text,
                FieldLabel(Loc.T("stories_link_placeholder", "Ссылка (необязательно)")),
                _link
            }
        });

        var hint = new Label
        {
            Text = Loc.T("stories_create_hint", "История будет доступна 24 часа"),
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        };
        hint.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var content = new VerticalStackLayout
        {
            Spacing = 12,
            Padding = new Thickness(16, topPadding, 16, 24),
            MaximumWidthRequest = 680,
            Children =
            {
                header,
                hint,
                textCard,
                mediaCard,
                designCard,
                audienceCard,
                publish
            }
        };

        Content = new ScrollView { Content = content };
        UpdatePreviewBackground();
    }

    private static Style AppStyle(string key) =>
        (Style?)Application.Current?.Resources[key] ?? new Style(typeof(Button));

    private static Color Res(string key, Color fallback) =>
        (Color?)Application.Current?.Resources[key] ?? fallback;

    private static Border Card(View content) => new()
    {
        Style = (Style?)Application.Current?.Resources["Card"],
        Content = content
    };

    private static Label FieldLabel(string text)
    {
        var label = new Label
        {
            Text = text,
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 2, 0, 0)
        };
        label.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        return label;
    }

    private void SetFontSize(int size)
    {
        _fontSize = Math.Clamp(size, 12, 36);
        _fontValue.Text = _fontSize.ToString();
    }

    private void UpdatePreviewBackground()
    {
        _preview.BackgroundColor = Color.FromArgb(_background);
        if (!string.IsNullOrEmpty(_image))
        {
            _previewFrame.IsVisible = true;
            _preview.IsVisible = true;
            return;
        }

        _previewFrame.IsVisible = false;
        _preview.IsVisible = false;
    }

    private async void OnPickClicked(object? sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = Loc.T("stories_choose_photo", "Выбрать фото") });
            if (file is null) return;
            using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var bytes = memory.ToArray();
            if (bytes.Length > 8 * 1024 * 1024)
            {
                await DisplayAlert(Loc.T("stories_error", "Ошибка"), Loc.T("stories_too_large", "Слишком большое изображение (максимум 8 МБ)."), "OK");
                return;
            }

            _video = string.Empty;
            _videoInfo.IsVisible = false;
            _image = Convert.ToBase64String(bytes);
            _preview.Source = SafeImageSource.FromStream(() => new MemoryStream(bytes));
            _preview.IsVisible = true;
            _previewFrame.IsVisible = true;
            _removePhoto.IsVisible = true;
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnPickVideoClicked(object? sender, EventArgs e)
    {
        try
        {
            var file = await MediaPicker.Default.PickVideoAsync(new MediaPickerOptions
            {
                Title = Loc.T("stories_choose_video", "Видео для истории")
            });
            if (file is null) return;
            using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var bytes = memory.ToArray();
            // 4 МБ × до 6 получателей укладываются в лимит сервера 32 МБ.
            if (bytes.Length > 4 * 1024 * 1024)
            {
                await DisplayAlert(Loc.T("stories_error", "Ошибка"),
                    Loc.T("stories_video_too_large", "Видео слишком большое (максимум 4 МБ)."), "OK");
                return;
            }

            _video = Convert.ToBase64String(bytes);
            _videoContentType = file.ContentType ?? "video/mp4";
            _image = string.Empty;
            _preview.Source = null;
            _preview.IsVisible = false;
            _previewFrame.IsVisible = false;
            _removePhoto.IsVisible = false;
            _videoInfo.Text = Loc.T("stories_video_limit", "Видео до 4 МБ, получателей не больше 6.");
            _videoInfo.IsVisible = true;
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), ex.Message, "OK");
        }
    }

    private async void OnPublishClicked(object? sender, EventArgs e)
    {
        var text = _text.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text) && string.IsNullOrEmpty(_image) &&
            string.IsNullOrEmpty(_video))
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"), Loc.T("stories_not_enough", "Добавьте текст или фото."), "OK");
            return;
        }

        var hours = _lifetime.SelectedIndex switch
        {
            0 => 1,
            1 => 6,
            2 => 12,
            _ => 24
        };

        StorySticker? sticker = null;
        var stickerKind = _stickerType.SelectedIndex switch
        {
            1 => "poll",
            2 => "question",
            3 => "slider",
            _ => string.Empty
        };
        if (!string.IsNullOrEmpty(stickerKind) &&
            !string.IsNullOrWhiteSpace(_stickerQuestion.Text))
        {
            var options = (_stickerOptions.Text ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            sticker = new StorySticker(stickerKind, _stickerQuestion.Text!.Trim(), options);
        }

        try
        {
            await _stories.PublishAsync(
                text, _image, _contactsOnly.IsChecked, hours,
                _background, null, _fontSize, SelectedSpaceId(),
                _link.Text ?? string.Empty,
                sticker,
                _excluded,
                _video,
                _videoContentType);
            await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"),
                Loc.T("stories_publish_error", "Не удалось опубликовать историю") + ": " + ex.Message, "OK");
        }
    }

    private string? SelectedSpaceId()
    {
        if (_audience.SelectedIndex != 2 || _spacePicker.SelectedIndex < 0) return null;
        if (_spacePicker.SelectedIndex >= _spaces.Count) return null;
        return _spaces[_spacePicker.SelectedIndex].Id;
    }

    private async Task LoadSpacesAsync()
    {
        try
        {
            var spaces = await AppServices.Get<SpaceService>().ListAsync();
            _spaces.Clear();
            _spaces.AddRange(spaces.Where(s => !string.IsNullOrEmpty(s.MyRole)));
            foreach (var space in _spaces)
                _spacePicker.Items.Add(space.Name);
            if (!string.IsNullOrWhiteSpace(_spaceId))
            {
                var index = _spaces.FindIndex(x => x.Id == _spaceId);
                if (index >= 0) _spacePicker.SelectedIndex = index;
            }
        }
        catch { }
    }
}
