using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>Элемент истории аватаров для просмотрщика.</summary>
public sealed record AvatarViewerItem(string Base64, long CreatedAtUnixMs = 0);

/// <summary>
/// Просмотр истории аватаров в стиле медиавьюера: крупный аватар по центру,
/// стрелки, счётчик, дата и горизонтальная лента миниатюр снизу.
/// </summary>
public sealed class AvatarViewerPage : ContentPage
{
    private const double DefaultFrameSize = 420;

    private readonly IReadOnlyList<AvatarViewerItem> _items;
    private readonly List<byte[]> _bytes = new();
    private readonly List<ImageSource?> _sources = new();
    private readonly List<Border> _thumbBorders = new();
    private readonly string? _ownerLabel;
    private readonly Image _image;
    private readonly Border _imageFrame;
    private readonly Label _counter;
    private readonly Label _meta;
    private readonly Button _prev;
    private readonly Button _next;
    private readonly ScrollView _stripScroll;
    private readonly HorizontalStackLayout _thumbs;
    private int _index;

    public AvatarViewerPage(IReadOnlyList<string> avatars, int index = 0)
        : this(
            (avatars ?? Array.Empty<string>())
                .Select(item => new AvatarViewerItem(item))
                .ToList(),
            index,
            null)
    {
    }

    public AvatarViewerPage(
        IReadOnlyList<AvatarViewerItem> items,
        int index = 0,
        string? ownerLabel = null)
    {
        _items = items ?? Array.Empty<AvatarViewerItem>();
        _ownerLabel = ownerLabel;
        _index = _items.Count == 0 ? 0 : Math.Clamp(index, 0, _items.Count - 1);

        BackgroundColor = Color.FromArgb("#0B1220");
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);

        foreach (var item in _items)
        {
            byte[] data;
            try
            {
                data = string.IsNullOrWhiteSpace(item.Base64)
                    ? Array.Empty<byte>()
                    : Convert.FromBase64String(item.Base64);
            }
            catch (FormatException)
            {
                data = Array.Empty<byte>();
            }

            _bytes.Add(data);
            _sources.Add(data.Length > 0 ? SafeImageSource.FromBytes(data) : null);
        }

        _image = new Image
        {
            Aspect = Aspect.AspectFill,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };
        _imageFrame = new Border
        {
            WidthRequest = DefaultFrameSize,
            HeightRequest = DefaultFrameSize,
            Padding = 0,
            BackgroundColor = Color.FromArgb("#111827"),
            Stroke = new SolidColorBrush(Color.FromArgb("#33FFFFFF")),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = _image
        };

        var swipeLeft = new SwipeGestureRecognizer { Direction = SwipeDirection.Left };
        swipeLeft.Swiped += (_, _) => Show(_index + 1);
        _imageFrame.GestureRecognizers.Add(swipeLeft);
        var swipeRight = new SwipeGestureRecognizer { Direction = SwipeDirection.Right };
        swipeRight.Swiped += (_, _) => Show(_index - 1);
        _imageFrame.GestureRecognizers.Add(swipeRight);

        _prev = MakeNavButton("‹");
        _prev.HorizontalOptions = LayoutOptions.Start;
        _prev.VerticalOptions = LayoutOptions.Center;
        _prev.Margin = new Thickness(14, 0, 0, 0);
        _prev.Clicked += (_, _) => Show(_index - 1);

        _next = MakeNavButton("›");
        _next.HorizontalOptions = LayoutOptions.End;
        _next.VerticalOptions = LayoutOptions.Center;
        _next.Margin = new Thickness(0, 0, 14, 0);
        _next.Clicked += (_, _) => Show(_index + 1);

        var close = MakeOverlayButton("icon_close_light.png");
        close.HorizontalOptions = LayoutOptions.End;
        close.VerticalOptions = LayoutOptions.Start;
        close.Margin = new Thickness(0, 12, 12, 0);
        ToolTipProperties.SetText(close, Loc.T("common_close", "Закрыть"));
        close.Clicked += async (_, _) => await Navigation.PopAsync();

        var save = MakeOverlayButton("icon_save_light.png");
        save.HorizontalOptions = LayoutOptions.End;
        save.VerticalOptions = LayoutOptions.Start;
        save.Margin = new Thickness(0, 62, 12, 0);
        ToolTipProperties.SetText(save, Loc.T("ui_156", "Сохранить на устройство"));
        save.Clicked += OnSaveClicked;

