using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SecureChat.Core.Contracts;

/// <summary>Ошибки проверки данных опроса или викторины.</summary>
public enum PollValidationError
{
    PollRequired,
    QuestionRequired,
    QuestionTooLong,
    OptionsTooFew,
    OptionsTooMany,
    OptionEmpty,
    OptionTooLong,
    QuizCorrectRequired,
    QuizSingleCorrect,
    QuizCorrectOutOfRange,
}

/// <summary>Оценка ответа участника в викторине.</summary>
public enum QuizGrade
{
    NotQuiz,
    Unanswered,
    Correct,
    Incorrect,
}

/// <summary>
/// Итоги голосования. Проценты считаются от числа уникальных проголосовавших
/// (а не от суммы выборов), поэтому при мультивыборе каждый вариант не превышает 100%.
/// </summary>
public sealed class PollTally
{
    public int OptionCount { get; init; }

    /// <summary>Число уникальных участников, у которых есть хотя бы один вариант.</summary>
    public int VoterCount { get; init; }

    public IReadOnlyList<IReadOnlyList<string>> VotersByOption { get; init; } =
        Array.Empty<IReadOnlyList<string>>();

    public IReadOnlyList<int> Counts { get; init; } = Array.Empty<int>();

    public IReadOnlyList<double> Percents { get; init; } = Array.Empty<double>();
}

/// <summary>
/// Общая логика опросов и викторин: проверка, подсчёт итогов, оценка викторины,
/// правило раскрытия результатов и устойчивый разбор старых/новых форматов JSON.
/// Используется личными чатами, пространствами и тестами, чтобы правила не расходились.
/// </summary>
public static class PollLogic
{
    public const int MinOptions = 2;
    public const int MaxOptions = 10;
    public const int MaxQuestionLength = 300;
    public const int MaxOptionLength = 120;

    /// <summary>
    /// Нормализует индексы: убирает отрицательные и вне диапазона [0, optionCount),
    /// дубликаты, сортирует по возрастанию. optionCount = int.MaxValue — без верхней границы.
    /// </summary>
    public static List<int> NormalizeIndexes(IEnumerable<int>? indexes, int optionCount = int.MaxValue)
    {
        var result = new List<int>();
        if (indexes is null) return result;

        var upperBound = optionCount < 0 ? 0 : optionCount;
        foreach (var index in indexes)
        {
            if (index < 0 || index >= upperBound) continue;
            if (!result.Contains(index)) result.Add(index);
        }

        result.Sort();
        return result;
    }

    /// <summary>Проверяет данные опроса/викторины. Пустой список — ошибок нет.</summary>
    public static IReadOnlyList<PollValidationError> Validate(PollData? poll)
    {
        var errors = new List<PollValidationError>();
        if (poll is null)
        {
            errors.Add(PollValidationError.PollRequired);
            return errors;
        }

        void Add(PollValidationError error)
        {
            if (!errors.Contains(error)) errors.Add(error);
        }

        var question = poll.Question?.Trim() ?? string.Empty;
        if (question.Length == 0) Add(PollValidationError.QuestionRequired);
        else if (question.Length > MaxQuestionLength) Add(PollValidationError.QuestionTooLong);

        var options = poll.Options ?? new List<string>();
        if (options.Count < MinOptions) Add(PollValidationError.OptionsTooFew);
        if (options.Count > MaxOptions) Add(PollValidationError.OptionsTooMany);

        foreach (var raw in options)
        {
            var option = raw?.Trim() ?? string.Empty;
            if (option.Length == 0)
            {
                Add(PollValidationError.OptionEmpty);
                continue;
            }

            if (option.Length > MaxOptionLength) Add(PollValidationError.OptionTooLong);
        }

        if (poll.IsQuiz)
        {
            var correct = poll.CorrectOptionIndexes ?? new List<int>();
            var outOfRange = correct.Any(index => index < 0 || index >= options.Count);
            if (outOfRange) Add(PollValidationError.QuizCorrectOutOfRange);

            var distinctValid = correct
                .Where(index => index >= 0 && index < options.Count)
                .Distinct()
                .Count();

            if (distinctValid == 0) Add(PollValidationError.QuizCorrectRequired);
            else if (!poll.AllowMultiple && distinctValid != 1) Add(PollValidationError.QuizSingleCorrect);
        }

        return errors;
    }

    /// <summary>Истина, если данные опроса/викторины прошли проверку.</summary>
    public static bool IsValid(PollData? poll) => Validate(poll).Count == 0;

    /// <summary>
    /// Видны ли результаты (проценты, полосы) и правильные ответы.
    /// Автор опроса видит их всегда. Остальные — только после собственного голоса
    /// и только если включено <see cref="PollData.RevealAfterVote"/>; при выключенном
    /// флаге результаты и правильные ответы не раскрываются никому, кроме автора.
    /// </summary>
    public static bool ShouldRevealResults(PollData? poll, bool isCreator, bool hasVoted)
    {
        if (poll is null) return false;
        if (isCreator) return true;
        if (!hasVoted) return false;
        return poll.RevealAfterVote;
    }

