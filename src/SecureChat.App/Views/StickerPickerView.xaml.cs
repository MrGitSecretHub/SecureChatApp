using SecureChat.App.Services;
namespace SecureChat.App.Views;

/// <summary>
/// Вкладка «Стикеры» в стиле Telegram: крупные эмодзи-глифы (как большие
/// эмодзи в Telegram). В SecureChat наборы стикеров локальные и E2E: тап
/// отправляет сообщение Kind=Sticker с этим глифом, получатель рисует его
/// крупно. Внешние CDN-паки не используются — трафик не светится.
/// </summary>
public partial class StickerPickerView : ContentView
{
    private static readonly (string Title, string[] Glyphs)[] Categories =
    {
        (Loc.T("rs_071", "Лица"), new[]
        {
            "😂", "😍", "🥳", "😎", "🤯", "😱", "🤔", "😅", "🥹", "😭",
            "😡", "🤗", "😴", "🤡", "🫠", "🙃", "😏", "🥺"
        }),
        (Loc.T("rs_044", "Жесты"), new[]
        {
            "👍", "👎", "🙏", "👏", "💪", "🤝", "🖖", "✌️",
            "🤞", "🫶", "👌", "🤌", "☝️", "🫡"
        }),
        (Loc.T("rs_133", "Праздник и дела"), new[]
        {
            "🔥", "💥", "✨", "🎉", "🎁", "🏆", "🚀", "💎",
            "🍕", "🍺", "☕", "⚽", "🎮", "🎧", "🍀", "🌸"
        }),
        (Loc.T("rs_045", "Животные"), new[]
        {
            "🐶", "🐱", "🦊", "🐻", "🐼", "🐸", "🐵", "🦄",
            "🐙", "🦋", "🐢", "🐝", "🐷", "🐮", "🐹", "🦉"
        }),
        (Loc.T("rs_051", "Знаки"), new[]
        {
            "❤️", "💚", "💜", "💯", "⭐", "⚡", "❓", "❗",
            "✅", "❌", "🚩", "🎯", "🔒", "🔑", "💀", "👻"
        })
    };

    public StickerPickerView()
    {
        InitializeComponent();
        BuildCategories();
        BuildGiphySection();
        Loaded += (_, _) => _ = LoadGiphyAsync();
    }

    /// <summary>Нажали стикер — отправляем крупный глиф.</summary>
    public event Action<string>? StickerPicked;

    /// <summary>Выбран GIF-стикер GIPHY: отправляем как вложение.</summary>
    public event Action<StickerMedia>? StickerMediaPicked;

    public sealed record StickerMedia(string FileName, string ContentType, byte[] Bytes);

    private readonly GiphyService _giphy = new();
    private readonly VerticalStackLayout _giphyPanel = new() { Spacing = 4 };
    private bool _giphyLoaded;

    private void BuildGiphySection()
    {
        Container.Children.Add(new Label
        {
            Text = "GIF-стикеры (GIPHY)",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            TextColor = (Color)Application.Current!.Resources["TextMuted"],
            Margin = new Thickness(4, 10, 4, 0)
        });
        Container.Children.Add(_giphyPanel);
    }

    private async Task LoadGiphyAsync()
    {
        if (_giphyLoaded)
        {
            return;
        }
        _giphyLoaded = true;

        if (!GiphyService.HasApiKey)
        {
            _giphyPanel.Children.Add(new Label
            {
                Text = Loc.T("gif_need_key",
                    "Чтобы включить бесплатные наборы, вставьте ключ GIPHY в Настройки → Медиа."),
                FontSize = 11,
                TextColor = (Color)Application.Current!.Resources["TextMuted"],
                Margin = new Thickness(4, 2)
            });
            return;
        }

        IReadOnlyList<GiphyItem> stickers;
        try
        {
            stickers = await _giphy.GetStickersAsync(string.Empty);
        }
        catch
        {
            stickers = Array.Empty<GiphyItem>();
        }

        if (stickers.Count == 0)
        {
            _giphyPanel.Children.Add(new Label
            {
                Text = Loc.T("stickers_giphy_offline", "Не удалось загрузить стикеры. Проверьте связь."),
                FontSize = 11,
                TextColor = (Color)Application.Current!.Resources["TextMuted"],
                Margin = new Thickness(4, 2)
            });
            return;
        }

        const int columns = 5;
        for (var start = 0; start < stickers.Count; start += columns)
        {
            var row = new HorizontalStackLayout { Spacing = 4 };
            foreach (var sticker in stickers.Skip(start).Take(columns))
            {
                row.Children.Add(CreateGiphyCell(sticker));
            }
            _giphyPanel.Children.Add(row);
        }
    }

    private View CreateGiphyCell(GiphyItem sticker)
    {
        var image = new Image
        {
            Source = sticker.PreviewUrl,
            Aspect = Aspect.AspectFit,
            WidthRequest = 68,
            HeightRequest = 68
        };

        var border = new Border
        {
            Padding = 2,
            StrokeThickness = 0,
            Content = image
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => _ = SendGiphyStickerAsync(border, sticker);
        border.GestureRecognizers.Add(tap);
        return border;
    }

    private async Task SendGiphyStickerAsync(Border border, GiphyItem sticker)
    {
        try
        {
            border.Opacity = 0.6;
            var bytes = await GiphyService.DownloadAsync(sticker.FullUrl);
            if (bytes is null || bytes.Length == 0)
            {
                return;
            }

            var extension = sticker.ContentType == "image/webp" ? ".webp" : ".gif";
            StickerMediaPicked?.Invoke(new StickerMedia(
                "giphy-sticker-" + sticker.Id + extension,
                sticker.ContentType,
                bytes));
        }
        finally
        {
            border.Opacity = 1;
        }
    }

    private void BuildCategories()
    {
        foreach (var (title, glyphs) in Categories)
        {
            Container.Children.Add(new Label
            {
                Text = title,
                FontSize = 12,
                TextColor = (Color)Application.Current!.Resources["TextMuted"],
                Margin = new Thickness(4, 6, 4, 0)
            });

            for (var start = 0; start < glyphs.Length; start += 6)
            {
                var row = new HorizontalStackLayout { Spacing = 2 };

                foreach (var glyph in glyphs.Skip(start).Take(6))
                {
                    var tile = new Label
                    {
                        Text = glyph,
                        FontSize = 30,
                        Padding = new Thickness(10, 6),
                        VerticalOptions = LayoutOptions.Center
                    };

                    tile.GestureRecognizers.Add(new TapGestureRecognizer
                    {
                        Command = new Command<string>(picked => StickerPicked?.Invoke(picked)),
                        CommandParameter = glyph
                    });

                    row.Children.Add(tile);
                }

                Container.Children.Add(row);
            }
        }
    }
}
