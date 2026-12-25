using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

public sealed class NtfySettingsTests
{
    [Fact]
    public void BuildWsUrl_ConvertsPublicHttpsUrl()
    {
        var ws = NtfySettings.BuildWsUrl("https://chat.example:8443/", "sc-abc123");
        Assert.Equal("wss://chat.example:8443/sc-abc123/ws", ws);
    }

    [Fact]
    public void BuildWsUrl_ConvertsHttpAndKeepsWsSchemes()
    {
        Assert.Equal("ws://127.0.0.1:2586/sc-t/ws", NtfySettings.BuildWsUrl("http://127.0.0.1:2586", "sc-t"));
        Assert.Equal("wss://ntfy.local/base/sc-t/ws", NtfySettings.BuildWsUrl("wss://ntfy.local/base", "sc-t"));
        Assert.Equal(string.Empty, NtfySettings.BuildWsUrl("", "sc-t"));
        Assert.Equal(string.Empty, NtfySettings.BuildWsUrl("https://chat.example", ""));
        Assert.Equal(string.Empty, NtfySettings.BuildWsUrl("ftp://chat.example", "sc-t"));
    }

    [Fact]
    public void Defaults_AreLocalAndNeutral()
    {
        Assert.StartsWith("http://127.0.0.1:", NtfySettings.DefaultBaseUrl);
        Assert.Equal("Новое сообщение", NtfySettings.NewMessageText);
        Assert.DoesNotContain("ntfy.sh", NtfySettings.DefaultBaseUrl);
    }
}
