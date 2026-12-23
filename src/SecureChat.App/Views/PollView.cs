using SecureChat.App.Services;
using SecureChat.Core.Contracts;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace SecureChat.App.Views;

/// <summary>Вариант ответа в опросе или викторине.</summary>
public sealed class PollOptionVm : INotifyPropertyChanged
{
    private int _votes;
    private bool _selected;
    private bool _isCorrectAnswer;
    private bool _isRevealedCorrect;
    private bool _isRevealedWrong;
    private int _totalVotes;
    private readonly List<string> _voters = new();

    public PollOptionVm(string text, Action<int> onVote, int index)
    {
        Text = text;
        VoteCommand = new Command(() => onVote(index));
    }

    public string Text { get; }
    public ICommand VoteCommand { get; }

    public int Votes
    {
        get => _votes;
        set
        {
            if (_votes == value) return;
            _votes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Percent));
            OnPropertyChanged(nameof(PercentText));
        }
    }

    /// <summary>Вариант выбран текущим пользователем (подсветка выбора).</summary>
    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Правильный ответ викторины (по данным опроса, без учёта раскрытия).</summary>
    public bool IsCorrectAnswer
    {
        get => _isCorrectAnswer;
        private set
        {
            if (_isCorrectAnswer == value) return;
            _isCorrectAnswer = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Показывать зелёную галочку правильного ответа (после раскрытия).</summary>
    public bool IsRevealedCorrect
    {
        get => _isRevealedCorrect;
        private set
        {
            if (_isRevealedCorrect == value) return;
            _isRevealedCorrect = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MarkText));
        }
    }

    /// <summary>Показывать красный крестик выбранного неправильного ответа (после раскрытия).</summary>
    public bool IsRevealedWrong
    {
        get => _isRevealedWrong;
        private set
        {
            if (_isRevealedWrong == value) return;
            _isRevealedWrong = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MarkText));
        }
    }

    /// <summary>Метка результата викторины: ✓ / ✗ / пусто.</summary>
    public string MarkText => _isRevealedCorrect ? "✓" : _isRevealedWrong ? "✗" : string.Empty;

    public IReadOnlyList<string> Voters => _voters;

    /// <summary>Процент от уникальных проголосовавших (не превышает 100%).</summary>
    public double Percent => TotalVotes <= 0 ? 0 : Math.Round(Votes * 100.0 / TotalVotes, 1);
    public string PercentText => $"{Percent:0}%";

    /// <summary>Число уникальных проголосовавших (знаменатель процентов).</summary>
    public int TotalVotes
    {
        get => _totalVotes;
        set
        {
            if (_totalVotes == value) return;
            _totalVotes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Percent));
            OnPropertyChanged(nameof(PercentText));
        }
    }

    /// <summary>Совместимый метод: задаёт список проголосовавших (уникальные имена).</summary>
    public void SetVoters(IEnumerable<string> names)
    {
        _voters.Clear();
        _voters.AddRange(names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase));
        Votes = _voters.Count;
    }

    /// <summary>Обновляет список проголосовавших и общий знаменатель из общего подсчёта.</summary>
    public void UpdateTally(IReadOnlyList<string> voters, int totalVoters)
    {
        _voters.Clear();
        foreach (var name in voters)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!_voters.Contains(name, StringComparer.OrdinalIgnoreCase)) _voters.Add(name);
        }

        var votes = _voters.Count;
        if (_votes != votes)
        {
            _votes = votes;
            OnPropertyChanged(nameof(Votes));
            OnPropertyChanged(nameof(Percent));
            OnPropertyChanged(nameof(PercentText));
        }

        TotalVotes = totalVoters;
    }

    public void SetVisualState(bool selected, bool isCorrectAnswer, bool revealedCorrect, bool revealedWrong)
    {
        IsSelected = selected;
        IsCorrectAnswer = isCorrectAnswer;
        IsRevealedCorrect = revealedCorrect;
        IsRevealedWrong = revealedWrong;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Refresh()
    {
        OnPropertyChanged(nameof(Votes));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(IsSelected));
        OnPropertyChanged(nameof(TotalVotes));
        OnPropertyChanged(nameof(MarkText));
    }
}