        var mainArea = new Grid
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            Children = { _imageFrame, _prev, _next, close, save }
        };

        _thumbs = new HorizontalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(4, 2),
            HorizontalOptions = LayoutOptions.Center
        };
        for (var i = 0; i < _items.Count; i++)
        {
            var thumbIndex = i;
            var thumbImage = new Image
            {
                Aspect = Aspect.AspectFill,
                WidthRequest = 64,
                HeightRequest = 64,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
                Source = _sources[i]
            };
            var thumb = new Border
            {
                WidthRequest = 68,
                HeightRequest = 68,
                Padding = 0,
                BackgroundColor = Color.FromArgb("#111827"),
                StrokeThickness = 2,
                Stroke = new SolidColorBrush(Colors.Transparent),
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                Content = thumbImage
            };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => Show(thumbIndex);
            thumb.GestureRecognizers.Add(tap);
            _thumbBorders.Add(thumb);
            _thumbs.Children.Add(thumb);
        }

        _stripScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            HorizontalOptions = LayoutOptions.Fill,
            Content = _thumbs
        };

        _counter = new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White,
            HorizontalTextAlignment = TextAlignment.Start
        };
        _meta = new Label
        {
            FontSize = 12,
            TextColor = Color.FromArgb("#B3FFFFFF"),
            LineBreakMode = LineBreakMode.TailTruncation,
            HorizontalTextAlignment = TextAlignment.Start
        };

        var bottomPanel = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(14, 2, 14, 16),
            Children =
            {
                _stripScroll,
                new VerticalStackLayout
                {
                    Spacing = 2,
                    Padding = new Thickness(4, 0, 4, 0),
                    HorizontalOptions = LayoutOptions.Start,
                    Children = { _counter, _meta }
                }
            }
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new(GridLength.Star),
                new(GridLength.Auto)
            },
            RowSpacing = 0,
            Children =
            {
                mainArea,
                bottomPanel
            }
        };
        Grid.SetRow(mainArea, 0);
        Grid.SetRow(bottomPanel, 1);
        Content = root;

        SizeChanged += (_, _) => UpdateFrameSize();
    }

    private static Button MakeNavButton(string glyph) => new()
    {
        Text = glyph,
        FontSize = 34,
        BackgroundColor = Color.FromArgb("#66000000"),
        TextColor = Colors.White,
        WidthRequest = 46,
        HeightRequest = 46,
        CornerRadius = 23,
        Padding = 0
    };

    private static Button MakeOverlayButton(string icon) => new()
    {
        ImageSource = icon,
        BackgroundColor = Color.FromArgb("#66000000"),
        WidthRequest = 42,
        HeightRequest = 42,
        CornerRadius = 21,
        Padding = 10
    };

    protected override void OnAppearing()
    {
        base.OnAppearing();
        UpdateFrameSize();
        Show(_index);
    }

    private void UpdateFrameSize()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        // Оставляем место под стрелки и нижнюю ленту миниатюр.
        var size = Math.Clamp(Math.Min(Width - 120, Height * 0.54), 190, 560);
        _imageFrame.WidthRequest = size;
        _imageFrame.HeightRequest = size;
        _prev.IsVisible = _items.Count > 1;
        _next.IsVisible = _items.Count > 1;
    }

    private void Show(int index)
    {
        if (_items.Count == 0)
        {
            _image.Source = null;
            _counter.Text = string.Empty;
            _meta.IsVisible = false;
            _stripScroll.IsVisible = false;
            return;
        }

        _index = (index + _items.Count) % _items.Count;
        _image.Source = _sources[_index];
        _counter.Text = string.Format(
            Loc.T("avatar_viewer_counter", "Фотография {0} из {1}"),
            _index + 1,
            _items.Count);

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_ownerLabel))
        {
            metaParts.Add(_ownerLabel!);
        }
        var createdAt = _items[_index].CreatedAtUnixMs;
        if (createdAt > 0)
        {
            metaParts.Add(DateTimeOffset.FromUnixTimeMilliseconds(createdAt)
                .ToLocalTime()
                .ToString("dd.MM.yyyy HH:mm"));
        }
        _meta.Text = string.Join(" · ", metaParts);
        _meta.IsVisible = metaParts.Count > 0;

        var many = _items.Count > 1;
        _prev.IsVisible = many;
        _next.IsVisible = many;
        _stripScroll.IsVisible = many;
        var accent = new SolidColorBrush(Color.FromArgb("#2563EB"));
        var transparent = new SolidColorBrush(Colors.Transparent);
        for (var i = 0; i < _thumbBorders.Count; i++)
        {
            var selected = i == _index;
            _thumbBorders[i].Stroke = selected ? accent : transparent;
            _thumbBorders[i].Opacity = selected ? 1 : 0.72;
        }

        if (many && _index < _thumbBorders.Count)
        {
            _ = ScrollToThumbAsync(_thumbBorders[_index]);
        }
    }

    private async Task ScrollToThumbAsync(Border thumb)
    {
        try
        {
            await _stripScroll.ScrollToAsync(thumb, ScrollToPosition.Center, true);
        }
        catch
        {
            // Лента могла ещё не быть размечена.
        }
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        if (_index < 0 || _index >= _bytes.Count)
        {
            return;
        }

        var data = _bytes[_index];
        if (data.Length == 0)
        {
            return;
        }

        try
        {
            var isPng = data.Length > 4 &&
                        data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47;
            var extension = isPng ? "png" : "jpg";
            var contentType = isPng ? "image/png" : "image/jpeg";
            var path = await AppServices.Get<MediaSaveService>().SaveAsync(
                $"securechat-avatar-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}",
                contentType,
                data);
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var failed = path.StartsWith(Loc.T("uc_022", "Не удалось"), StringComparison.Ordinal);
            await DisplayAlert(
                failed ? Loc.T("common_error", "Ошибка") : Loc.T("dg_064", "Сохранено"),
                path,
                Loc.T("common_ok", "OK"));
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, Loc.T("common_ok", "OK"));
        }
    }
}
