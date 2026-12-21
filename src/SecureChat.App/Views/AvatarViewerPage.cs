using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>Элемент истории аватаров для просмотрщика.</summary>
public sealed record AvatarViewerItem(
    string Base64,
    long CreatedAtUnixMs = 0,
    string Id = "");

/// <summary>
/// Просмотр истории аватаров в стиле медиавьюера: крупный аватар по центру,
/// стрелки, счётчик, дата и горизонтальная лента миниатюр снизу.
/// </summary>
public sealed class AvatarViewerPage : ContentPage
{
    private const double DefaultFrameSize = 420;

    private readonly List<AvatarViewerItem> _items;
    private readonly List<byte[]> _bytes = new();
    private readonly List<ImageSource?> _sources = new();
    private readonly List<Border> _thumbBorders = new();
    private readonly string? _ownerLabel;
    private readonly Func<AvatarViewerItem, Task>? _deleteItemAsync;
    private readonly Image _image;
    private readonly Border _imageFrame;
    private readonly Label _counter;
    private readonly Label _meta;
    private readonly Button _prev;
    private readonly Button _next;
    private readonly ScrollView _stripScroll;
    private readonly HorizontalStackLayout _thumbs;
    private readonly Grid _menuOverlay;
    private readonly Border _menuBorder;
    private readonly Border _toast;
    private readonly Label _toastLabel;
    private CancellationTokenSource? _toastCts;
    private int _index;
    private bool _busy;

    public AvatarViewerPage(IReadOnlyList<string> avatars, int index = 0)
        : this(
            (avatars ?? Array.Empty<string>())
                .Select(item => new AvatarViewerItem(item))
                .ToList(),
            index,
            null,
            null)
    {
    }

    public AvatarViewerPage(
        IReadOnlyList<AvatarViewerItem> items,
        int index = 0,
        string? ownerLabel = null,
        Func<AvatarViewerItem, Task>? deleteItemAsync = null)
    {
        _items = (items ?? Array.Empty<AvatarViewerItem>()).ToList();
        _ownerLabel = ownerLabel;
        _deleteItemAsync = deleteItemAsync;
        _index = _items.Count == 0 ? 0 : Math.Clamp(index, 0, _items.Count - 1);

        BackgroundColor = Color.FromArgb("#0B1220");
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);

        LoadMedia();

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

        var more = MakeOverlayButton("icon_more_light.png");
        more.HorizontalOptions = LayoutOptions.End;
        more.VerticalOptions = LayoutOptions.Start;
        more.Margin = new Thickness(0, 112, 12, 0);
        ToolTipProperties.SetText(more, Loc.T("avatar_menu_more", "Ещё"));
        more.Clicked += (_, _) => ToggleMenu();