/// <summary>
/// Модель опроса/викторины для отображения в пузыре. Хранит по одному снимку
/// выбранных вариантов на участника (имя без учёта регистра), поэтому повторный
/// голос заменяет предыдущий, а проценты считаются от уникальных участников.
/// </summary>
public sealed class PollVm : INotifyPropertyChanged
{
    private readonly PollData _data;
    private readonly Action<IReadOnlyList<int>> _onVote;
    private readonly Dictionary<string, int[]> _votesByVoter = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _myIndexes = new();
    private readonly HashSet<int> _pendingSelection = new();
    private int _totalVotes;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Любое изменение подсчёта, выбора или раскрытия результатов.</summary>
    public event EventHandler? Changed;

    public PollVm(
        PollData data,
        Action<IReadOnlyList<int>> onVote,
        string? creator = null,
        bool canSeeVoters = false)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _onVote = onVote ?? throw new ArgumentNullException(nameof(onVote));
        Id = data.Id;
        Question = data.Question;
        Creator = string.IsNullOrWhiteSpace(creator) ? null : creator.Trim().TrimStart('@');
        CanSeeVoters = canSeeVoters;
        var list = data.Options ?? new List<string>();
        Options = new ObservableCollection<PollOptionVm>(
            list.Select((text, i) => new PollOptionVm(text, HandleOptionTap, i)));
        RebuildTally(notify: false);
    }

    public string Id { get; }
    public string Question { get; }

    /// <summary>Логин автора опроса (без @).</summary>
    public string? Creator { get; }

    public string CreatorText => string.IsNullOrWhiteSpace(Creator)
        ? string.Empty
        : string.Format(Loc.T("poll_created_by", "Опрос создал {0}"), "@" + Creator);

    public bool HasCreator => !string.IsNullOrWhiteSpace(Creator);

    /// <summary>Автор опроса: видит итоги, правильные ответы и кто голосовал.</summary>
    public bool CanSeeVoters { get; }
    public bool IsCreator => CanSeeVoters;

    public bool IsQuiz => _data.IsQuiz;
    public bool AllowMultiple => _data.AllowMultiple;
    public bool RevealAfterVote => _data.RevealAfterVote;

    public ObservableCollection<PollOptionVm> Options { get; }

    /// <summary>Число уникальных участников (знаменатель процентов).</summary>
    public int TotalVotes => _totalVotes;
    public string TotalVotesText => string.Format(Loc.T("poll_votes", "{0} votes"), TotalVotes);

    /// <summary>Есть ли у текущего пользователя отправленный голос.</summary>
    public bool HasVoted => _myIndexes.Count > 0;

    /// <summary>Сохранённый выбор текущего пользователя (для отката при ошибке отправки).</summary>
    public IReadOnlyList<int> MySelection => _myIndexes.OrderBy(index => index).ToArray();

    /// <summary>Редактируемый выбор для мультивыбора (до нажатия «Голосовать»).</summary>
    public IReadOnlyList<int> PendingSelection => _pendingSelection.OrderBy(index => index).ToArray();

    /// <summary>Кнопка «Голосовать»/«Изменить голос» активна при непустом выборе.</summary>
    public bool CanSubmitSelection => AllowMultiple && _pendingSelection.Count > 0;

    public string VoteButtonText => HasVoted
        ? Loc.T("poll_change_vote", "Изменить голос")
        : Loc.T("poll_vote", "Голосовать");

    /// <summary>Показывать ли результаты (проценты/полосы/правильные ответы).</summary>
    public bool IsRevealed => PollLogic.ShouldRevealResults(_data, CanSeeVoters, HasVoted);
    public bool ResultsVisible => IsRevealed;

    public QuizGrade MyQuizGrade => IsQuiz
        ? PollLogic.GradeQuiz(_data, _myIndexes)
        : QuizGrade.NotQuiz;

    public bool HasQuizResult => IsQuiz && IsRevealed && HasVoted &&
        MyQuizGrade is QuizGrade.Correct or QuizGrade.Incorrect;

    public bool QuizResultIsCorrect => HasQuizResult && MyQuizGrade == QuizGrade.Correct;

    public string QuizResultText
    {
        get
        {
            if (!HasQuizResult) return string.Empty;
            return QuizResultIsCorrect
                ? Loc.T("poll_quiz_correct", "Верно!")
                : Loc.T("poll_quiz_incorrect", "Неверно");
        }
    }

    /// <summary>Тап по варианту: мультивыбор переключает локальный выбор, одиночный — сразу отправляет.</summary>
    public void HandleOptionTap(int index)
    {
        if (index < 0 || index >= Options.Count) return;
        if (AllowMultiple)
        {
            if (!_pendingSelection.Remove(index)) _pendingSelection.Add(index);
            UpdateOptionStates();
            NotifySelectionChanged();
            return;
        }

        _onVote(new[] { index });
    }

    /// <summary>Отправляет накопленный выбор мультивыбора одним снимком.</summary>
    public void SubmitPending()
    {
        if (!AllowMultiple || _pendingSelection.Count == 0) return;
        var snapshot = _pendingSelection.OrderBy(index => index).ToArray();
        _onVote(snapshot);
    }

    /// <summary>Учесть голос (совместимость с одиночным вызовом).</summary>
    public void ApplyVote(int optionIndex, string? voter, bool mine) =>
        ApplyVote(new[] { optionIndex }, voter, mine);

    /// <summary>
    /// Учесть голос участника: снимок выбранных индексов заменяет его предыдущий голос.
    /// Пустой снимок снимает голос. Индексы вне диапазона отбрасываются.
    /// </summary>
    public void ApplyVote(IReadOnlyList<int>? indexes, string? voter, bool mine)
    {
        var key = string.IsNullOrWhiteSpace(voter) ? "?" : voter.Trim();
        var normalized = PollLogic.NormalizeIndexes(indexes, Options.Count);

        if (normalized.Count == 0) _votesByVoter.Remove(key);
        else _votesByVoter[key] = normalized.ToArray();

        if (mine)
        {
            _myIndexes.Clear();
            foreach (var index in normalized) _myIndexes.Add(index);
            _pendingSelection.Clear();
            foreach (var index in normalized) _pendingSelection.Add(index);
        }

        RebuildTally(notify: true);
    }

    private void RebuildTally(bool notify)
    {
        var votes = _votesByVoter.Select(pair => (pair.Key, (IEnumerable<int>)pair.Value));
        var tally = PollLogic.Tally(Options.Count, votes);
        _totalVotes = tally.VoterCount;

        for (var i = 0; i < Options.Count; i++)
        {
            Options[i].UpdateTally(tally.VotersByOption[i], _totalVotes);
        }

        UpdateOptionStates();

        if (!notify) return;
        OnPropertyChanged(nameof(TotalVotes));
        OnPropertyChanged(nameof(TotalVotesText));
        OnPropertyChanged(nameof(HasVoted));
        OnPropertyChanged(nameof(MySelection));
        OnPropertyChanged(nameof(PendingSelection));
        OnPropertyChanged(nameof(CanSubmitSelection));
        OnPropertyChanged(nameof(VoteButtonText));
        OnPropertyChanged(nameof(IsRevealed));
        OnPropertyChanged(nameof(ResultsVisible));
        OnPropertyChanged(nameof(MyQuizGrade));
        OnPropertyChanged(nameof(HasQuizResult));
        OnPropertyChanged(nameof(QuizResultIsCorrect));
        OnPropertyChanged(nameof(QuizResultText));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(PendingSelection));
        OnPropertyChanged(nameof(CanSubmitSelection));
        OnPropertyChanged(nameof(HasVoted));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateOptionStates()
    {
        var revealed = IsRevealed;
        for (var i = 0; i < Options.Count; i++)
        {
            var selected = _pendingSelection.Contains(i);
            var correct = IsQuiz && PollLogic.IsCorrectOption(_data, i);
            var revealedCorrect = IsQuiz && revealed && correct;
            // Красный крестик — только на фактически отправленном неправильном выборе,
            // чтобы оценка совпадала с итогом викторины даже во время редактирования.
            var revealedWrong = IsQuiz && revealed && !correct && _myIndexes.Contains(i);
            Options[i].SetVisualState(selected, correct, revealedCorrect, revealedWrong);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Пузырь опроса/викторины: вопрос, варианты, проценты и голосование.
/// Одиночный выбор отправляется тапом по варианту; мультивыбор — кнопкой
/// «Голосовать»/«Изменить голос». У викторины после раскрытия ответы помечаются
/// ✓/✗, а участник видит итог «Верно»/«Неверно».
/// </summary>
public sealed class PollView : ContentView
{
    public static readonly BindableProperty PollProperty =
        BindableProperty.Create(nameof(Poll), typeof(PollVm), typeof(PollView), null,
            propertyChanged: (b, _, _) => ((PollView)b).Build());

    public PollVm? Poll
    {
        get => (PollVm?)GetValue(PollProperty);
        set => SetValue(PollProperty, value);
    }

    private PollVm? _subscribed;

    private static Color Res(string key, Color fallback)
    {
        var resources = Application.Current?.Resources;
        return resources is not null && resources.TryGetValue(key, out var value) && value is Color color
            ? color
            : fallback;
    }

    private void OnPollChanged(object? sender, EventArgs e) => Build();

    private void Build()
    {
        if (_subscribed is not null)
        {
            _subscribed.Changed -= OnPollChanged;
            _subscribed = null;
        }

        var poll = Poll;
        if (poll is null)
        {
            Content = null;
            return;
        }

        _subscribed = poll;
        poll.Changed += OnPollChanged;

        var textPrimary = Res("TextPrimary", Colors.White);
        var textMuted = Res("TextMuted", Colors.Gray);
        var accent = Res("Accent", Colors.CornflowerBlue);
        var accentText = Res("AccentText", Colors.White);
        var surfaceAlt = Res("SurfaceAlt", Color.FromArgb("#202B38"));
        var success = Res("Success", Color.FromArgb("#22C55E"));
        var danger = Res("Danger", Color.FromArgb("#F87171"));

        var root = new VerticalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.Fill,
            MinimumWidthRequest = 240
        };

        root.Add(new Label
        {
            Text = poll.Question,
            FontAttributes = FontAttributes.Bold,
            FontSize = 14,
            TextColor = textPrimary
        });

        if (poll.HasCreator)
        {
            root.Add(new Label
            {
                Text = poll.CreatorText,
                FontSize = 11,
                TextColor = textMuted
            });
        }

        if (poll.IsQuiz || poll.AllowMultiple)
        {
            var badge = poll.IsQuiz
                ? poll.AllowMultiple
                    ? Loc.T("poll_quiz_multi_badge", "Викторина · несколько ответов")
                    : Loc.T("poll_quiz_badge", "Викторина")
                : Loc.T("poll_multi_badge", "Несколько ответов");
            root.Add(new Label
            {
                Text = badge,
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                TextColor = accent
            });
        }

        var revealed = poll.IsRevealed;

        foreach (var option in poll.Options)
        {
            var selected = option.IsSelected;
            var correctShown = option.IsRevealedCorrect;
            var wrongShown = option.IsRevealedWrong;

            Color background;
            Color textColor;
            Color borderColor;
            if (correctShown)
            {
                background = success.WithAlpha(0.22f);
                borderColor = success;
                textColor = success;
            }
            else if (wrongShown)
            {
                background = danger.WithAlpha(0.22f);
                borderColor = danger;
                textColor = danger;
            }
            else if (selected)
            {
                background = accent.WithAlpha(0.22f);
                borderColor = accent;
                textColor = textPrimary;
            }
            else
            {
                background = surfaceAlt.WithAlpha(0.45f);
                borderColor = Colors.Transparent;
                textColor = textPrimary;
            }

            var voteText = option.Text + (option.MarkText.Length > 0 ? "  " + option.MarkText : string.Empty);
            var voteButton = new Button
            {
                Text = voteText,
                FontSize = 13,
                BackgroundColor = background,
                TextColor = textColor,
                BorderColor = borderColor,
                BorderWidth = selected || correctShown || wrongShown ? 1 : 0,
                CornerRadius = 8,
                HorizontalOptions = LayoutOptions.Fill,
                LineBreakMode = LineBreakMode.WordWrap,
                Padding = new Thickness(10, 6),
                Command = option.VoteCommand
            };

            var percentButton = new Button
            {
                Text = option.PercentText,
                IsVisible = revealed,
                FontSize = 11,
                BackgroundColor = Colors.Transparent,
                TextColor = textMuted,
                HorizontalOptions = LayoutOptions.End,
                WidthRequest = 48,
                Padding = 0,
                Command = new Command(() => ShowVoters(option))
            };

            var outer = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Auto) },
                RowDefinitions = new RowDefinitionCollection { new(GridLength.Auto), new(GridLength.Auto) },
                ColumnSpacing = 6,
                RowSpacing = 2,
                HorizontalOptions = LayoutOptions.Fill,
                MinimumWidthRequest = 240
            };
            outer.Add(voteButton, 0, 0);
            outer.Add(percentButton, 1, 0);

            if (revealed)
            {
                var bar = new ProgressBar
                {
                    ProgressColor = accent,
                    BackgroundColor = surfaceAlt,
                    HorizontalOptions = LayoutOptions.Fill,
                    Progress = Math.Clamp(option.Percent / 100.0, 0, 1)
                };
                outer.Add(bar, 0, 1);
                Grid.SetColumnSpan(bar, 2);
            }

            root.Add(outer);
        }

        if (poll.AllowMultiple)
        {
            var submit = new Button
            {
                Text = poll.VoteButtonText,
                IsEnabled = poll.CanSubmitSelection,
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                HeightRequest = 38,
                CornerRadius = 10,
                BackgroundColor = accent,
                TextColor = accentText,
                HorizontalOptions = LayoutOptions.Fill,
                Margin = new Thickness(0, 2, 0, 0)
            };
            submit.Clicked += (_, _) => poll.SubmitPending();
            root.Add(submit);
        }

        if (poll.HasQuizResult)
        {
            root.Add(new Label
            {
                Text = poll.QuizResultText,
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                TextColor = poll.QuizResultIsCorrect ? success : danger
            });
        }
        else if (!revealed)
        {
            var hint = poll.RevealAfterVote
                ? Loc.T("poll_vote_to_see", "Проголосуйте, чтобы увидеть результаты.")
                : Loc.T("poll_results_hidden", "Результаты видит только автор опроса.");
            root.Add(new Label
            {
                Text = hint,
                FontSize = 11,
                TextColor = textMuted
            });
        }

        var votesLabel = new Label
        {
            Text = poll.TotalVotesText,
            FontSize = 11,
            TextColor = textMuted
        };
        var votesTap = new TapGestureRecognizer();
        votesTap.Tapped += (_, _) => ShowAllVoters();
        votesLabel.GestureRecognizers.Add(votesTap);
        root.Add(votesLabel);

        Content = root;
    }

    private async void ShowVoters(PollOptionVm option)
    {
        var page = Application.Current?.Windows.LastOrDefault()?.Page;
        if (page is null) return;
        if (Poll?.CanSeeVoters != true)
        {
            await page.DisplayAlert(
                Loc.T("poll_title", "Опрос"),
                Loc.T("poll_voters_private", "Кто голосовал, видит только автор опроса."),
                "OK");
            return;
        }

        var names = option.Voters.Count == 0
            ? new[] { Loc.T("poll_no_votes", "Пока нет голосов") }
            : option.Voters.ToArray();
        await page.DisplayActionSheet(option.Text, Loc.T("common_cancel", "Отмена"), null, names);
    }

    /// <summary>Создатель опроса видит, кто и как проголосовал.</summary>
    private async void ShowAllVoters()
    {
        var page = Application.Current?.Windows.LastOrDefault()?.Page;
        var poll = Poll;
        if (page is null || poll is null) return;

        if (!poll.CanSeeVoters)
        {
            await page.DisplayAlert(
                Loc.T("poll_title", "Опрос"),
                Loc.T("poll_voters_private", "Кто голосовал, видит только автор опроса."),
                "OK");
            return;
        }

        var lines = poll.Options
            .Where(option => option.Voters.Count > 0)
            .Select(option => $"{option.Text}: {string.Join(", ", option.Voters)}")
            .ToList();

        var text = lines.Count == 0
            ? Loc.T("poll_no_votes", "Пока нет голосов")
            : string.Join(Environment.NewLine, lines);
        await page.DisplayAlert(poll.Question, text, "OK");
    }
}
