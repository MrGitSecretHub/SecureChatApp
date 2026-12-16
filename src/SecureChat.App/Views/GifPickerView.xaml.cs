using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>
/// Вкладка «GIF»: бесплатные наборы GIPHY (тренды, реакции, котики и т.д.)
/// плюс недавние GIF из переписки, если каталог недоступен.
/// </summary>
public partial class GifPickerView : ContentView
{
    public sealed class GifItem
    {
        /// <summary>Локальный GIF (повторная отправка из истории).</summary>
        public string MessageId { get; init; } = string.Empty;
        public required string FileName { get; init; }
        public required string ContentType { get; init; }
        public required byte[] Bytes { get; init; }
    }

    private const int Columns = 4;
    private readonly GiphyService _giphy = new();
    private readonly List<GifItem> _local = new();
    private Button? _activeSet;
    private int _loadVersion;

    public GifPickerView()
    {
        InitializeComponent();
        BuildSets();
        Loaded += (_, _) =>
        {
            if (_local.Count == 0 && Container.Children.Count == 0)
            {
                var first = GiphyService.Sets[0];
                _ = LoadSetAsync((Title: first.Title, Query: first.Query), null);
            }
        };
    }

    /// <summary>Нажали GIF — отправляем его в текущий чат.</summary>
    public event Action<GifItem>? GifPicked;

    /// <summary>Заполняет сетку недавних GIF (свежими вперёд).</summary>
    public void SetItems(IEnumerable<GifItem> items)
    {
        _local.Clear();
        _local.AddRange(items);
        if (_activeSet is null && Container.Children.Count == 0)
        {
            ShowLocal();
        }
    }

    private void BuildSets()
    {
        foreach (var (title, query, _) in GiphyService.Sets)
        {
            var button = new Button
            {
                Text = title,
                FontSize = 12,
                Padding = new Thickness(10, 4),
                CornerRadius = 12,
                BackgroundColor = Colors.Transparent,
                TextColor = (Color)Application.Current!.Resources["TextMuted"]
            };
            var set = (Title: title, Query: query);
            button.Clicked += (_, _) => _ = LoadSetAsync(set, button);
            SetsRow.Children.Add(button);
        }
    }

    private async Task LoadSetAsync((string Title, string Query) set, Button? button)
    {
        if (!GiphyService.HasApiKey)
        {
            Container.Children.Clear();
            StatusLabel.Text = Loc.T("gif_need_key",
                "Чтобы включить бесплатные наборы, вставьте ключ GIPHY в Настройки → Медиа.");
            StatusLabel.IsVisible = true;
            if (_local.Count > 0) ShowLocal();
            return;
        }

        if (button is not null)
        {
            if (_activeSet is not null)
            {
                _activeSet.TextColor = (Color)Application.Current!.Resources["TextMuted"];
                _activeSet.FontAttributes = FontAttributes.None;
            }
            _activeSet = button;
            button.TextColor = (Color)Application.Current!.Resources["Accent"];
            button.FontAttributes = FontAttributes.Bold;
        }

        var version = ++_loadVersion;
        StatusLabel.Text = Loc.T("gif_loading", "Загрузка GIF…");
        StatusLabel.IsVisible = true;
        Container.Children.Clear();

        IReadOnlyList<GiphyItem> items;
        try
        {
            items = await _giphy.GetGifsAsync(set.Query);
        }
        catch
        {
            items = Array.Empty<GiphyItem>();
        }

        if (version != _loadVersion) return;

        if (items.Count == 0)
        {
            if (_local.Count > 0)
            {
                ShowLocal();
                StatusLabel.Text = Loc.T("gif_offline_recent",
                    "Каталог недоступен — показаны недавние GIF.");
            }
            else
            {
                StatusLabel.Text = Loc.T("gif_offline",
                    "Не удалось загрузить GIF. Проверьте связь.");
            }
            StatusLabel.IsVisible = true;
            return;
        }

        StatusLabel.IsVisible = false;
        BuildRemoteGrid(items);
    }

    private void ShowLocal()
    {
        Container.Children.Clear();
        StatusLabel.IsVisible = _local.Count == 0;
        StatusLabel.Text = Loc.T("gif_empty", "Пока нет GIF. Откройте бесплатные наборы выше.");
        BuildGrid(_local.Select(item => new Cell(item.FileName, item.ContentType,
            () => item.Bytes, item)).ToList());
    }

    private void BuildRemoteGrid(IReadOnlyList<GiphyItem> items)
    {
        var cells = items.Select(item => new Cell(
            item.Title,
            item.ContentType,
            null,
            null,
            item)).ToList();
        BuildGrid(cells);
    }

    private void BuildGrid(IReadOnlyList<Cell> cells)
    {
        Container.Children.Clear();
        for (var start = 0; start < cells.Count; start += Columns)
        {
            var row = new HorizontalStackLayout { Spacing = 4 };
            foreach (var cell in cells.Skip(start).Take(Columns))
            {
                row.Children.Add(CreateCell(cell));
            }
            Container.Children.Add(row);
        }
    }

    private View CreateCell(Cell cell)
    {
        var image = new Image
        {
            Aspect = Aspect.AspectFill,
            WidthRequest = 86,
            HeightRequest = 64
        };

        if (cell.BytesProvider is not null)
        {
            image.Source = SafeImageSource.FromStream(() =>
                new MemoryStream(cell.BytesProvider()));
        }
        else if (cell.Remote is not null)
        {
            image.Source = cell.Remote.PreviewUrl;
        }

        var border = new Border
        {
            Padding = 0,
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle
            {
                CornerRadius = new Microsoft.Maui.CornerRadius(8)
            },
            Content = image
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => _ = SendCellAsync(border, cell);
        border.GestureRecognizers.Add(tap);
        return border;
    }

    private async Task SendCellAsync(Border border, Cell cell)
    {
        if (cell.Local is not null)
        {
            GifPicked?.Invoke(cell.Local);
            return;
        }

        if (cell.Remote is null) return;

        try
        {
            border.Opacity = 0.6;
            var bytes = await GiphyService.DownloadAsync(cell.Remote.FullUrl);
            if (bytes is null || bytes.Length == 0)
            {
                StatusLabel.Text = Loc.T("gif_too_large",
                    "GIF слишком большой — выберите другой.");
                StatusLabel.IsVisible = true;
                return;
            }

            var extension = cell.Remote.ContentType == "image/webp" ? ".webp" : ".gif";
            GifPicked?.Invoke(new GifItem
            {
                FileName = "giphy-" + cell.Remote.Id + extension,
                ContentType = cell.Remote.ContentType,
                Bytes = bytes
            });
        }
        finally
        {
            border.Opacity = 1;
        }
    }

    private sealed record Cell(
        string Title,
        string ContentType,
        Func<byte[]>? BytesProvider,
        GifItem? Local,
        GiphyItem? Remote = null);
}
