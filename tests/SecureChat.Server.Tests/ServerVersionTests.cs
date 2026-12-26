using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

public sealed class ServerVersionTests
{
    [Fact]
    public void ReportsSemanticVersionFromAssembly()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", ServerVersion.Current);
        Assert.Equal("3.18.10", ServerVersion.Current);
        Assert.Matches(@"^\d+\.\d+\.\d+$", ServerVersion.MinClientVersion);
    }

    [Theory]
    [InlineData("3.17.4", true)]
    [InlineData("v3.17.4", true)]
    [InlineData("3.17.5", true)]
    [InlineData("3.18.0", true)]
    [InlineData("3.17.3", false)]
    [InlineData("3.17.1", false)]
    [InlineData("3.16.0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("not-a-version", false)]
    public void ComparesClientVersionWithMinimum(string? clientVersion, bool expected)
    {
        Assert.Equal(expected, ServerVersion.IsClientVersionSupported(clientVersion));
    }
}
