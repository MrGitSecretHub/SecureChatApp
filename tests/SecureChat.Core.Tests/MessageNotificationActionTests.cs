using SecureChat.Core.Notifications;

namespace SecureChat.Core.Tests;

public sealed class MessageNotificationActionTests
{
    [Fact]
    public void AllowedActions_AreExactAllowlist()
    {
        Assert.Equal(3, MessageNotificationActions.AllowedActions.Count);
        Assert.Contains(MessageNotificationActions.ActionReply, MessageNotificationActions.AllowedActions);
        Assert.Contains(MessageNotificationActions.ActionMarkRead, MessageNotificationActions.AllowedActions);
        Assert.Contains(MessageNotificationActions.ActionMute, MessageNotificationActions.AllowedActions);

        Assert.True(MessageNotificationActions.IsAllowedAction("reply"));
        Assert.True(MessageNotificationActions.IsAllowedAction(" mark-read "));
        Assert.True(MessageNotificationActions.IsAllowedAction("MUTE"));
        Assert.False(MessageNotificationActions.IsAllowedAction("open-chat"));
        Assert.False(MessageNotificationActions.IsAllowedAction("delete"));
        Assert.False(MessageNotificationActions.IsAllowedAction(""));
        Assert.False(MessageNotificationActions.IsAllowedAction(null));

        Assert.True(MessageNotificationActions.TryNormalizeAction(" Mark-Read ", out var action));
        Assert.Equal(MessageNotificationActions.ActionMarkRead, action);
        Assert.False(MessageNotificationActions.TryNormalizeAction("unknown", out var invalid));
        Assert.Equal(string.Empty, invalid);
    }

    [Fact]
    public void NormalizeReplyText_TrimsAndStripsControlCharacters()
    {
        var normalized = MessageNotificationActions.NormalizeReplyText(
            "  \u0007Привет\r\nмир\u0000\t!\u001b  ");

        Assert.Equal("Привет\nмир !", normalized);
    }

