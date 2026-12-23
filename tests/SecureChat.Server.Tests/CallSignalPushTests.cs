using SecureChat.Core.Contracts;
using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

public sealed class CallSignalPushTests
{
    [Fact]
    public void BuildsGroupInvitePayload()
    {
        var payload = CallSignalPush.TryBuildPayload(
            """{"type":"groupInvite","callId":"c1","video":true,"groupTitle":"Семья","spaceId":"s1","topicId":"t2"}""",
            "u1",
            "alice");

        Assert.NotNull(payload);
        Assert.Equal(CallPushKinds.Invite, payload!.Kind);
        Assert.Equal("c1", payload.CallId);
        Assert.Equal("u1", payload.FromUserId);
        Assert.Equal("alice", payload.FromUsername);
        Assert.True(payload.Video);
        Assert.True(payload.Group);
        Assert.Equal("Семья", payload.GroupTitle);
        Assert.Equal("s1", payload.SpaceId);
        Assert.Equal("t2", payload.TopicId);
    }

    [Fact]
    public void BuildsPrivateInvitePayload()
    {
        var payload = CallSignalPush.TryBuildPayload(
            """{"type":"invite","callId":"c2","video":false}""",
            "u1",
            "alice");

        Assert.NotNull(payload);
        Assert.Equal(CallPushKinds.Invite, payload!.Kind);
        Assert.False(payload.Video);
        Assert.False(payload.Group);
        Assert.Equal(string.Empty, payload.GroupTitle);
    }

    [Theory]
    [InlineData("end")]
    [InlineData("decline")]
    [InlineData("groupEnd")]
    [InlineData("groupDecline")]
    public void BuildsCancelForTerminalSignals(string signalType)
    {
        var payload = CallSignalPush.TryBuildPayload(
            $$"""{"type":"{{signalType}}","callId":"c3"}""",
            "u1",
            "alice");

        Assert.NotNull(payload);
        Assert.Equal(CallPushKinds.Cancel, payload!.Kind);
        Assert.Equal("c3", payload.CallId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"type":"offer","callId":"c1"}""")]
    [InlineData("""{"type":"groupOffer","callId":"c1","sdp":{}}""")]
    [InlineData("""{"type":"ice","callId":"c1"}""")]
    [InlineData("""{"type":"invite"}""")]
    public void IgnoresNonRingingOrMalformedSignals(string signal)
    {
        Assert.Null(CallSignalPush.TryBuildPayload(signal, "u1", "alice"));
    }

    [Fact]
    public void TruncatesOversizedGroupMetadata()
    {
        var title = new string('x', 500);
        var payload = CallSignalPush.TryBuildPayload(
            $$"""{"type":"groupInvite","callId":"c1","groupTitle":"{{title}}"}""",
            "u1",
            "alice");

        Assert.NotNull(payload);
        Assert.Equal(160, payload!.GroupTitle.Length);
    }
}
