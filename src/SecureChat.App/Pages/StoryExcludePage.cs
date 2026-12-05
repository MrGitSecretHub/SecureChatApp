using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>Выбор людей, которые не увидят историю.</summary>
public sealed class StoryExcludePage : ContentPage
{
    private readonly ApiClient _api = AppServices.Get<ApiClient>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly Action<IReadOnlyList<string>> _onSave;
    private readonly Dictionary<string, CheckBox> _checks = new(StringComparer.OrdinalIgnoreCase);
    private readonly VerticalStackLayout _list = new() { Spacing = 4 };

    public StoryExcludePage(
        IReadOnlyCollection<string> excluded,
        Action<IReadOnlyList<string>> onSave)
    {
        _onSave = onSave;
        Title = Loc.T("stories_exclude_title", "Исключить людей");

        var save = new Button { Text = Loc.T("common_save", "Сохранить") };
        save.Clicked += OnSaveClicked;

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
                        Text = Loc.T("stories_exclude_hint", "Выбранные люди не увидят эту историю."),
                        LineBreakMode = LineBreakMode.WordWrap
                    },
                    _list,
                    save
                }
            }
        };

        _ = LoadAsync(excluded);
    }

    private async Task LoadAsync(IReadOnlyCollection<string> excluded)
    {
        try
        {
            var contacts = await _api.GetContactsAsync(
                _session.ServerUrl, _session.Token!);
            foreach (var contact in contacts)
            {
                var check = new CheckBox
                {
                    IsChecked = excluded.Contains(contact.Username),
                    Color = (Color)Application.Current!.Resources["Accent"]
                };
                _checks[contact.Username] = check;
                var row = new HorizontalStackLayout
                {
                    Spacing = 10,
                    Children =
                    {
                        check,
                        new Label
                        {
                            Text = "@" + contact.Username,
                            FontSize = 14,
                            VerticalOptions = LayoutOptions.Center
                        }
                    }
                };
                _list.Children.Add(row);
            }
        }
        catch (Exception ex)
        {
            _list.Children.Add(new Label { Text = ex.Message, FontSize = 12 });
        }
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        var selected = _checks
            .Where(pair => pair.Value.IsChecked)
            .Select(pair => pair.Key)
            .ToList();
        _onSave(selected);
        await Navigation.PopAsync();
    }
}
