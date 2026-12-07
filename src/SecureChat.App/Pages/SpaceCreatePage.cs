using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Полноценная форма создания пространства вместо цепочки окон.</summary>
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
        Title = Loc.T("dg_072", "Тип пространства"),
        TextColor = (Color)Application.Current!.Resources["TextPrimary"],
        TitleColor = (Color)Application.Current!.Resources["TextMuted"],
        BackgroundColor = (Color)Application.Current!.Resources["SurfaceAlt"]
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

        var types = new[]
        {
            (SpaceTypes.Group, Loc.T("dg_094", "👥 Группа — общий чат")),
            (SpaceTypes.Channel, Loc.T("dg_095", "📢 Канал — объявления")),
            (SpaceTypes.Forum, Loc.T("dg_096", "🧵 Форум — темы")),
            (SpaceTypes.Community, Loc.T("dg_093", "🌐 Сообщество"))
        };
        foreach (var (_, label) in types) _type.Items.Add(label);
        _type.SelectedIndex = 0;
        if (groupOnly) _type.IsEnabled = false;

        _create.Clicked += OnCreateClicked;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Padding = 20,
                Children =
                {
                    new Label
                    {
                        Text = Loc.T("space_create_hint", "Пространство шифруется общим ключом. Участники добавляются по логину."),
                        FontSize = 12,
                        TextColor = (Color)Application.Current!.Resources["TextMuted"],
                        LineBreakMode = LineBreakMode.WordWrap
                    },
                    new Label { Text = Loc.T("rs_019", "Название") },
                    _name,
                    new Label { Text = Loc.T("dg_072", "Тип пространства") },
                    _type,
                    new Label { Text = Loc.T("rs_069", "Описание") },
                    _description,
                    new Label { Text = Loc.T("group_members", "Логины участников через запятую") },
                    _members,
                    BuildPublicRow(),
                    _create
                }
            }
        };
    }

    private View BuildPublicRow()
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) }
        };
        row.Children.Add(new Label
        {
            Text = Loc.T("space_public", "Публичное пространство"),
            VerticalOptions = LayoutOptions.Center
        });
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

            if (string.Equals(type, SpaceTypes.Group, StringComparison.OrdinalIgnoreCase))
            {
                await Navigation.PushAsync(new GroupChatPage(created));
            }
            else
            {
                await Navigation.PushAsync(new SpaceChatPage(
                    created.Id, created.Name, created.Type, created.CanPost));
            }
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