    /// <summary>Правильный ли вариант викторины (без учёта того, раскрыт ли ответ).</summary>
    public static bool IsCorrectOption(PollData? poll, int optionIndex)
    {
        if (poll is null || !poll.IsQuiz || optionIndex < 0) return false;
        var optionCount = poll.Options?.Count ?? 0;
        if (optionIndex >= optionCount) return false;
        return poll.CorrectOptionIndexes is { } correct && correct.Contains(optionIndex);
    }

    /// <summary>
    /// Оценивает выбор участника в викторине. Для одиночной викторины верен ровно один
    /// правильный вариант; для мультивикторины выбранное множество должно точно совпасть
    /// с правильным (порядок и дубликаты не важны).
    /// </summary>
    public static QuizGrade GradeQuiz(PollData? poll, IEnumerable<int>? selectedIndexes)
    {
        if (poll is null || !poll.IsQuiz) return QuizGrade.NotQuiz;

        var optionCount = poll.Options?.Count ?? 0;
        var rawSelected = selectedIndexes?.ToList() ?? new List<int>();
        if (rawSelected.Count == 0) return QuizGrade.Unanswered;

        var selected = NormalizeIndexes(rawSelected, optionCount);
        if (selected.Count == 0) return QuizGrade.Incorrect;

        var correct = NormalizeIndexes(poll.CorrectOptionIndexes, optionCount);
        if (correct.Count == 0) return QuizGrade.Incorrect;

        if (!poll.AllowMultiple)
        {
            return selected.Count == 1 && correct.Count == 1 && selected[0] == correct[0]
                ? QuizGrade.Correct
                : QuizGrade.Incorrect;
        }

        return selected.Count == correct.Count && selected.SequenceEqual(correct)
            ? QuizGrade.Correct
            : QuizGrade.Incorrect;
    }

    /// <summary>Упрощённая проверка: ответ на викторину полностью правильный.</summary>
    public static bool IsCorrectSelection(PollData? poll, IEnumerable<int>? selectedIndexes) =>
        GradeQuiz(poll, selectedIndexes) == QuizGrade.Correct;

    /// <summary>
    /// Считает итоги голосования. Голоса — пары «имя участника → выбранные индексы»;
    /// повтор имени объединяется без учёта регистра (последний голос заменяет предыдущий
    /// до вызова — здесь наборы объединяются), пустой набор означает снятый голос и
    /// не учитывается в числе участников. Один участник добавляется в каждый выбранный
    /// им вариант ровно один раз.
    /// </summary>
    public static PollTally Tally(
        int optionCount,
        IEnumerable<(string Voter, IEnumerable<int> Indexes)>? votesByVoter)
    {
        if (optionCount < 0) optionCount = 0;

        var merged = new Dictionary<string, (string Name, SortedSet<int> Indexes)>(
            StringComparer.OrdinalIgnoreCase);

        if (votesByVoter is not null)
        {
            foreach (var (rawVoter, rawIndexes) in votesByVoter)
            {
                var voter = string.IsNullOrWhiteSpace(rawVoter) ? "?" : rawVoter.Trim();
                if (!merged.TryGetValue(voter, out var entry))
                {
                    entry = (voter, new SortedSet<int>());
                    merged[voter] = entry;
                }

                if (rawIndexes is null) continue;
                foreach (var index in rawIndexes)
                {
                    if (index >= 0 && index < optionCount) entry.Indexes.Add(index);
                }
            }
        }

        var perOption = new List<string>[optionCount];
        for (var i = 0; i < optionCount; i++) perOption[i] = new List<string>();

        var voterCount = 0;
        foreach (var entry in merged.Values)
        {
            if (entry.Indexes.Count == 0) continue;
            voterCount++;
            foreach (var index in entry.Indexes) perOption[index].Add(entry.Name);
        }

        var counts = new int[optionCount];
        var percents = new double[optionCount];
        var votersByOption = new IReadOnlyList<string>[optionCount];
        for (var i = 0; i < optionCount; i++)
        {
            counts[i] = perOption[i].Count;
            percents[i] = voterCount == 0
                ? 0
                : Math.Round(counts[i] * 100.0 / voterCount, 1);
            votersByOption[i] = perOption[i];
        }

        return new PollTally
        {
            OptionCount = optionCount,
            VoterCount = voterCount,
            VotersByOption = votersByOption,
            Counts = counts,
            Percents = percents,
        };
    }

