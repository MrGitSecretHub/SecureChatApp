using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using SecureChat.Core.Contracts;

namespace SecureChat.Server.Services;

/// <summary>
/// Выдаёт временные TURN-credentials по схеме coturn REST API:
/// username = expiry:userId, credential = base64(HMAC-SHA1(sharedSecret, username)).
/// </summary>
public sealed class TurnCredentialService
{
    private const int MinTtlSeconds = 60;
    private const int MaxTtlSeconds = 24 * 60 * 60;

    private readonly byte[] _secret;
    private readonly string[] _urls;
    private readonly string[] _stunUrls;
    private readonly int _ttlSeconds;

    public TurnCredentialService(IConfiguration configuration)
    {
        var section = configuration.GetSection("Turn");
        var secret = section["SharedSecret"] ?? string.Empty;
        _secret = string.IsNullOrWhiteSpace(secret)
            ? Array.Empty<byte>()
            : Encoding.UTF8.GetBytes(secret.Trim());
        _urls = section.GetSection("Urls").GetChildren()
            .Select(item => item.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();
        _stunUrls = section.GetSection("StunUrls").GetChildren()
            .Select(item => item.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();
        _ttlSeconds = int.TryParse(section["TtlSeconds"], out var ttl)
            ? Math.Clamp(ttl, MinTtlSeconds, MaxTtlSeconds)
            : 3600;
    }

    public bool IsConfigured => _secret.Length > 0 && _urls.Length > 0;

    public TurnCredentialsDto CreateCredentials(string userId)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("TURN не настроен.");
        }

        var expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + _ttlSeconds;
        var username = $"{expires}:{userId}";
        using var hmac = new HMACSHA1(_secret);
        var credential = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(username)));
        return new TurnCredentialsDto
        {
            Urls = _urls,
            StunUrls = _stunUrls,
            Username = username,
            Credential = credential,
            TtlSeconds = _ttlSeconds,
            ExpiresAtUnixMs = expires * 1000L
        };
    }
}
