using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Управление быстрыми ответами: добавить/удалить заготовки.</summary>
public sealed class QuickRepliesPage : ContentPage
{
    private readonly QuickRepliesService _replies = AppServices.Get<QuickRepliesService>();
    private readonly Entry _entry = new() { Placeholder = "Текст быстрого ответа" };
    private readonly VerticalStackLayout _list = new() { Spacing = 6 };

    public QuickRepliesPage()
    {
        Title = "Быстрые ответы";
        BackgroundColor = Res("PageBackground", Colors.Black);

        var add = new Button
        {
            Text = "Добавить",
            Style = AppStyle("PrimaryButton"),
            ImageSource = "icon_plus_white.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8),
            HeightRequest = 44
        };
        add.Clicked += OnAddClicked;

        var hint = new Label
        {
            Text = "Заготовки появляются в чате по кнопке меню",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        };
        hint.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var inputCard = new Border
        {
            Style = AppStyle("Card"),
            Padding = 12,
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children = { hint, _entry, add }
            }
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Padding = 16,
                MaximumWidthRequest = 680,
                Children = { inputCard, _list }
            }
        };
    }

    private static Style AppStyle(string key) =>
        (Style?)Application.Current?.Resources[key] ?? new Style(typeof(Button));

    private static Color Res(string key, Color fallback) =>
        (Color?)Application.Current?.Resources[key] ?? fallback;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async void OnAddClicked(object? sender, EventArgs e)
    {
        var text = _entry.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        await _replies.AddAsync(text);
        _entry.Text = string.Empty;
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _list.Clear();
        foreach (var item in await _replies.GetAllAsync())
        {
            var label = new Label
            {
                Text = item,
                FontSize = 14,
                VerticalOptions = LayoutOptions.Center,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            label.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            var remove = new Button
            {
                ImageSource = "icon_trash_light.png",
                WidthRequest = 36,
                HeightRequest = 36,
                Padding = 8,
                BackgroundColor = Colors.Transparent,
                MinimumWidthRequest = 36,
                MinimumHeightRequest = 36
            };
            remove.Clicked += async (_, _) =>
            {
                await _replies.RemoveAsync(item);
                await RefreshAsync();
            };
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new(GridLength.Star),
                    new(GridLength.Auto)
                },
                ColumnSpacing = 8
            };
            row.Children.Add(label);
            row.Children.Add(remove);
            Grid.SetColumn(remove, 1);
            _list.Add(new Border
            {
                Style = AppStyle("Card"),
                Padding = new Thickness(12, 8),
                Content = row
            });
        }
    }
}
