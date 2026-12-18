using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

public sealed class TurnCredentialServiceTests
{
    private const string Secret = "test-shared-secret";

    [Fact]
    public void CreateCredentials_UsesRestApiHmac()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Turn:SharedSecret"] = Secret,
                ["Turn:TtlSeconds"] = "600",
                ["Turn:Urls:0"] = "turn:127.0.0.1:3478?transport=udp",
                ["Turn:StunUrls:0"] = "stun:127.0.0.1:3478"
            })
            .Build();
        var service = new TurnCredentialService(configuration);

        var credentials = service.CreateCredentials("user-1");

        Assert.True(service.IsConfigured);
        var expiry = long.Parse(credentials.Username.Split(':')[0]);
        Assert.Equal(expiry * 1000, credentials.ExpiresAtUnixMs);
        Assert.EndsWith(":user-1", credentials.Username, StringComparison.Ordinal);
        Assert.Equal(600, credentials.TtlSeconds);
        Assert.Equal(new[] { "turn:127.0.0.1:3478?transport=udp" }, credentials.Urls);
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(Secret));
        var expected = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(credentials.Username)));
        Assert.Equal(expected, credentials.Credential);
    }

    [Fact]
    public void NotConfigured_WhenSecretMissing()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Turn:SharedSecret"] = "",
                ["Turn:Urls:0"] = "turn:127.0.0.1:3478"
            })
            .Build();
        var service = new TurnCredentialService(configuration);

        Assert.False(service.IsConfigured);
        Assert.Throws<InvalidOperationException>(() => service.CreateCredentials("user"));
    }
}