        var mainArea = new Grid
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            Children = { _imageFrame, _prev, _next, close, save, more }
        };

        _thumbs = new HorizontalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(4, 2),
            HorizontalOptions = LayoutOptions.Center
        };
        RebuildThumbs();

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

        _menuBorder = new Border
        {
            WidthRequest = 236,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 160, 12, 0),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            BackgroundColor = Color.FromArgb("#1E2936"),
            Stroke = new SolidColorBrush(Color.FromArgb("#3A4A5E")),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            ZIndex = 2
        };
        BuildMenu();

        var menuScrim = new BoxView
        {
            Color = Color.FromArgb("#55000000")
        };
        var scrimTap = new TapGestureRecognizer();
        scrimTap.Tapped += (_, _) => CloseMenu();
        menuScrim.GestureRecognizers.Add(scrimTap);

        _menuOverlay = new Grid
        {
            IsVisible = false,
            ZIndex = 30,
            Children = { menuScrim, _menuBorder }
        };

        _toastLabel = new Label
        {
            FontSize = 12,
            TextColor = Colors.White,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap
        };
        _toast = new Border
        {
            IsVisible = false,
            InputTransparent = true,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.End,
            Margin = new Thickness(16, 0, 16, 150),
            Padding = new Thickness(14, 8),
            BackgroundColor = Color.FromArgb("#E6111822"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            ZIndex = 40,
            Content = _toastLabel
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
                bottomPanel,
                _menuOverlay,
                _toast
            }
        };
        Grid.SetRow(mainArea, 0);
        Grid.SetRow(bottomPanel, 1);
        Grid.SetRowSpan(_menuOverlay, 2);
        Grid.SetRowSpan(_toast, 2);
        Content = root;

        SizeChanged += (_, _) => UpdateFrameSize();
    }

    private void LoadMedia()
    {
        _bytes.Clear();
        _sources.Clear();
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
    }

    private void RebuildThumbs()
    {
        _thumbs.Children.Clear();
        _thumbBorders.Clear();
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
    }

    private void BuildMenu()
    {
        var stack = new VerticalStackLayout { Spacing = 2 };
        stack.Children.Add(CreateMenuItem(
            "icon_copy_light.png",
            Loc.T("common_copy", "Копировать"),
            () => _ = CopyCurrentAsync(),
            highlighted: false));
        stack.Children.Add(CreateMenuItem(
            "icon_emoji_light.png",
            Loc.T("avatar_menu_new_sticker", "Создать новый стикер"),
            () => _ = CreateStickerFromCurrentAsync(),
            highlighted: false));
        if (_deleteItemAsync is not null)
        {
            stack.Children.Add(CreateMenuItem(
                "icon_trash_light.png",
                Loc.T("common_delete", "Удалить"),
                () => _ = DeleteCurrentAsync(),
                highlighted: false));
        }
        stack.Children.Add(CreateMenuItem(
            "icon_save_light.png",
            Loc.T("avatar_menu_save_as", "Сохранить как..."),
            () => _ = SaveCurrentAsync(saveAs: true),
            highlighted: true));
        _menuBorder.Content = stack;
    }

    private View CreateMenuItem(
        string icon,
        string text,
        Action onClick,
        bool highlighted)
    {
        var iconView = new Image
        {
            Source = icon,
            WidthRequest = 20,
            HeightRequest = 20,
            VerticalOptions = LayoutOptions.Center
        };
        var label = new Label
        {
            Text = text,
            FontSize = 14,
            TextColor = Color.FromArgb("#F3F6FA"),
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        var rowContent = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto),
                new(GridLength.Star)
            },
            ColumnSpacing = 12
        };
        Grid.SetColumn(iconView, 0);
        Grid.SetColumn(label, 1);
        rowContent.Children.Add(iconView);
        rowContent.Children.Add(label);

        var row = new Border
        {
            Padding = new Thickness(12, 10),
            BackgroundColor = highlighted ? Color.FromArgb("#2A3746") : Colors.Transparent,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Content = rowContent
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            CloseMenu();
            onClick();
        };
        row.GestureRecognizers.Add(tap);
        return row;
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

    protected override void OnDisappearing()
    {
        CloseMenu();
        _toastCts?.Cancel();
        base.OnDisappearing();
    }

    private void ToggleMenu()
    {
        if (_menuOverlay.IsVisible)
        {
            CloseMenu();
            return;
        }

        _menuOverlay.IsVisible = true;
    }

    private void CloseMenu()
    {
        if (_menuOverlay is not null)
        {
            _menuOverlay.IsVisible = false;
        }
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
            _prev.IsVisible = false;
            _next.IsVisible = false;
            return;
        }

        CloseMenu();
        _index = ((index % _items.Count) + _items.Count) % _items.Count;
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

    private async void OnSaveClicked(object? sender, EventArgs e) =>
        await SaveCurrentAsync(saveAs: false);

    private async Task SaveCurrentAsync(bool saveAs)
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
            var (extension, contentType) = DescribeImage(data);
            var fileName = $"securechat-avatar-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}";
            var service = AppServices.Get<MediaSaveService>();
            var path = saveAs
                ? await service.SaveAsAsync(fileName, contentType, data)
                : await service.SaveAsync(fileName, contentType, data);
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

    private async Task CopyCurrentAsync()
    {
        if (_index < 0 || _index >= _bytes.Count || _bytes[_index].Length == 0)
        {
            return;
        }

        var data = _bytes[_index];
        var (_, contentType) = DescribeImage(data);
        var error = await AppServices.Get<ImageClipboardService>().CopyAsync(data, contentType);
        if (!string.IsNullOrWhiteSpace(error))
        {
            await DisplayAlert(
                Loc.T("common_error", "Ошибка"),
                string.Format(
                    Loc.T("avatar_copy_failed", "Не удалось скопировать изображение: {0}"),
                    error),
                Loc.T("common_ok", "OK"));
            return;
        }

        ShowToast(Loc.T("avatar_copy_done", "Изображение скопировано в буфер обмена"));
    }

    private async Task CreateStickerFromCurrentAsync()
    {
        if (_busy || _index < 0 || _index >= _bytes.Count || _bytes[_index].Length == 0)
        {
            return;
        }

        _busy = true;
        try
        {
            var data = _bytes[_index];
            var (extension, contentType) = DescribeImage(data);
            var fileName = $"avatar-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}";
            await AppServices.Get<CustomPackService>().ImportAsync(
                CustomPackService.StickerPackKind,
                CustomPackService.DefaultPackName(CustomPackService.StickerPackKind),
                [(fileName, contentType, data)]);
            ShowToast(Loc.T("avatar_sticker_created", "Стикер добавлен в ваш набор"));
        }
        catch (Exception ex)
        {
            await DisplayAlert(
                Loc.T("common_error", "Ошибка"),
                string.Format(
                    Loc.T("avatar_sticker_failed", "Не удалось создать стикер: {0}"),
                    ex.Message),
                Loc.T("common_ok", "OK"));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task DeleteCurrentAsync()
    {
        if (_busy ||
            _deleteItemAsync is null ||
            _index < 0 ||
            _index >= _items.Count)
        {
            return;
        }

        var confirmed = await DisplayAlert(
            Loc.T("avatar_history_title", "История аватаров"),
            Loc.T("avatar_delete_confirm",
                "Удалить этот аватар из истории? Отменить действие нельзя."),
            Loc.T("common_delete", "Удалить"),
            Loc.T("common_cancel", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        _busy = true;
        try
        {
            await _deleteItemAsync(_items[_index]);
            RemoveCurrentItem();
        }
        catch (Exception ex)
        {
            await DisplayAlert(
                Loc.T("common_error", "Ошибка"),
                ex.Message,
                Loc.T("common_ok", "OK"));
        }
        finally
        {
            _busy = false;
        }
    }

    private void RemoveCurrentItem()
    {
        if (_index < 0 || _index >= _items.Count)
        {
            return;
        }

        _items.RemoveAt(_index);
        _bytes.RemoveAt(_index);
        _sources.RemoveAt(_index);
        RebuildThumbs();
        if (_items.Count == 0)
        {
            _ = Navigation.PopAsync();
            return;
        }

        if (_index >= _items.Count)
        {
            _index = _items.Count - 1;
        }
        Show(_index);
    }

    private void ShowToast(string message)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        var cts = new CancellationTokenSource();
        _toastCts = cts;
        _toastLabel.Text = message;
        _toast.IsVisible = true;
        _ = HideToastAsync(cts);
    }

    private async Task HideToastAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(2200, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (ReferenceEquals(_toastCts, cts))
            {
                _toast.IsVisible = false;
            }
        });
    }

    private static (string Extension, string ContentType) DescribeImage(byte[] data)
    {
        if (data.Length >= 8 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            return ("png", "image/png");
        }

        if (data.Length >= 6 &&
            data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46)
        {
            return ("gif", "image/gif");
        }

        if (data.Length >= 12 &&
            data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
            data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
        {
            return ("webp", "image/webp");
        }

        return ("jpg", "image/jpeg");
    }
}
