namespace SecureChat.Core.Contracts;

/// <summary>Опрос внутри зашифрованного сообщения. Сервер видит только шифротекст.</summary>
public sealed class PollData
{
    public string Id { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public List<string> Options { get; set; } = new();

    /// <summary>Викторина: после голосования показываются правильные варианты и результат.</summary>
    public bool IsQuiz { get; set; }

    /// <summary>Можно выбрать несколько вариантов (для викторины — несколько правильных ответов).</summary>
    public bool AllowMultiple { get; set; }

    /// <summary>Индексы правильных вариантов (используются только для викторины).</summary>
    public List<int> CorrectOptionIndexes { get; set; } = new();

    /// <summary>
    /// Показывать результаты и правильные ответы после голосования. По умолчанию true —
    /// как у старых опросов. При false результаты и правильные ответы видит только автор
    /// опроса: отдельного действия «раскрыть» в интерфейсе нет.
    /// </summary>
    public bool RevealAfterVote { get; set; } = true;
}

/// <summary>Голос за вариант(ы) опроса — отдельное зашифрованное сообщение.</summary>
public sealed class PollVoteData
{
    public string PollId { get; set; } = string.Empty;

    /// <summary>Первый выбранный вариант (для старых клиентов и одиночного выбора); -1 — пустой выбор.</summary>
    public int OptionIndex { get; set; }

    /// <summary>
    /// Полный снимок выбранных вариантов (мультивыбор). null — старый формат без снимка,
    /// тогда используется только <see cref="OptionIndex"/>.
    /// </summary>
    public List<int>? OptionIndexes { get; set; }

    /// <summary>
    /// Нормализованный снимок выбора: без дубликатов и отрицательных значений, по возрастанию.
    /// Пустой список означает снятый/пустой голос. Если <see cref="OptionIndexes"/> задан
    /// (даже пустым списком), он имеет приоритет над легаси-полем <see cref="OptionIndex"/>.
    /// </summary>
    public IReadOnlyList<int> ResolveIndexes()
    {
        IEnumerable<int> source = OptionIndexes is not null
            ? OptionIndexes
            : OptionIndex >= 0
                ? new[] { OptionIndex }
                : Array.Empty<int>();
        return PollLogic.NormalizeIndexes(source);
    }

    /// <summary>Создаёт голос с полным снимком выбранных вариантов и легаси-полем первого индекса.</summary>
    public static PollVoteData FromIndices(string pollId, IEnumerable<int>? indexes)
    {
        var normalized = PollLogic.NormalizeIndexes(indexes);
        return new PollVoteData
        {
            PollId = pollId ?? string.Empty,
            OptionIndex = normalized.Count > 0 ? normalized[0] : -1,
            OptionIndexes = normalized,
        };
    }
}
