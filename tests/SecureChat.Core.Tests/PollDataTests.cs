using System.Text;
using System.Text.Json;
using SecureChat.Core.Contracts;

namespace SecureChat.Core.Tests;

public sealed class PollDataTests
{
    private static PollData ValidPoll() => new()
    {
        Id = "poll-1",
        Question = "Which option?",
        Options = new List<string> { "Alpha", "Beta", "Gamma" }
    };

    // ------------------------------------------------------------------
    // Backward-compatible serialization
    // ------------------------------------------------------------------

    [Fact]
    public void LegacyPollJson_UsesBackwardCompatibleDefaults()
    {
        const string json = """{"Id":"p1","Question":"Question?","Options":["A","B"]}""";

        var poll = JsonSerializer.Deserialize<PollData>(json);

        Assert.NotNull(poll);
        Assert.Equal("p1", poll!.Id);
        Assert.Equal("Question?", poll.Question);
        Assert.Equal(new[] { "A", "B" }, poll.Options);
        Assert.False(poll.IsQuiz);
        Assert.False(poll.AllowMultiple);
        Assert.Empty(poll.CorrectOptionIndexes);
        Assert.True(poll.RevealAfterVote);
    }

    [Fact]
    public void NewPollJson_RoundTripsAllQuizFlags()
    {
        var poll = new PollData
        {
            Id = "q1",
            Question = "Pick the prime numbers",
            Options = new List<string> { "2", "4", "5", "9" },
            IsQuiz = true,
            AllowMultiple = true,
            CorrectOptionIndexes = new List<int> { 2, 0 },
            RevealAfterVote = false
        };

        var json = JsonSerializer.Serialize(poll);
        Assert.Contains("\"IsQuiz\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"AllowMultiple\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"RevealAfterVote\":false", json, StringComparison.Ordinal);

        var back = JsonSerializer.Deserialize<PollData>(json);
        Assert.NotNull(back);
        Assert.Equal(poll.Id, back!.Id);
        Assert.Equal(poll.Question, back.Question);
        Assert.Equal(poll.Options, back.Options);
        Assert.True(back.IsQuiz);
        Assert.True(back.AllowMultiple);
        Assert.Equal(new[] { 2, 0 }, back.CorrectOptionIndexes);
        Assert.False(back.RevealAfterVote);
    }

    [Fact]
    public void SpacePayloadCodec_RoundTripsQuizPollAndMultiVote()
    {
        var poll = new PollData
        {
            Id = "space-poll",
            Question = "Выберите верные ответы",
            Options = new List<string> { "Один", "Два", "Три" },
            IsQuiz = true,
            AllowMultiple = true,
            CorrectOptionIndexes = new List<int> { 0, 2 },
            RevealAfterVote = false
        };

        var pollPayload = SpacePayloadCodec.Encode(new SpaceMessagePayload
        {
            Kind = MessageKinds.Poll,
            Poll = poll
        });
        var decodedPoll = SpacePayloadCodec.Decode(pollPayload);
        Assert.NotNull(decodedPoll.Poll);
        Assert.Equal("space-poll", decodedPoll.Poll!.Id);
        Assert.True(decodedPoll.Poll.IsQuiz);
        Assert.True(decodedPoll.Poll.AllowMultiple);
        Assert.Equal(new[] { 0, 2 }, decodedPoll.Poll.CorrectOptionIndexes);
        Assert.False(decodedPoll.Poll.RevealAfterVote);

        var vote = PollVoteData.FromIndices(poll.Id, new[] { 2, 0 });
        var votePayload = SpacePayloadCodec.Encode(new SpaceMessagePayload
        {
            Kind = MessageKinds.PollVote,
            PollVote = vote
        });
        var decodedVote = SpacePayloadCodec.Decode(votePayload);
        Assert.NotNull(decodedVote.PollVote);
        Assert.Equal("space-poll", decodedVote.PollVote!.PollId);
        Assert.Equal(0, decodedVote.PollVote.OptionIndex);
        Assert.Equal(new[] { 0, 2 }, decodedVote.PollVote.ResolveIndexes().ToArray());
    }