    /// <summary>
    /// Строгое большинство участников за вариант: больше половины уникальных
    /// проголосовавших (при мультивыборе знаменатель — те же уникальные участники).
    /// </summary>
    public static bool HasMajority(PollTally? tally, int optionIndex)
    {
        if (tally is null || optionIndex < 0 || optionIndex >= tally.Counts.Count) return false;
        return tally.VoterCount > 0 && tally.Counts[optionIndex] * 2 > tally.VoterCount;
    }

    /// <summary>
    /// Разбор опроса из зашифрованного текста. Поддерживает обычный JSON, экранированный
    /// (двойная сериализация) JSON, JSON с префиксом/суффиксом, вложенную обёртку
    /// { "poll": {...} }, варианты строками, объектами { text: ... } / { option: ... }
    /// и объектом-словарём. Старые записи без Id получают стабильный Id от содержимого.
    /// Возвращает null, если текст не похож на опрос.
    /// </summary>
    public static PollData? ParsePoll(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var candidate = UnwrapJson(text);
            using var doc = JsonDocument.Parse(candidate);
            return ParsePollElement(doc.RootElement, depth: 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Разбор голоса из зашифрованного текста. Поддерживает легаси-формат
    /// { PollId, OptionIndex }, новый формат со снимком OptionIndexes, экранированный
    /// и обёрнутый JSON, варианты имён свойств (camelCase / snake_case).
    /// </summary>
    public static PollVoteData? ParseVote(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var candidate = UnwrapJson(text);
            using var doc = JsonDocument.Parse(candidate);
            return ParseVoteElement(doc.RootElement, depth: 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PollData? ParsePollElement(JsonElement root, int depth)
    {
        if (depth > 4) return null;
        if (root.ValueKind == JsonValueKind.String)
        {
            var inner = root.GetString();
            return string.IsNullOrWhiteSpace(inner) ? null : ParsePoll(inner);
        }

        if (root.ValueKind != JsonValueKind.Object) return null;

        if (!HasPollCore(root))
        {
            // Обёртка вида { "poll": { ... } } или { "data": { ... } }.
            foreach (var wrapper in new[] { "poll", "data" })
            {
                if (TryGetPropertyIgnoreCase(root, wrapper, out var nested) &&
                    nested.ValueKind == JsonValueKind.Object)
                {
                    var parsed = ParsePollElement(nested, depth + 1);
                    if (parsed is not null) return parsed;
                }
            }

            return null;
        }

        var question = GetString(root, "Question", "question")?.Trim();
        if (string.IsNullOrWhiteSpace(question)) return null;

        var options = new List<string>();
        if (TryGetPropertyIgnoreCase(root, "Options", out var optionsElement))
        {
            if (optionsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in optionsElement.EnumerateArray())
                {
                    var option = ReadOptionText(item);
                    if (!string.IsNullOrWhiteSpace(option)) options.Add(option.Trim());
                }
            }
            else if (optionsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in optionsElement.EnumerateObject())
                {
                    var option = property.Value.ValueKind == JsonValueKind.String
                        ? property.Value.GetString()
                        : ReadOptionText(property.Value);
                    if (!string.IsNullOrWhiteSpace(option)) options.Add(option.Trim());
                }
            }
        }

        if (options.Count == 0) return null;

        var id = GetString(root, "Id", "id", "PollId", "pollId")?.Trim();
        if (string.IsNullOrWhiteSpace(id)) id = CreateStablePollId(question, options);

        var isQuiz = GetBool(root, false, "IsQuiz", "isQuiz");
        var allowMultiple = GetBool(root, false, "AllowMultiple", "allowMultiple", "Multiple", "multiple");
        var revealAfterVote = GetBool(root, true, "RevealAfterVote", "revealAfterVote");

        var correct = new List<int>();
        if (TryGetPropertyAny(root, out var correctElement,
                "CorrectOptionIndexes", "correctOptionIndexes",
                "CorrectIndexes", "correctIndexes", "Correct", "correct"))
        {
            if (correctElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in correctElement.EnumerateArray())
                {
                    if (TryReadInt(item, out var index)) correct.Add(index);
                }
            }
            else if (TryReadInt(correctElement, out var single))
            {
                correct.Add(single);
            }
        }

        return new PollData
        {
            Id = id,
            Question = question,
            Options = options,
            IsQuiz = isQuiz,
            AllowMultiple = allowMultiple,
            CorrectOptionIndexes = NormalizeIndexes(correct),
            RevealAfterVote = revealAfterVote,
        };
    }

    private static PollVoteData? ParseVoteElement(JsonElement root, int depth)
    {
        if (depth > 4) return null;
        if (root.ValueKind == JsonValueKind.String)
        {
            var inner = root.GetString();
            return string.IsNullOrWhiteSpace(inner) ? null : ParseVote(inner);
        }

        if (root.ValueKind != JsonValueKind.Object) return null;

        var pollId = GetString(root, "PollId", "pollId", "poll_id", "PollID")?.Trim();
        if (string.IsNullOrWhiteSpace(pollId))
        {
            foreach (var wrapper in new[] { "vote", "pollVote", "poll_vote", "data" })
            {
                if (TryGetPropertyIgnoreCase(root, wrapper, out var nested) &&
                    nested.ValueKind == JsonValueKind.Object)
                {
                    var parsed = ParseVoteElement(nested, depth + 1);
                    if (parsed is not null) return parsed;
                }
            }

            return null;
        }

        List<int>? snapshot = null;
        if (TryGetPropertyAny(root, out var snapshotElement,
                "OptionIndexes", "optionIndexes", "option_indexes", "Indexes", "indexes") &&
            snapshotElement.ValueKind == JsonValueKind.Array)
        {
            var raw = new List<int>();
            foreach (var item in snapshotElement.EnumerateArray())
            {
                if (TryReadInt(item, out var index)) raw.Add(index);
            }

            snapshot = NormalizeIndexes(raw);
        }

        var single = 0; // легаси-значение по умолчанию у PollVoteData
        if (TryGetPropertyAny(root, out var singleElement,
                "OptionIndex", "optionIndex", "option_index", "Index", "index") &&
            TryReadInt(singleElement, out var parsedSingle))
        {
            single = parsedSingle;
        }

        if (snapshot is not null)
        {
            return new PollVoteData
            {
                PollId = pollId,
                OptionIndex = snapshot.Count > 0 ? snapshot[0] : -1,
                OptionIndexes = snapshot,
            };
        }

        return new PollVoteData
        {
            PollId = pollId,
            OptionIndex = single < 0 ? -1 : single,
        };
    }

    private static bool HasPollCore(JsonElement root) =>
        TryGetPropertyIgnoreCase(root, "Question", out var question) &&
        question.ValueKind == JsonValueKind.String &&
        TryGetPropertyIgnoreCase(root, "Options", out var options) &&
        options.ValueKind is JsonValueKind.Array or JsonValueKind.Object;

    private static string? ReadOptionText(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String) return item.GetString();
        if (item.ValueKind != JsonValueKind.Object) return null;

        if (TryGetPropertyAny(item, out var value,
                "Text", "text", "Option", "option", "Label", "label", "Title", "title", "Value", "value") &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        // Вариант-объект с нестандартным/пустым именем свойства: берём первую непустую строку.
        foreach (var property in item.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String) continue;
            var text = property.Value.GetString();
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }

        return null;
    }