    [Fact]
    public void NormalizeReplyText_EmptyAndWhitespaceBecomeEmpty()
    {
        Assert.Equal(string.Empty, MessageNotificationActions.NormalizeReplyText(null));
        Assert.Equal(string.Empty, MessageNotificationActions.NormalizeReplyText("   \r\n\t "));
        Assert.Equal(string.Empty, MessageNotificationActions.NormalizeReplyText("\u0001\u0002"));

        Assert.False(MessageNotificationActions.TryNormalizeReplyText(" \n\t ", out var normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void ReplyText_TooLong_IsRejectedStrictlyAndTruncatedByNormalizer()
    {
        var tooLong = new string('a', MessageNotificationActions.MaxReplyLength + 1);
        Assert.False(MessageNotificationActions.TryNormalizeReplyText(tooLong, out var rejected));
        Assert.Equal(string.Empty, rejected);

        var normalized = MessageNotificationActions.NormalizeReplyText(tooLong);
        Assert.Equal(MessageNotificationActions.MaxReplyLength, normalized.Length);

        var exact = new string('b', MessageNotificationActions.MaxReplyLength);
        Assert.True(MessageNotificationActions.TryNormalizeReplyText("  " + exact + "  ", out var accepted));
        Assert.Equal(exact, accepted);
    }

    [Fact]
    public void UsernameAndAccount_NormalizationAndValidation()
    {
        Assert.Equal("Alice_1", MessageNotificationActions.NormalizeUsername("  Alice_1  "));
        Assert.Equal("Alice_1", MessageNotificationActions.NormalizeAccount(" Alice_1 "));

        Assert.True(MessageNotificationActions.IsValidUsername("Alice_1"));
        Assert.True(MessageNotificationActions.IsValidUsername("  abc  "));
        Assert.False(MessageNotificationActions.IsValidUsername("ab"));
        Assert.False(MessageNotificationActions.IsValidUsername(new string('a', 33)));
        Assert.False(MessageNotificationActions.IsValidUsername("bad name"));
        Assert.False(MessageNotificationActions.IsValidUsername("имя"));
        Assert.False(MessageNotificationActions.IsValidUsername("a-b"));
        Assert.False(MessageNotificationActions.IsValidUsername(null));
    }

    [Fact]
    public void AccountsMatch_IsCaseInsensitiveAndRejectsEmpty()
    {
        Assert.True(MessageNotificationActions.AccountsMatch(" Alice_1 ", "alice_1"));
        Assert.True(MessageNotificationActions.AccountsMatch("ALICE_1", "Alice_1"));
        Assert.False(MessageNotificationActions.AccountsMatch("alice_1", "bob_2"));
        Assert.False(MessageNotificationActions.AccountsMatch("", ""));
        Assert.False(MessageNotificationActions.AccountsMatch("alice_1", null));
        Assert.False(MessageNotificationActions.AccountsMatch(null, "alice_1"));
    }

    [Fact]
    public void BuildNotificationTag_IsDeterministicShortAlphanumericAndCaseInsensitive()
    {
        var first = MessageNotificationActions.BuildNotificationTag("Alice_1");
        var second = MessageNotificationActions.BuildNotificationTag("alice_1");
        var trimmed = MessageNotificationActions.BuildNotificationTag("  ALICE_1  ");
        var other = MessageNotificationActions.BuildNotificationTag("bob_2");

        Assert.Equal(first, second);
        Assert.Equal(first, trimmed);
        Assert.NotEqual(first, other);
        Assert.InRange(first.Length, 1, 16);
        Assert.InRange(other.Length, 1, 16);
        Assert.All(first, ch => Assert.True(char.IsAsciiLetterOrDigit(ch)));
        Assert.All(other, ch => Assert.True(char.IsAsciiLetterOrDigit(ch)));
    }

    [Fact]
    public void Nonce_IsGeneratedAndValidated()
    {
        var first = MessageNotificationActions.CreateNonce();
        var second = MessageNotificationActions.CreateNonce();

        Assert.True(MessageNotificationActions.IsValidNonce(first));
        Assert.True(MessageNotificationActions.IsValidNonce(second));
        Assert.NotEqual(first, second);
        Assert.True(MessageNotificationActions.NonceEquals(first, first));
        Assert.False(MessageNotificationActions.NonceEquals(first, second));
        Assert.False(MessageNotificationActions.NonceEquals("", ""));
        Assert.False(MessageNotificationActions.NonceEquals(null, first));
        Assert.False(MessageNotificationActions.IsValidNonce("bad nonce"));
        Assert.False(MessageNotificationActions.IsValidNonce(new string('a', 65)));
        Assert.False(MessageNotificationActions.IsValidNonce(null));
    }

    [Fact]
    public void PendingAction_CreationNormalizesFieldsAndRejectsInvalidInput()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var pending = MessageNotificationActions.CreatePendingAction(
            " Alice_1 ",
            " Bob_2 ",
            " Reply ",
            "  \u0007Ответ\r\nв строку  ",
            now,
            "nonce-1");

        Assert.NotNull(pending);
        Assert.Equal("Alice_1", pending!.Account);
        Assert.Equal("Bob_2", pending.Username);
        Assert.Equal(MessageNotificationActions.ActionReply, pending.Action);
        Assert.Equal("Ответ\nв строку", pending.ReplyText);
        Assert.Equal(now.ToUnixTimeMilliseconds(), pending.CreatedAtUnixMs);
        Assert.Equal(now, pending.CreatedAt);
        Assert.Equal("nonce-1", pending.Nonce);
        Assert.True(MessageNotificationActions.IsValidPendingAction(pending, now.AddMinutes(5)));
        Assert.True(MessageNotificationActions.PendingActionMatchesAccount(pending, "alice_1"));

        Assert.Null(MessageNotificationActions.CreatePendingAction("Alice_1", "Bob_2", "delete", null, now, "n1"));
        Assert.Null(MessageNotificationActions.CreatePendingAction("Alice_1", "Bob_2", "reply", "   ", now, "n1"));
        Assert.Null(MessageNotificationActions.CreatePendingAction("Alice_1", "Bob_2", "reply", new string('x', 5000), now, "n1"));
        Assert.Null(MessageNotificationActions.CreatePendingAction("bad account", "Bob_2", "mute", null, now, "n1"));
        Assert.Null(MessageNotificationActions.CreatePendingAction("Alice_1", "bad user", "mute", null, now, "n1"));
        Assert.Null(MessageNotificationActions.CreatePendingAction("Alice_1", "Bob_2", "mute", null, now, "bad nonce"));

        var mute = MessageNotificationActions.CreatePendingAction(
            "Alice_1", "Bob_2", "mute", "ignored text", now, null);
        Assert.NotNull(mute);
        Assert.Equal(string.Empty, mute!.ReplyText);
        Assert.True(MessageNotificationActions.IsValidNonce(mute.Nonce));
    }

    [Fact]
    public void PendingAction_ExpiresAfterTenMinutes()
    {
        var createdAt = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var pending = MessageNotificationActions.CreatePendingAction(
            "Alice_1", "Bob_2", "mark-read", null, createdAt, "nonce-2")!;

        Assert.False(MessageNotificationActions.IsExpired(pending, createdAt));
        Assert.False(MessageNotificationActions.IsExpired(pending, createdAt.AddMinutes(9).AddSeconds(59)));
        Assert.True(MessageNotificationActions.IsValidPendingAction(pending, createdAt.AddMinutes(9).AddSeconds(59)));
        Assert.True(MessageNotificationActions.IsExpired(pending, createdAt.AddMinutes(10)));
        Assert.False(MessageNotificationActions.IsValidPendingAction(pending, createdAt.AddMinutes(10)));
        Assert.False(MessageNotificationActions.IsValidPendingAction(pending, createdAt.AddMinutes(11)));
    }

    [Fact]
    public void PendingAction_SerializationRoundTrips()
    {
        var createdAt = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var first = MessageNotificationActions.CreatePendingAction(
            "Alice_1", "Bob_2", "reply", "Привет\nмир", createdAt, "nonce-a")!;
        var second = MessageNotificationActions.CreatePendingAction(
            "Alice_1", "Bob_2", "mute", null, createdAt.AddSeconds(1), "nonce-b")!;

        var singleJson = MessageNotificationActions.SerializePendingAction(first);
        var single = MessageNotificationActions.DeserializePendingAction(singleJson);
        Assert.NotNull(single);
        Assert.True(MessageNotificationActions.PendingActionsEqual(first, single));

        var listJson = MessageNotificationActions.SerializePendingActions(new[] { first, second });
        var list = MessageNotificationActions.DeserializePendingActions(listJson);
        Assert.Equal(2, list.Count);
        Assert.True(MessageNotificationActions.PendingActionsEqual(first, list[0]));
        Assert.True(MessageNotificationActions.PendingActionsEqual(second, list[1]));

        Assert.Null(MessageNotificationActions.DeserializePendingAction("not json"));
        Assert.Null(MessageNotificationActions.DeserializePendingAction(""));
        Assert.Empty(MessageNotificationActions.DeserializePendingActions("{broken"));
        Assert.Empty(MessageNotificationActions.DeserializePendingActions(null));
    }
}
