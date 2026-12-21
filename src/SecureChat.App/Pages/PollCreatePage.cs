using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>Создание опроса: вопрос и до четырёх вариантов ответа.</summary>
public sealed class PollCreatePage : ContentPage
{
    private readonly Entry _question = new();
    private readonly List<Entry> _options = new();

    public event EventHandler<PollData>? PollCreated;

    public PollCreatePage()
    {
        Title = Loc.T("poll_create_title", "Новый опрос");
        BackgroundColor = (Color?)Application.Current?.Resources["PageBackground"] ?? Colors.Black;

        var layout = new VerticalStackLayout
        {
            Spacing = 10
        };

        layout.Add(FieldLabel(Loc.T("poll_question", "Вопрос")));
        _question.Placeholder = Loc.T("poll_question_hint", "Задайте вопрос");
        layout.Add(_question);

        layout.Add(FieldLabel(Loc.T("poll_options", "Варианты")));
        for (var i = 0; i < 4; i++)
        {
            var entry = new Entry
            {
                Placeholder = string.Format(
                    Loc.T("poll_option_hint", "Вариант {0}"), i + 1) +
                    (i < 2 ? " *" : string.Empty)
            };
            _options.Add(entry);
            layout.Add(entry);
        }

        var create = new Button
        {
            Text = Loc.T("poll_create", "Создать опрос"),
            ImageSource = "icon_poll_light.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8),
            HeightRequest = 46,
            Margin = new Thickness(0, 6, 0, 0)
        };
        create.SetDynamicResource(Button.BackgroundColorProperty, "Accent");
        create.SetDynamicResource(Button.TextColorProperty, "AccentText");
        create.CornerRadius = 14;
        create.Clicked += OnCreateClicked;
        layout.Add(create);

        var card = new Border
        {
            Style = (Style?)Application.Current?.Resources["Card"],
            Content = layout
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16,
                MaximumWidthRequest = 680,
                Children = { card }
            }
        };
    }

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

    private async void OnCreateClicked(object? sender, EventArgs e)
    {
        var question = _question.Text?.Trim() ?? string.Empty;
        var options = _options.Select(o => o.Text?.Trim() ?? string.Empty)
            .Where(o => !string.IsNullOrEmpty(o)).ToList();
        if (string.IsNullOrEmpty(question) || options.Count < 2)
        {
            await DisplayAlert(
                Loc.T("poll_create_title", "Новый опрос"),
                Loc.T("poll_need_two", "Введите вопрос и минимум два варианта."),
                "OK");
            return;
        }

        PollCreated?.Invoke(this, new PollData
        {
            Id = Guid.NewGuid().ToString("N"),
            Question = question,
            Options = options
        });
        await Navigation.PopAsync();
    }
}
