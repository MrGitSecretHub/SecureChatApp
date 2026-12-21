using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Форма создания пространства: название, тип, описание и участники.</summary>
public sealed class SpaceCreatePage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly bool _groupOnly;

    private readonly Entry _name = new() { Placeholder = Loc.T("rs_019", "Название") };
    private readonly Entry _description = new()
    {
        Placeholder = Loc.T("rs_069", "Коротко о пространстве (необязательно)")
    };
    private readonly Picker _type = new()
    {
        Title = Loc.T("dg_072", "Тип пространства")
    };
    private readonly Entry _members = new()
    {
        Placeholder = Loc.T("group_members", "Логины участников через запятую")
    };
    private readonly Switch _isPublic = new();
    private readonly Button _create = new() { Text = Loc.T("rs_149", "Создать") };

    public SpaceCreatePage(bool groupOnly = false)
    {
        _groupOnly = groupOnly;
        Title = groupOnly
            ? Loc.T("group_create", "Создать группу")
            : Loc.T("rs_109", "Новое пространство");
        BackgroundColor = Res("PageBackground", Colors.Black);

        _type.TextColor = Res("TextPrimary", Colors.White);
        _type.TitleColor = Res("TextMuted", Colors.Gray);
        _type.BackgroundColor = Res("SurfaceAlt", Colors.DimGray);

        var types = new[]
        {
            (SpaceTypes.Group, Loc.T("dg_094", "Группа — общий чат")),
            (SpaceTypes.Channel, Loc.T("dg_095", "Канал — объявления")),
            (SpaceTypes.Forum, Loc.T("dg_096", "Форум — темы")),
            (SpaceTypes.Community, Loc.T("dg_093", "Сообщество"))
        };
        foreach (var (_, label) in types) _type.Items.Add(label);
        _type.SelectedIndex = 0;
        if (groupOnly) _type.IsEnabled = false;

        _create.Style = AppStyle("PrimaryButton");
        _create.ImageSource = "icon_plus_white.png";
        _create.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8);
        _create.HeightRequest = 46;
        _create.Clicked += OnCreateClicked;

        var hint = new Label
        {
            Text = Loc.T("space_create_hint", "Пространство шифруется общим ключом. Участники добавляются по логину."),
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        };
        hint.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var iconTile = new Border
        {
            Style = AppStyle("IconTile"),
            WidthRequest = 48,
            HeightRequest = 48,
            Padding = 11,
            HorizontalOptions = LayoutOptions.Start,
            Content = new Image
            {
                Source = SpaceAvatar.IconSourceFor(groupOnly ? SpaceTypes.Group : SpaceTypes.Community),
                WidthRequest = 24,
                HeightRequest = 24
            }
        };

        var infoCard = Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children = { iconTile, hint }
        });

        var mainCard = Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                FieldLabel(Loc.T("rs_019", "Название")),
                _name,
                FieldLabel(Loc.T("dg_072", "Тип пространства")),
                _type,
                FieldLabel(Loc.T("rs_069", "Описание")),
                _description
            }
        });

        var membersCard = Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                FieldLabel(Loc.T("group_members", "Логины участников через запятую")),
                _members,
                BuildPublicRow()
            }
        });

        var content = new VerticalStackLayout
        {
            Spacing = 12,
            Padding = new Thickness(16, 12, 16, 24),
            MaximumWidthRequest = 680,
            Children = { infoCard, mainCard, membersCard, _create }
        };

        Content = new ScrollView { Content = content };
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
            Margin = new Thickness(0, 4, 0, 0)
        };
        label.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        return label;
    }

    private View BuildPublicRow()
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Auto) },
            Margin = new Thickness(0, 6, 0, 0)
        };
        var label = new Label
        {
            Text = Loc.T("space_public", "Публичное пространство"),
            VerticalOptions = LayoutOptions.Center
        };
        label.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        row.Children.Add(label);
        row.Children.Add(_isPublic);
        Grid.SetColumn(_isPublic, 1);
        return row;
    }

    private async void OnCreateClicked(object? sender, EventArgs e)
    {
        var name = _name.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            await DisplayAlert(Loc.T("stories_error", "Ошибка"),
                Loc.T("rs_019", "Введите название"), "OK");
            return;
        }

        var type = _groupOnly
            ? SpaceTypes.Group
            : _type.SelectedIndex switch
            {
                1 => SpaceTypes.Channel,
                2 => SpaceTypes.Forum,
                3 => SpaceTypes.Community,
                _ => SpaceTypes.Group
            };

        var members = (_members.Text ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.TrimStart('@'))
            .ToList();

        _create.IsEnabled = false;
        try
        {
            var created = await _spaces.CreateAsync(
                name,
                type,
                _description.Text ?? string.Empty,
                _isPublic.IsToggled,
                members);

            if (created is null)
            {
                await DisplayAlert(Loc.T("common_error", "Ошибка"),
                    Loc.T("space_create_failed", "Не удалось создать пространство"), "OK");
                return;
            }

            await Navigation.PushAsync(new SpaceChatPage(
                created.Id, created.Name, created.Type, created.CanPost));
        }
        catch (Exception ex)
        {
            await DisplayAlert(Loc.T("common_error", "Ошибка"), ex.Message, "OK");
        }
        finally
        {
            _create.IsEnabled = true;
        }
    }
}
