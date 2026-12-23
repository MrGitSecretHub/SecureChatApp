using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using SecureChat.Server.Services;

namespace SecureChat.Server.Tests;

public sealed class InviteTokenProtectionTests
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "invite-tests-" + Guid.NewGuid().ToString("N"));

    private InviteTokenProtection CreateProtection()
    {
        var configuration = new ConfigurationBuilder().Build();
        var environment = new TestHostEnvironment { ContentRootPath = _directory };
        return new InviteTokenProtection(configuration, environment);
    }

    [Fact]
    public void Hash_IsStable_AndDoesNotContainToken()
    {
        var protection = CreateProtection();
        const string token = "a1b2c3d4e5f60718293a4b5c";

        var first = protection.Hash(token);
        var second = protection.Hash(token);

        Assert.Equal(first, second);
        Assert.Equal(64, first.Length);
        Assert.False(first.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public void EncryptDecrypt_RoundTrip()
    {
        var protection = CreateProtection();
        const string token = "a1b2c3d4e5f60718293a4b5c";

        var encrypted = protection.Encrypt(token);

        Assert.NotEqual(token, encrypted);
        Assert.Equal(token, protection.Decrypt(encrypted));
    }

    [Fact]
    public void Encrypt_UsesFreshNonce()
    {
        var protection = CreateProtection();
        const string token = "a1b2c3d4e5f60718293a4b5c";

        var first = protection.Encrypt(token);
        var second = protection.Encrypt(token);

        Assert.NotEqual(first, second);
        Assert.Equal(token, protection.Decrypt(first));
        Assert.Equal(token, protection.Decrypt(second));
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Tests";
        public string ApplicationName { get; set; } = "SecureChat.Server.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
