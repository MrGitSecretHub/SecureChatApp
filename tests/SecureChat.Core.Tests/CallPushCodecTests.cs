using SecureChat.Core.Contracts;

namespace SecureChat.Core.Tests;

public sealed class CallPushCodecTests
{
    [Fact]
    public void RoundTripsInviteWithUnicodeGroupTitle()
    {
        var payload = new CallPushPayload
        {
            Kind = CallPushKinds.Invite,
            CallId = "call-123",
            FromUserId = "user-1",
            FromUsername = "alice",
            Video = true,
            Group = true,
            GroupTitle = "Семья ❤️",
            SpaceId = "space-1",
            TopicId = "topic-9"
        };

        var encoded = CallPushCodec.Encode(payload);
        Assert.StartsWith(CallPushCodec.Prefix, encoded);
        Assert.True(CallPushCodec.TryDecode(encoded, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal(payload.Kind, decoded!.Kind);
        Assert.Equal(payload.CallId, decoded.CallId);
        Assert.Equal(payload.FromUserId, decoded.FromUserId);
        Assert.Equal(payload.FromUsername, decoded.FromUsername);
        Assert.True(decoded.Video);
        Assert.True(decoded.Group);
        Assert.Equal(payload.GroupTitle, decoded.GroupTitle);
        Assert.Equal(payload.SpaceId, decoded.SpaceId);
        Assert.Equal(payload.TopicId, decoded.TopicId);
    }

    [Fact]
    public void RoundTripsCancelWithoutRejectedPrefix()
    {
        var payload = new CallPushPayload
        {
            Kind = CallPushKinds.Cancel,
            CallId = "call-456"
        };

        Assert.True(CallPushCodec.TryDecode(CallPushCodec.Encode(payload), out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal(CallPushKinds.Cancel, decoded!.Kind);
        Assert.Equal("call-456", decoded.CallId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("New message from alice")]
    [InlineData("SCALL1:")]
    [InlineData("SCALL1:not-base64!")]
    [InlineData("SCALL1:AAAA")]
    public void RejectsForeignOrMalformedValues(string? raw)
    {
        Assert.False(CallPushCodec.TryDecode(raw, out _));
    }
}
