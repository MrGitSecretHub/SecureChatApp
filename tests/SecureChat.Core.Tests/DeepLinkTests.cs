using SecureChat.App.Services;

namespace SecureChat.Core.Tests;

public sealed class DeepLinkTests
{
    [Fact]
    public void InviteLink_RoundTrips()
    {
        var link = DeepLink.BuildInviteLink("https://chat.example/", "abcdef123456");
        Assert.Equal("https://chat.example/invite/abcdef123456", link);
        Assert.True(DeepLink.TryParseInviteToken(link, out var token));
        Assert.Equal("abcdef123456", token);
        Assert.True(DeepLink.TryParseInviteToken("securechat://invite/abcdef123456", out token));
        Assert.Equal("abcdef123456", token);
    }

    [Fact]
    public void InviteLink_RejectsShortOrInvalidToken()
    {
        Assert.False(DeepLink.TryParseInviteToken("securechat://invite/short", out _));
        Assert.False(DeepLink.TryParseInviteToken("https://chat.example/invite/bad token!", out _));
    }

    [Fact]
    public void UserLink_ParsesSchemeAndHttps()
    {
        Assert.True(DeepLink.TryParseUserLink("securechat://u/kira", out var user));
        Assert.Equal("kira", user);
        Assert.True(DeepLink.TryParseUserLink("https://chat.example/u/@Kira69?x=1", out user));
        Assert.Equal("Kira69", user);
        Assert.True(DeepLink.TryParseUserLink("https://chat.example/u/kira", out _));
        Assert.False(DeepLink.TryParseUserLink("https://chat.example/invite/abcdef123456", out _));
    }

    [Fact]
    public void TryParse_ParsesPrivateChatMessageTarget()
    {
        var ok = DeepLink.TryParse(new Uri("securechat://11/kira/msg-1"), out var target);
        Assert.True(ok);
        Assert.NotNull(target);
        Assert.Equal("11", target!.ChatKind);
        Assert.Equal("kira", target.ChatId);
        Assert.Equal("msg-1", target.MessageId);
        Assert.Null(target.TopicId);
    }

    [Fact]
    public void TryParse_ParsesSpaceTopicAndMessage()
    {
        var ok = DeepLink.TryParse(new Uri("securechat://space/space1/topic1/msg2"), out var target);
        Assert.True(ok);
        Assert.NotNull(target);
        Assert.Equal("space", target!.ChatKind);
        Assert.Equal("space1", target.ChatId);
        Assert.Equal("topic1", target.TopicId);
        Assert.Equal("msg2", target.MessageId);
    }

    [Fact]
    public void TryParse_SpaceWithoutTopicTreatsThirdSegmentAsMessage()
    {
        var ok = DeepLink.TryParse(new Uri("securechat://space/space1/msg9"), out var target);
        Assert.True(ok);
        Assert.NotNull(target);
        Assert.Null(target!.TopicId);
        Assert.Equal("msg9", target.MessageId);
    }

    [Fact]
    public void BuildLinks_RoundTrip()
    {
        var chatLink = DeepLink.BuildMessageLink("11", "kira", "m1");
        Assert.True(DeepLink.TryParse(new Uri(chatLink), out var target));
        Assert.Equal("kira", target!.ChatId);
        Assert.Equal("m1", target.MessageId);

        var spaceLink = DeepLink.BuildMessageLink("space", "s1", "m2", "t1");
        Assert.True(DeepLink.TryParse(new Uri(spaceLink), out target));
        Assert.Equal("s1", target!.ChatId);
        Assert.Equal("t1", target.TopicId);
        Assert.Equal("m2", target.MessageId);
    }

    [Fact]
    public void TryParse_RejectsUnknownSchemeOrPath()
    {
        Assert.False(DeepLink.TryParse(new Uri("https://chat.example/invite/abcdef123456"), out _));
        Assert.False(DeepLink.TryParse(new Uri("securechat://unknown/1"), out _));
    }

    [Fact]
    public void CallLink_RoundTrips_WithKeyInFragmentOnly()
    {
        var callId = new string('a', 32);
        var key = new string('k', 43);
        var link = DeepLink.BuildCallLink(callId, key, video: true);
        Assert.Contains("#k=" + key, link);
        Assert.DoesNotContain("?" + key, link);
        var head = link.Split('#')[0];
        Assert.DoesNotContain(key, head);
        Assert.True(DeepLink.TryParseCallLink(link, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(callId, parsed!.CallId);
        Assert.Equal(key, parsed.Key);
        Assert.True(parsed.Video);
    }

    [Fact]
    public void CallLink_WithoutKey_IsRejected()
    {
        Assert.False(DeepLink.TryParseCallLink("securechat://call/" + new string('a', 32), out _));
        Assert.False(DeepLink.TryParseCallLink("securechat://call/" + new string('a', 32) + "#k=short", out _));
    }
}
