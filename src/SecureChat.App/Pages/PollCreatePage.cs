using SecureChat.App.Services;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>
/// Создание опроса или викторины: вопрос, от 2 до 10 вариантов, мультивыбор,
/// правильные ответы викторины и правило раскрытия результатов после голосования.
/// </summary>
public sealed class PollCreatePage : ContentPage
{
    private sealed class OptionRow
    {
        public required Grid View { get; init; }
        public required Entry Entry { get; init; }
        public required HorizontalStackLayout CorrectGroup { get; init; }
        public required CheckBox CorrectBox { get; init; }
        public required Label CorrectLabel { get; init; }
        public required Button RemoveButton { get; init; }
    }

    private readonly Entry _question = new() { MaxLength = PollLogic.MaxQuestionLength };
    private readonly List<OptionRow> _optionRows = new();
    private readonly VerticalStackLayout _optionsLayout = new() { Spacing = 8 };
    private readonly Switch _quizSwitch = new();
    private readonly Switch _multipleSwitch = new();
    private readonly Switch _revealSwitch = new() { IsToggled = true };
    private readonly Button _addButton = new();
    private bool _syncingCorrect;

    public event EventHandler<PollData>? PollCreated;

    public PollCreatePage()
    {
        Title = Loc.T("poll_create_title", "Новый опрос");
        BackgroundColor = (Color?)Application.Current?.Resources["PageBackground"] ?? Colors.Black;

        var accent = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue;
        _quizSwitch.OnColor = accent;
        _multipleSwitch.OnColor = accent;
        _revealSwitch.OnColor = accent;

        var layout = new VerticalStackLayout
        {
            Spacing = 10
        };

        layout.Add(FieldLabel(Loc.T("poll_question", "Вопрос")));
        _question.Placeholder = Loc.T("poll_question_hint", "Задайте вопрос");
        layout.Add(_question);

        _quizSwitch.Toggled += OnQuizToggled;
        _multipleSwitch.Toggled += OnMultipleToggled;
        layout.Add(CreateSwitchRow(Loc.T("poll_mode_quiz", "Викторина"), _quizSwitch));
        layout.Add(CreateSwitchRow(Loc.T("poll_multiple", "Несколько ответов"), _multipleSwitch));
        layout.Add(CreateSwitchRow(
            Loc.T("poll_reveal_after_vote", "Показывать результаты после голосования"),
            _revealSwitch));

        layout.Add(FieldLabel(Loc.T("poll_options", "Варианты")));
        layout.Add(_optionsLayout);

        _addButton.Text = Loc.T("poll_add_option", "Добавить вариант");
        _addButton.FontSize = 13;
        _addButton.HeightRequest = 38;
        _addButton.CornerRadius = 10;
        _addButton.BackgroundColor = Colors.Transparent;
        _addButton.SetDynamicResource(Button.TextColorProperty, "Accent");
        _addButton.Clicked += OnAddOptionClicked;
        layout.Add(_addButton);

        AddOptionRow();
        AddOptionRow();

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

    private static Grid CreateSwitchRow(string text, Switch toggle)
    {
        var label = new Label
        {
            Text = text,
            FontSize = 13,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        };
        label.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star), new(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        grid.Add(label, 0, 0);
        grid.Add(toggle, 1, 0);
        return grid;
    }

    private void AddOptionRow()
    {
        if (_optionRows.Count >= PollLogic.MaxOptions) return;

        var entry = new Entry
        {
            MaxLength = PollLogic.MaxOptionLength
        };

        var correctBox = new CheckBox
        {
            IsChecked = false,
            VerticalOptions = LayoutOptions.Center
        };
        if (Application.Current?.Resources["Accent"] is Color accent)
        {
            correctBox.Color = accent;
        }

        var correctLabel = new Label
        {
            Text = Loc.T("poll_correct_option", "Верный"),
            FontSize = 12,
            VerticalOptions = LayoutOptions.Center
        };
        correctLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var correctGroup = new HorizontalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            IsVisible = false,
            Children = { correctBox, correctLabel }
        };

        var remove = new Button
        {
            Text = "✕",
            FontSize = 14,
            WidthRequest = 36,
            HeightRequest = 36,
            Padding = 0,
            CornerRadius = 8,
            BackgroundColor = Colors.Transparent
        };
        remove.SetDynamicResource(Button.TextColorProperty, "Danger");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)
            },
            ColumnSpacing = 6
        };
        grid.Add(entry, 0, 0);
        grid.Add(correctGroup, 1, 0);
        grid.Add(remove, 2, 0);

        var row = new OptionRow
        {
            View = grid,
            Entry = entry,
            CorrectGroup = correctGroup,
            CorrectBox = correctBox,
            CorrectLabel = correctLabel,
            RemoveButton = remove
        };

        correctBox.CheckedChanged += (_, _) => OnCorrectChanged(row);
        remove.Clicked += (_, _) => RemoveOptionRow(row);

        _optionRows.Add(row);
        _optionsLayout.Children.Add(grid);
        RefreshOptionRows();
    }

    private void RemoveOptionRow(OptionRow row)
    {
        if (_optionRows.Count <= PollLogic.MinOptions) return;
        if (!_optionRows.Remove(row)) return;
        _optionsLayout.Children.Remove(row.View);
        RefreshOptionRows();
    }

    private void RefreshOptionRows()
    {
        var isQuiz = _quizSwitch.IsToggled;
        var canRemove = _optionRows.Count > PollLogic.MinOptions;
        for (var i = 0; i < _optionRows.Count; i++)
        {
            var row = _optionRows[i];
            row.Entry.Placeholder = string.Format(
                Loc.T("poll_option_hint", "Вариант {0}"), i + 1) +
                (i < PollLogic.MinOptions ? " *" : string.Empty);
            row.CorrectGroup.IsVisible = isQuiz;
            row.RemoveButton.IsVisible = canRemove;
            row.RemoveButton.IsEnabled = canRemove;
        }

        var canAdd = _optionRows.Count < PollLogic.MaxOptions;
        _addButton.IsEnabled = canAdd;
        _addButton.Opacity = canAdd ? 1 : 0.45;
    }

    private void OnAddOptionClicked(object? sender, EventArgs e) => AddOptionRow();

    private void OnQuizToggled(object? sender, ToggledEventArgs e) => RefreshOptionRows();

    private void OnMultipleToggled(object? sender, ToggledEventArgs e)
    {
        if (e.Value) return;

        // Одиночный ответ: правильным может быть только один вариант.
        _syncingCorrect = true;
        try
        {
            var keep = _optionRows.FirstOrDefault(row => row.CorrectBox.IsChecked == true);
            foreach (var row in _optionRows)
            {
                if (!ReferenceEquals(row, keep)) row.CorrectBox.IsChecked = false;
            }
        }
        finally
        {
            _syncingCorrect = false;
        }
    }

    private void OnCorrectChanged(OptionRow row)
    {
        if (_syncingCorrect) return;
        if (!_quizSwitch.IsToggled || _multipleSwitch.IsToggled) return;
        if (row.CorrectBox.IsChecked != true) return;

        // В викторине с одним ответом отмечаем только один правильный вариант.
        _syncingCorrect = true;
        try
        {
            foreach (var other in _optionRows)
            {
                if (!ReferenceEquals(other, row)) other.CorrectBox.IsChecked = false;
            }
        }
        finally
        {
            _syncingCorrect = false;
        }
    }

    private async void OnCreateClicked(object? sender, EventArgs e)
    {
        var isQuiz = _quizSwitch.IsToggled;
        var allowMultiple = _multipleSwitch.IsToggled;
        var question = _question.Text?.Trim() ?? string.Empty;

        // Пустые строки вариантов отбрасываем (компактно), чтобы добавленные,
        // но незаполненные поля не блокировали создание.
        var options = new List<string>();
        var correctIndexes = new List<int>();
        for (var i = 0; i < _optionRows.Count; i++)
        {
            var row = _optionRows[i];
            var option = row.Entry.Text?.Trim() ?? string.Empty;
            if (option.Length == 0) continue;

            var index = options.Count;
            options.Add(option);
            if (isQuiz && row.CorrectBox.IsChecked == true)
            {
                correctIndexes.Add(index);
            }
        }

        var data = new PollData
        {
            Id = Guid.NewGuid().ToString("N"),
            Question = question,
            Options = options,
            IsQuiz = isQuiz,
            AllowMultiple = allowMultiple,
            CorrectOptionIndexes = isQuiz ? correctIndexes : new List<int>(),
            RevealAfterVote = _revealSwitch.IsToggled
        };

        var errors = PollLogic.Validate(data);
        if (errors.Count > 0)
        {
            var message = string.Join(
                Environment.NewLine,
                errors.Select(DescribeError).Distinct(StringComparer.Ordinal));
            await DisplayAlert(
                Loc.T("poll_create_title", "Новый опрос"),
                message,
                "OK");
            return;
        }

        PollCreated?.Invoke(this, data);
        await Navigation.PopAsync();
    }

    private static string DescribeError(PollValidationError error) => error switch
    {
        PollValidationError.QuestionRequired => Loc.T("poll_need_question", "Введите вопрос."),
        PollValidationError.QuestionTooLong => string.Format(
            Loc.T("poll_question_too_long", "Вопрос слишком длинный (максимум {0} символов)."),
            PollLogic.MaxQuestionLength),
        PollValidationError.OptionsTooFew => Loc.T("poll_need_two", "Введите вопрос и минимум два варианта."),
        PollValidationError.OptionsTooMany => string.Format(
            Loc.T("poll_too_many_options", "Слишком много вариантов (максимум {0})."),
            PollLogic.MaxOptions),
        PollValidationError.OptionEmpty => Loc.T("poll_option_empty", "Варианты не должны быть пустыми."),
        PollValidationError.OptionTooLong => string.Format(
            Loc.T("poll_option_too_long", "Вариант слишком длинный (максимум {0} символов)."),
            PollLogic.MaxOptionLength),
        PollValidationError.QuizCorrectRequired => Loc.T("poll_quiz_need_correct", "Отметьте хотя бы один правильный ответ."),
        PollValidationError.QuizSingleCorrect => Loc.T(
            "poll_quiz_single_correct",
            "В викторине с одним ответом должен быть ровно один правильный вариант."),
        PollValidationError.QuizCorrectOutOfRange => Loc.T("poll_quiz_correct_invalid", "Некорректный правильный ответ."),
        _ => Loc.T("poll_invalid", "Проверьте параметры опроса.")
    };
}