    [Fact]
    public void MaxSizePollAndVote_FitPayloadLimits()
    {
        var poll = new PollData
        {
            Id = Guid.NewGuid().ToString("N"),
            Question = new string('В', PollLogic.MaxQuestionLength),
            Options = Enumerable.Range(0, PollLogic.MaxOptions)
                .Select(i => new string((char)('А' + i % 32), PollLogic.MaxOptionLength))
                .ToList(),
            IsQuiz = true,
            AllowMultiple = true,
            CorrectOptionIndexes = new List<int> { 0, PollLogic.MaxOptions - 1 },
            RevealAfterVote = true
        };

        Assert.Empty(PollLogic.Validate(poll));

        var pollJson = JsonSerializer.Serialize(poll);
        Assert.True(pollJson.Length < 32_000, $"Poll JSON too large: {pollJson.Length}");
        var encodedPayload = SpacePayloadCodec.Encode(new SpaceMessagePayload
        {
            Kind = MessageKinds.Poll,
            Poll = poll
        });
        Assert.True(Encoding.UTF8.GetByteCount(encodedPayload) < 32_000,
            $"Encoded space payload too large: {Encoding.UTF8.GetByteCount(encodedPayload)}");

        var voteJson = JsonSerializer.Serialize(
            PollVoteData.FromIndices(poll.Id, Enumerable.Range(0, PollLogic.MaxOptions)));
        Assert.True(voteJson.Length < 1024, $"Vote JSON unexpectedly large: {voteJson.Length}");
    }

    // ------------------------------------------------------------------
    // PollVoteData helpers
    // ------------------------------------------------------------------

    [Fact]
    public void LegacyVoteJson_ResolvesSingleIndexAndHasNoSnapshot()
    {
        const string json = """{"PollId":"p1","OptionIndex":2}""";

        var vote = JsonSerializer.Deserialize<PollVoteData>(json);

        Assert.NotNull(vote);
        Assert.Equal("p1", vote!.PollId);
        Assert.Equal(2, vote.OptionIndex);
        Assert.Null(vote.OptionIndexes);
        Assert.Equal(new[] { 2 }, vote.ResolveIndexes().ToArray());
    }

    [Fact]
    public void FromIndices_NormalizesSnapshotAndSerializesLegacyFirstIndex()
    {
        var vote = PollVoteData.FromIndices("p1", new[] { 3, 1, 3, 1 });

        Assert.Equal("p1", vote.PollId);
        Assert.Equal(1, vote.OptionIndex);
        Assert.Equal(new[] { 1, 3 }, vote.OptionIndexes!.ToArray());
        Assert.Equal(new[] { 1, 3 }, vote.ResolveIndexes().ToArray());

        var json = JsonSerializer.Serialize(vote);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("OptionIndex").GetInt32());
        Assert.Equal(new[] { 1, 3 },
            doc.RootElement.GetProperty("OptionIndexes").EnumerateArray().Select(e => e.GetInt32()).ToArray());

