using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SecureChat.Core.Contracts;

namespace SecureChat.Server.Services;

/// <summary>
/// Выдача краткоживущих JWT для подключения к LiveKit SFU.
/// Секрет LiveKit читается из конфигурации сервера (LiveKit:ApiSecret) и никогда не покидает VPS.
/// </summary>
public sealed class SfuTokenService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _url;
    private readonly string _apiKey;
    private readonly byte[] _apiSecret;

    public SfuTokenService(IConfiguration configuration)
    {
        _url = (configuration["LiveKit:Url"] ?? string.Empty).Trim();
        _apiKey = (configuration["LiveKit:ApiKey"] ?? string.Empty).Trim();
        var secret = (configuration["LiveKit:ApiSecret"] ?? string.Empty).Trim();
        _apiSecret = string.IsNullOrEmpty(secret) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(secret);
    }

    public bool IsConfigured =>
        _url.Length > 0 && _apiKey.Length > 0 && _apiSecret.Length > 0;

    public string Url => _url;

    public SfuTokenDto CreateToken(string userId, string username, string callId, string? displayName = null, int ttlSeconds = 3600)
    {
        var normalizedCallId = new string(callId.Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_').ToArray());
        if (normalizedCallId.Length == 0)
        {
            normalizedCallId = Guid.NewGuid().ToString("N");
        }
        var room = "call-" + normalizedCallId;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var name = string.IsNullOrWhiteSpace(displayName) ? username : displayName!;
        var header = new Dictionary<string, object?>
        {
            ["alg"] = "HS256",
            ["typ"] = "JWT"
        };
        var payload = new Dictionary<string, object?>
        {
            ["iss"] = _apiKey,
            ["sub"] = userId,
            ["name"] = name,
            ["username"] = username,
            ["nbf"] = now - 5,
            ["exp"] = now + ttlSeconds,
            ["video"] = new Dictionary<string, object?>
            {
                ["roomJoin"] = true,
                ["room"] = room,
                ["canPublish"] = true,
                ["canSubscribe"] = true,
                ["canPublishData"] = true
            }
        };
        var headerPart = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(header, JsonOptions));
        var payloadPart = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));
        var signingInput = Encoding.ASCII.GetBytes(headerPart + "." + payloadPart);
        using var hmac = new HMACSHA256(_apiSecret);
        var signature = Base64UrlEncode(hmac.ComputeHash(signingInput));
        return new SfuTokenDto
        {
            Url = _url,
            Token = headerPart + "." + payloadPart + "." + signature,
            Room = room,
            TtlSeconds = ttlSeconds
        };
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
