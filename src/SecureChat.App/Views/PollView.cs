using SecureChat.App.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace SecureChat.App.Views;

/// <summary>Вариант ответа в опросе.</summary>
public sealed class PollOptionVm : INotifyPropertyChanged
{
    private int _votes;
    private bool _selected;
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
        set { if (_votes != value) { _votes = value; OnPropertyChanged(); OnPropertyChanged(nameof(Percent)); OnPropertyChanged(nameof(PercentText)); } }
    }

    public bool IsSelected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; OnPropertyChanged(); } }
    }

    public IReadOnlyList<string> Voters => _voters;

    public double Percent => TotalVotes == 0 ? 0 : Math.Round(Votes * 100.0 / TotalVotes, 1);
    public string PercentText => $"{Percent:0}%";
    public int TotalVotes { get; set; }

    public void SetVoters(IEnumerable<string> names)
    {
        _voters.Clear();
        _voters.AddRange(names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase));
        Votes = _voters.Count;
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
    }
}

/// <summary>Модель опроса для отображения в пузыре.</summary>
public sealed class PollVm : INotifyPropertyChanged
{
    private readonly Dictionary<string, int> _votesByVoter = new(StringComparer.OrdinalIgnoreCase);

    public event PropertyChangedEventHandler? PropertyChanged;

    public PollVm(
        string id,
        string question,
        IEnumerable<string> options,
        Action<int> onVote,
        string? creator = null,
        bool canSeeVoters = false)
    {
        Id = id;
        Question = question;
        Creator = string.IsNullOrWhiteSpace(creator) ? null : creator.Trim().TrimStart('@');
        CanSeeVoters = canSeeVoters;
        var list = options.ToList();
        Options = new ObservableCollection<PollOptionVm>(
            list.Select((text, i) => new PollOptionVm(text, onVote, i)));
    }

    public string Id { get; }
    public string Question { get; }

    /// <summary>Логин автора опроса (без @).</summary>
    public string? Creator { get; }

    public string CreatorText => string.IsNullOrWhiteSpace(Creator)
        ? string.Empty
        : string.Format(Loc.T("poll_created_by", "Опрос создал {0}"), "@" + Creator);

    public bool HasCreator => !string.IsNullOrWhiteSpace(Creator);

    /// <summary>Кто голосовал, видит только автор опроса.</summary>
    public bool CanSeeVoters { get; }
    public ObservableCollection<PollOptionVm> Options { get; }
    public int TotalVotes => Options.Sum(o => o.Votes);
    public string TotalVotesText => string.Format(Loc.T("poll_votes", "{0} votes"), TotalVotes);

    /// <summary>Учесть голос. Имя исключает повторный голос того же участника.</summary>
    public void ApplyVote(int optionIndex, string? voter, bool mine)
    {
        if (optionIndex < 0 || optionIndex >= Options.Count) return;
        if (string.IsNullOrWhiteSpace(voter)) voter = "?";

        _votesByVoter[voter] = optionIndex;
        var names = Options.Select(_ => new List<string>()).ToList();
        foreach (var pair in _votesByVoter)
        {
            if (pair.Value >= 0 && pair.Value < names.Count) names[pair.Value].Add(pair.Key);
        }
        for (var i = 0; i < Options.Count; i++) Options[i].SetVoters(names[i]);

        if (mine) Options[optionIndex].IsSelected = true;
        foreach (var o in Options) o.TotalVotes = TotalVotes;
        foreach (var o in Options) o.Refresh();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TotalVotes)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TotalVotesText)));
    }
}

/// <summary>Пузырь опроса: вопрос и варианты с процентами, тап — голос.</summary>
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

    private void Build()
    {
        Content = null;
        var poll = Poll;
        if (poll is null) return;

        var root = new VerticalStackLayout { Spacing = 6, HorizontalOptions = LayoutOptions.Fill, MinimumWidthRequest = 240 };
        root.Add(new Label
        {
            Text = poll.Question,
            FontAttributes = FontAttributes.Bold,
            FontSize = 14,
            TextColor = (Color?)Application.Current?.Resources["TextPrimary"] ?? Colors.White
        });

        if (poll.HasCreator)
        {
            root.Add(new Label
            {
                Text = poll.CreatorText,
                FontSize = 11,
                TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray
            });
        }

        foreach (var option in poll.Options)
        {
            var voteButton = new Button
            {
                Text = option.Text,
                FontSize = 13,
                BackgroundColor = Colors.Transparent,
                TextColor = (Color?)Application.Current?.Resources["TextPrimary"] ?? Colors.White,
                HorizontalOptions = LayoutOptions.Fill,
                Padding = new Thickness(10, 6),
                Command = option.VoteCommand
            };

            var percentButton = new Button
            {
                FontSize = 11,
                BackgroundColor = Colors.Transparent,
                TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray,
                HorizontalOptions = LayoutOptions.End,
                WidthRequest = 48,
                Padding = 0,
                Command = new Command(() => ShowVoters(option))
            };
            percentButton.SetBinding(Button.TextProperty, new Binding(nameof(PollOptionVm.PercentText)));

            var bar = new ProgressBar
            {
                ProgressColor = (Color?)Application.Current?.Resources["Accent"] ?? Colors.CornflowerBlue,
                BackgroundColor = (Color?)Application.Current?.Resources["SurfaceAlt"] ?? Colors.Gray,
                HorizontalOptions = LayoutOptions.Fill,
                Progress = 0
            };
            bar.SetBinding(ProgressBar.ProgressProperty, new Binding(nameof(PollOptionVm.Percent), converter: new PercentToDoubleConverter()));

            var outer = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) },
                RowDefinitions = new RowDefinitionCollection { new(), new(GridLength.Auto) },
                HorizontalOptions = LayoutOptions.Fill,
                MinimumWidthRequest = 240
            };
            outer.Add(voteButton, 0, 0);
            outer.Add(percentButton, 1, 0);
            outer.Add(bar, 0, 1);
            Grid.SetColumnSpan(bar, 2);
            root.Add(outer);
        }

        var votesLabel = new Label
        {
            FontSize = 11,
            TextColor = (Color?)Application.Current?.Resources["TextMuted"] ?? Colors.Gray
        };
        votesLabel.SetBinding(Label.TextProperty,
            new Binding(nameof(PollVm.TotalVotesText), source: poll));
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