    private static string UnwrapJson(string text)
    {
        var candidate = text.Trim();

        // Двойная сериализация: строка содержит JSON как строку.
        for (var i = 0; i < 2 && candidate.Length > 1 &&
                        candidate[0] == '"' && candidate[^1] == '"'; i++)
        {
            try
            {
                var decoded = JsonSerializer.Deserialize<string>(candidate);
                if (string.IsNullOrWhiteSpace(decoded)) break;
                candidate = decoded.Trim();
            }
            catch (JsonException)
            {
                break;
            }
        }

        // Отрезаем возможный префикс/суффикс вокруг JSON-объекта.
        var start = candidate.IndexOf('{');
        var end = candidate.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            candidate = candidate[start..(end + 1)];
        }

        // Экранированный JSON без внешних кавычек: {\"PollId\":...}.
        if (candidate.Contains("\\\"", StringComparison.Ordinal))
        {
            try
            {
                using var _ = JsonDocument.Parse(candidate);
                return candidate;
            }
            catch (JsonException)
            {
                var unescaped = candidate.Replace("\\\"", "\"", StringComparison.Ordinal);
                try
                {
                    using var _ = JsonDocument.Parse(unescaped);
                    return unescaped;
                }
                catch (JsonException)
                {
                    // Оставляем исходный вариант — вызывающий код вернёт null.
                }
            }
        }

        return candidate;
    }

    private static string CreateStablePollId(string question, IReadOnlyList<string> options)
    {
        var payload = question + "\n" + string.Join("\n", options);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return "p" + Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static bool TryGetPropertyAny(JsonElement element, out JsonElement value, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(element, name, out value)) return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, params string[] names) =>
        TryGetPropertyAny(element, out var value, names) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool GetBool(JsonElement element, bool defaultValue, params string[] names)
    {
        if (!TryGetPropertyAny(element, out var value, names)) return defaultValue;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            JsonValueKind.String when string.Equals(value.GetString(), "quiz", StringComparison.OrdinalIgnoreCase) => true,
            _ => defaultValue,
        };
    }

    private static bool TryReadInt(JsonElement element, out int value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value))
        {
            return true;
        }

        value = 0;
        return element.ValueKind == JsonValueKind.String &&
               int.TryParse(element.GetString(), out value);
    }
}