        var back = JsonSerializer.Deserialize<PollVoteData>(json);
        Assert.NotNull(back);
        Assert.Equal(new[] { 1, 3 }, back!.ResolveIndexes().ToArray());
    }

    [Fact]
    public void FromIndices_EmptyAndNegativeValues_MeanWithdrawnVote()
    {
        var empty = PollVoteData.FromIndices("p1", Array.Empty<int>());
        Assert.Equal(-1, empty.OptionIndex);
        Assert.NotNull(empty.OptionIndexes);
        Assert.Empty(empty.OptionIndexes!);
        Assert.Empty(empty.ResolveIndexes());

        var onlyNegative = PollVoteData.FromIndices("p1", new[] { -1, -5 });
        Assert.Equal(-1, onlyNegative.OptionIndex);
        Assert.Empty(onlyNegative.ResolveIndexes());

        var mixed = PollVoteData.FromIndices("p1", new[] { -2, 4, 4, 0 });
        Assert.Equal(0, mixed.OptionIndex);
        Assert.Equal(new[] { 0, 4 }, mixed.OptionIndexes!.ToArray());
    }

    [Fact]
    public void ResolveIndexes_PrefersSnapshotEvenWhenEmpty()
    {
        var explicitWithdraw = new PollVoteData
        {
            PollId = "p1",
            OptionIndex = 2,
            OptionIndexes = new List<int>()
        };
        Assert.Empty(explicitWithdraw.ResolveIndexes());

        var legacyWithdraw = new PollVoteData { PollId = "p1", OptionIndex = -1 };
        Assert.Empty(legacyWithdraw.ResolveIndexes());

        var snapshotOverridesLegacy = new PollVoteData
        {
            PollId = "p1",
            OptionIndex = 2,
            OptionIndexes = new List<int> { 4, 0, 4 }
        };
        Assert.Equal(new[] { 0, 4 }, snapshotOverridesLegacy.ResolveIndexes().ToArray());
    }

    // ------------------------------------------------------------------
    // Validation
    // ------------------------------------------------------------------

    [Fact]
    public void Validate_AcceptsValidPollAndQuizShapes()
    {
        Assert.Empty(PollLogic.Validate(ValidPoll()));
        Assert.True(PollLogic.IsValid(ValidPoll()));

        var multiple = ValidPoll();
        multiple.AllowMultiple = true;
        Assert.Empty(PollLogic.Validate(multiple));

        var singleQuiz = ValidPoll();
        singleQuiz.IsQuiz = true;
        singleQuiz.CorrectOptionIndexes.Add(1);
        Assert.Empty(PollLogic.Validate(singleQuiz));

        var multiQuiz = ValidPoll();
        multiQuiz.IsQuiz = true;
        multiQuiz.AllowMultiple = true;
        multiQuiz.CorrectOptionIndexes = new List<int> { 2, 0 };
        Assert.Empty(PollLogic.Validate(multiQuiz));
    }

    [Fact]
    public void Validate_RequiresQuestionAndOptionBounds()
    {
        Assert.Contains(PollValidationError.PollRequired, PollLogic.Validate(null));

        var noQuestion = ValidPoll();
        noQuestion.Question = "   ";
        Assert.Contains(PollValidationError.QuestionRequired, PollLogic.Validate(noQuestion));

        var longQuestion = ValidPoll();
        longQuestion.Question = new string('q', PollLogic.MaxQuestionLength + 1);
        Assert.Contains(PollValidationError.QuestionTooLong, PollLogic.Validate(longQuestion));

        var oneOption = ValidPoll();
        oneOption.Options = new List<string> { "Only" };
        Assert.Contains(PollValidationError.OptionsTooFew, PollLogic.Validate(oneOption));

        var tooMany = ValidPoll();
        tooMany.Options = Enumerable.Range(0, PollLogic.MaxOptions + 1).Select(i => $"Option {i}").ToList();
        Assert.Contains(PollValidationError.OptionsTooMany, PollLogic.Validate(tooMany));

        var emptyOption = ValidPoll();
        emptyOption.Options[1] = "  ";
        Assert.Contains(PollValidationError.OptionEmpty, PollLogic.Validate(emptyOption));

        var longOption = ValidPoll();
        longOption.Options[0] = new string('x', PollLogic.MaxOptionLength + 1);
        Assert.Contains(PollValidationError.OptionTooLong, PollLogic.Validate(longOption));
    }

    [Fact]
    public void Validate_AcceptsExactMaximumSizesAndTenOptions()
    {
        var poll = ValidPoll();
        poll.Question = new string('q', PollLogic.MaxQuestionLength);
        poll.Options = Enumerable.Range(0, PollLogic.MaxOptions)
            .Select(i => new string((char)('a' + i), PollLogic.MaxOptionLength))
            .ToList();

        Assert.Empty(PollLogic.Validate(poll));
    }

    [Fact]
    public void Validate_ChecksQuizCorrectAnswers()
    {
        var noCorrect = ValidPoll();
        noCorrect.IsQuiz = true;
        Assert.Contains(PollValidationError.QuizCorrectRequired, PollLogic.Validate(noCorrect));

        var twoCorrectSingle = ValidPoll();
        twoCorrectSingle.IsQuiz = true;
        twoCorrectSingle.CorrectOptionIndexes = new List<int> { 0, 1 };
        Assert.Contains(PollValidationError.QuizSingleCorrect, PollLogic.Validate(twoCorrectSingle));

        var outOfRange = ValidPoll();
        outOfRange.IsQuiz = true;
        outOfRange.CorrectOptionIndexes = new List<int> { 5 };
        var outErrors = PollLogic.Validate(outOfRange);
        Assert.Contains(PollValidationError.QuizCorrectOutOfRange, outErrors);
        Assert.Contains(PollValidationError.QuizCorrectRequired, outErrors);

        var negative = ValidPoll();
        negative.IsQuiz = true;
        negative.AllowMultiple = true;
        negative.CorrectOptionIndexes = new List<int> { -1, 1 };
        var negativeErrors = PollLogic.Validate(negative);
        Assert.Contains(PollValidationError.QuizCorrectOutOfRange, negativeErrors);
        Assert.DoesNotContain(PollValidationError.QuizCorrectRequired, negativeErrors);

        var duplicateSame = ValidPoll();
        duplicateSame.IsQuiz = true;
        duplicateSame.CorrectOptionIndexes = new List<int> { 1, 1 };
        Assert.Empty(PollLogic.Validate(duplicateSame));

        var multiNoCorrect = ValidPoll();
        multiNoCorrect.IsQuiz = true;
        multiNoCorrect.AllowMultiple = true;
        Assert.Contains(PollValidationError.QuizCorrectRequired, PollLogic.Validate(multiNoCorrect));

        var nonQuizStrayCorrect = ValidPoll();
        nonQuizStrayCorrect.CorrectOptionIndexes = new List<int> { 99 };
        Assert.Empty(PollLogic.Validate(nonQuizStrayCorrect));
    }

    // ------------------------------------------------------------------
    // Tally / unique voters denominator / majority
    // ------------------------------------------------------------------

    [Fact]
    public void Tally_MultiSelect_UsesDistinctVoterDenominator()
    {
        var tally = PollLogic.Tally(3, new (string, IEnumerable<int>)[]
        {
            ("anna", new[] { 0, 2 }),
            ("bob", new[] { 1 }),
            ("carol", new[] { 2 }),
            ("dave", Array.Empty<int>())
        });

        Assert.Equal(3, tally.VoterCount);
        Assert.Equal(new[] { 1, 1, 2 }, tally.Counts.ToArray());
        Assert.Equal(new[] { "anna" }, tally.VotersByOption[0].ToArray());
        Assert.Equal(new[] { "bob" }, tally.VotersByOption[1].ToArray());
        Assert.Equal(new[] { "anna", "carol" }, tally.VotersByOption[2].ToArray());
        Assert.Equal(33.3, tally.Percents[0]);
        Assert.Equal(33.3, tally.Percents[1]);
        Assert.Equal(66.7, tally.Percents[2]);
        Assert.All(tally.Percents, percent => Assert.InRange(percent, 0, 100));
        Assert.False(PollLogic.HasMajority(tally, 0));
        Assert.True(PollLogic.HasMajority(tally, 2));
    }

    [Fact]
    public void Tally_SanitizesIndexesAndCountsEachVoterOncePerOption()
    {
        var tally = PollLogic.Tally(2, new (string, IEnumerable<int>)[]
        {
            ("Anna", new[] { 1, 1, 5, -1 }),
            ("anna", new[] { 1, 0 }), // same voter, case-insensitive
            ("bob", new[] { 0 })
        });

        Assert.Equal(2, tally.VoterCount);
        Assert.Equal(new[] { 2, 1 }, tally.Counts.ToArray());
        Assert.Equal(new[] { "anna", "bob" }, tally.VotersByOption[0].Select(n => n.ToLowerInvariant()).ToArray());
        Assert.Equal(new[] { "anna" }, tally.VotersByOption[1].Select(n => n.ToLowerInvariant()).ToArray());
        Assert.Equal(new[] { 100.0, 50.0 }, tally.Percents.ToArray());
    }

    [Fact]
    public void Tally_EmptyOrSingleVoter_HandlesMajorityStrictness()
    {
        var empty = PollLogic.Tally(2, null);
        Assert.Equal(0, empty.VoterCount);
        Assert.Equal(new[] { 0, 0 }, empty.Counts.ToArray());
        Assert.Equal(new[] { 0.0, 0.0 }, empty.Percents.ToArray());
        Assert.False(PollLogic.HasMajority(empty, 0));

        var half = PollLogic.Tally(2, new (string, IEnumerable<int>)[]
        {
            ("a", new[] { 0 }),
            ("b", new[] { 1 })
        });
        Assert.False(PollLogic.HasMajority(half, 0)); // 1 из 2 — не строгое большинство
        Assert.False(PollLogic.HasMajority(half, 5)); // вне диапазона
        Assert.False(PollLogic.HasMajority(null, 0));

        var majority = PollLogic.Tally(2, new (string, IEnumerable<int>)[]
        {
            ("a", new[] { 0 }),
            ("b", new[] { 0 }),
            ("c", new[] { 1 })
        });
        Assert.Equal(3, majority.VoterCount);
        Assert.Equal(new[] { 2, 1 }, majority.Counts.ToArray());
        Assert.True(PollLogic.HasMajority(majority, 0));
        Assert.False(PollLogic.HasMajority(majority, 1));
        Assert.Equal(66.7, majority.Percents[0]);
        Assert.Equal(33.3, majority.Percents[1]);
    }

    // ------------------------------------------------------------------
    // Quiz grading and reveal predicate
    // ------------------------------------------------------------------

    [Fact]
    public void GradeQuiz_SingleAnswer_RequiresExactlyTheCorrectOption()
    {
        var quiz = new PollData
        {
            Options = new List<string> { "A", "B", "C" },
            IsQuiz = true,
            CorrectOptionIndexes = new List<int> { 1 }
        };

        Assert.Equal(QuizGrade.NotQuiz, PollLogic.GradeQuiz(ValidPoll(), new[] { 1 }));
        Assert.Equal(QuizGrade.Correct, PollLogic.GradeQuiz(quiz, new[] { 1 }));
        Assert.Equal(QuizGrade.Correct, PollLogic.GradeQuiz(quiz, new[] { 1, 1 }));
        Assert.Equal(QuizGrade.Incorrect, PollLogic.GradeQuiz(quiz, new[] { 0 }));
        Assert.Equal(QuizGrade.Incorrect, PollLogic.GradeQuiz(quiz, new[] { 0, 1 }));
        Assert.Equal(QuizGrade.Incorrect, PollLogic.GradeQuiz(quiz, new[] { 5 }));
        Assert.Equal(QuizGrade.Unanswered, PollLogic.GradeQuiz(quiz, Array.Empty<int>()));
        Assert.True(PollLogic.IsCorrectSelection(quiz, new[] { 1 }));
        Assert.False(PollLogic.IsCorrectSelection(quiz, new[] { 0 }));

        Assert.True(PollLogic.IsCorrectOption(quiz, 1));
        Assert.False(PollLogic.IsCorrectOption(quiz, 0));
        Assert.False(PollLogic.IsCorrectOption(quiz, 3));
        Assert.False(PollLogic.IsCorrectOption(ValidPoll(), 0));
    }

    [Fact]
    public void GradeQuiz_MultiAnswer_RequiresExactSet()
    {
        var quiz = new PollData
        {
            Options = new List<string> { "A", "B", "C", "D" },
            IsQuiz = true,
            AllowMultiple = true,
            CorrectOptionIndexes = new List<int> { 3, 1 }
        };

        Assert.Equal(QuizGrade.Correct, PollLogic.GradeQuiz(quiz, new[] { 1, 3 }));
        Assert.Equal(QuizGrade.Correct, PollLogic.GradeQuiz(quiz, new[] { 3, 1, 3 }));
        Assert.Equal(QuizGrade.Incorrect, PollLogic.GradeQuiz(quiz, new[] { 1 }));
        Assert.Equal(QuizGrade.Incorrect, PollLogic.GradeQuiz(quiz, new[] { 1, 3, 2 }));
        Assert.Equal(QuizGrade.Incorrect, PollLogic.GradeQuiz(quiz, new[] { 0, 2 }));
        Assert.Equal(QuizGrade.Unanswered, PollLogic.GradeQuiz(quiz, null));
        Assert.True(PollLogic.IsCorrectOption(quiz, 3));
        Assert.True(PollLogic.IsCorrectOption(quiz, 1));
        Assert.False(PollLogic.IsCorrectOption(quiz, 2));
    }

    [Fact]
    public void ShouldRevealResults_OnlyAfterVoteUnlessDisabledOrCreator()
    {
        var legacy = new PollData { Options = new List<string> { "A", "B" } };
        Assert.True(legacy.RevealAfterVote);

        Assert.True(PollLogic.ShouldRevealResults(legacy, isCreator: true, hasVoted: false));
        Assert.True(PollLogic.ShouldRevealResults(legacy, isCreator: true, hasVoted: true));
        Assert.False(PollLogic.ShouldRevealResults(legacy, isCreator: false, hasVoted: false));
        Assert.True(PollLogic.ShouldRevealResults(legacy, isCreator: false, hasVoted: true));

        var hidden = new PollData
        {
            Options = new List<string> { "A", "B" },
            IsQuiz = true,
            CorrectOptionIndexes = new List<int> { 0 },
            RevealAfterVote = false
        };
        Assert.True(PollLogic.ShouldRevealResults(hidden, isCreator: true, hasVoted: false));
        Assert.True(PollLogic.ShouldRevealResults(hidden, isCreator: true, hasVoted: true));
        Assert.False(PollLogic.ShouldRevealResults(hidden, isCreator: false, hasVoted: false));
        Assert.False(PollLogic.ShouldRevealResults(hidden, isCreator: false, hasVoted: true));
        Assert.False(PollLogic.ShouldRevealResults(null, isCreator: true, hasVoted: true));
    }

    // ------------------------------------------------------------------
    // Shared tolerant parsing (polls and votes)
    // ------------------------------------------------------------------

    [Fact]
    public void ParsePoll_PlainAndWrappedAndEscapedFormats()
    {
        const string plain = """{"Id":"p1","Question":"Question?","Options":["A","B"]}""";

        var direct = PollLogic.ParsePoll(plain);
        Assert.NotNull(direct);
        Assert.Equal("p1", direct!.Id);
        Assert.Equal("Question?", direct.Question);
        Assert.Equal(new[] { "A", "B" }, direct.Options);
        Assert.False(direct.IsQuiz);
        Assert.True(direct.RevealAfterVote);

        var escaped = JsonSerializer.Serialize(JsonSerializer.Serialize(new PollData
        {
            Id = "p2",
            Question = "Вопрос",
            Options = new List<string> { "Первый", "Второй" }
        }));
        var fromEscaped = PollLogic.ParsePoll(escaped);
        Assert.NotNull(fromEscaped);
        Assert.Equal("p2", fromEscaped!.Id);
        Assert.Equal("Вопрос", fromEscaped.Question);
        Assert.Equal(new[] { "Первый", "Второй" }, fromEscaped.Options);

        var wrapped = "log prefix " + plain + " suffix";
        var fromWrapped = PollLogic.ParsePoll(wrapped);
        Assert.NotNull(fromWrapped);
        Assert.Equal("p1", fromWrapped!.Id);

        var quotedOneLayer = JsonSerializer.Serialize(plain);
        Assert.Equal("p1", PollLogic.ParsePoll(quotedOneLayer)!.Id);

        Assert.Null(PollLogic.ParsePoll(null));
        Assert.Null(PollLogic.ParsePoll(""));
        Assert.Null(PollLogic.ParsePoll("just a regular message"));
        Assert.Null(PollLogic.ParsePoll("""{"foo":"bar"}"""));
        Assert.Null(PollLogic.ParsePoll("""{"Question":"No options","Options":[]}"""));
    }

    [Fact]
    public void ParsePoll_LegacyUnnamedOptionFormatsAndStableGeneratedId()
    {
        const string objectOptions = """
            {"Question":"Pick","Options":[{"text":"Alpha"},{"Option":"Beta"},{"label":"Gamma"}]}
            """;

        var parsed = PollLogic.ParsePoll(objectOptions);
        Assert.NotNull(parsed);
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, parsed!.Options);
        Assert.False(string.IsNullOrWhiteSpace(parsed.Id));
        Assert.False(parsed.IsQuiz);
        Assert.True(parsed.RevealAfterVote);

        // Одинаковый legacy-текст без Id даёт одинаковый Id при повторном разборе.
        var parsedAgain = PollLogic.ParsePoll(objectOptions);
        Assert.Equal(parsed.Id, parsedAgain!.Id);

        var objectMap = PollLogic.ParsePoll("""
            {"question":"Map","options":{"first":"One","second":{"text":"Two"}}}
            """);
        Assert.NotNull(objectMap);
        Assert.Equal("Map", objectMap!.Question);
        Assert.Equal(new[] { "One", "Two" }, objectMap.Options);

        var nested = PollLogic.ParsePoll("""
            {"poll":{"Question":"Nested","Options":["X","Y"]}}
            """);
        Assert.NotNull(nested);
        Assert.Equal("Nested", nested!.Question);
        Assert.Equal(new[] { "X", "Y" }, nested.Options);

        // Необычное имя свойства внутри варианта-объекта: берём первую строку.
        var unnamedOption = PollLogic.ParsePoll("""
            {"Question":"Unnamed","Options":[{"variant_a":"A"},{"variant_b":"B"}]}
            """);
        Assert.NotNull(unnamedOption);
        Assert.Equal(new[] { "A", "B" }, unnamedOption!.Options);
    }

    [Fact]
    public void ParsePoll_ReadsNewFieldsCaseInsensitivelyAndDefaultsRevealTrue()
    {
        var quiz = PollLogic.ParsePoll("""
            {"id":"q1","question":"Q","options":["A","B","C"],"isQuiz":true,"allowMultiple":true,"correctOptionIndexes":[2,0,2],"revealAfterVote":false}
            """);
        Assert.NotNull(quiz);
        Assert.Equal("q1", quiz!.Id);
        Assert.True(quiz.IsQuiz);
        Assert.True(quiz.AllowMultiple);
        Assert.Equal(new[] { 0, 2 }, quiz.CorrectOptionIndexes);
        Assert.False(quiz.RevealAfterVote);

        var defaultReveal = PollLogic.ParsePoll("""
            {"Id":"p","Question":"Q","Options":["A","B"],"IsQuiz":true,"CorrectOptionIndexes":[0]}
            """);
        Assert.NotNull(defaultReveal);
        Assert.True(defaultReveal!.RevealAfterVote);
        Assert.False(defaultReveal.AllowMultiple);
        Assert.Equal(new[] { 0 }, defaultReveal.CorrectOptionIndexes);
    }

    [Fact]
    public void ParseVote_LegacyNewEscapedAliasesAndSnapshots()
    {
        var legacy = PollLogic.ParseVote("""{"PollId":"p1","OptionIndex":2}""");
        Assert.NotNull(legacy);
        Assert.Equal("p1", legacy!.PollId);
        Assert.Equal(2, legacy.OptionIndex);
        Assert.Null(legacy.OptionIndexes);
        Assert.Equal(new[] { 2 }, legacy.ResolveIndexes().ToArray());

        var legacyCamel = PollLogic.ParseVote("""{"poll_id":"p1","option_index":0}""");
        Assert.NotNull(legacyCamel);
        Assert.Equal("p1", legacyCamel!.PollId);
        Assert.Equal(0, legacyCamel.OptionIndex);
        Assert.Null(legacyCamel.OptionIndexes);

        var snapshot = PollLogic.ParseVote("""{"pollId":"p2","optionIndex":3,"optionIndexes":[3,1,3]}""");
        Assert.NotNull(snapshot);
        Assert.Equal("p2", snapshot!.PollId);
        Assert.Equal(1, snapshot.OptionIndex);
        Assert.Equal(new[] { 1, 3 }, snapshot.OptionIndexes!.ToArray());
        Assert.Equal(new[] { 1, 3 }, snapshot.ResolveIndexes().ToArray());

        var emptySnapshot = PollLogic.ParseVote("""{"PollId":"p3","OptionIndex":1,"OptionIndexes":[]}""");
        Assert.NotNull(emptySnapshot);
        Assert.Equal(-1, emptySnapshot!.OptionIndex);
        Assert.Empty(emptySnapshot.ResolveIndexes());

        var escaped = JsonSerializer.Serialize(JsonSerializer.Serialize(
            PollVoteData.FromIndices("p4", new[] { 2, 0 })));
        var fromEscaped = PollLogic.ParseVote(escaped);
        Assert.NotNull(fromEscaped);
        Assert.Equal("p4", fromEscaped!.PollId);
        Assert.Equal(0, fromEscaped.OptionIndex);
        Assert.Equal(new[] { 0, 2 }, fromEscaped.ResolveIndexes().ToArray());

        var wrapped = "prefix {\"PollId\":\"p5\",\"OptionIndex\":1} suffix";
        var fromWrapped = PollLogic.ParseVote(wrapped);
        Assert.NotNull(fromWrapped);
        Assert.Equal("p5", fromWrapped!.PollId);
        Assert.Equal(1, fromWrapped.OptionIndex);

        var nested = PollLogic.ParseVote("""{"pollVote":{"PollId":"p6","OptionIndexes":[1,0]}}""");
        Assert.NotNull(nested);
        Assert.Equal("p6", nested!.PollId);
        Assert.Equal(new[] { 0, 1 }, nested.ResolveIndexes().ToArray());

        Assert.Null(PollLogic.ParseVote(null));
        Assert.Null(PollLogic.ParseVote("not json"));
        Assert.Null(PollLogic.ParseVote("""{"OptionIndex":1}"""));
        Assert.Null(PollLogic.ParseVote("[0,1]"));
    }
}
