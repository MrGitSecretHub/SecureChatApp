using System.Security.Cryptography;
using System.Text.Json;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Services;

/// <summary>Содержимое зашифрованного конверта с ключом E2EE-звонка.</summary>
public sealed class CallKeyPayload
{
    public string CallId { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
}

/// <summary>
/// Ключ сквозного шифрования группового звонка (LiveKit SFrame E2EE).
/// Ключ никогда не передаётся серверу в открытом виде: для приглашённых
/// участников он заворачивается в E2E-конверт MessageCrypto (ECDH P-256 + AES-GCM),
/// а для звонков по ссылке передаётся в fragment ссылки (не уходит на сервер).
/// </summary>
public static class CallE2ee
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string CreateKey()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static bool IsValidKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) &&
        key.Length is >= 32 and <= 128 &&
        key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '=');

    public static EncryptedEnvelope Wrap(
        IdentityKeys identity,
        UserProfileDto sender,
        UserProfileDto recipient,
        string callId,
        string key,
        long sentAtUnixMs)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentException.ThrowIfNullOrWhiteSpace(callId);
        if (!IsValidKey(key))
        {
            throw new ArgumentException("Некорректный ключ звонка.", nameof(key));
        }

        var payload = JsonSerializer.Serialize(new CallKeyPayload
        {
            CallId = callId,
            Key = key
        }, JsonOptions);

        using var signingKey = identity.CreateSigningKey();
        return MessageCrypto.Encrypt(
            Guid.NewGuid().ToString("N"),
            sender.Id,
            sender.Username,
            recipient.Id,
            recipient.Username,
            sentAtUnixMs,
            payload,
            recipient.EncryptionPublicKey,
            signingKey,
            expireAtUnixMs: sentAtUnixMs + (long)TimeSpan.FromHours(1).TotalMilliseconds);
    }

    public static string Unwrap(
        EncryptedEnvelope envelope,
        IdentityKeys identity,
        string selfId,
        string senderId,
        UserProfileDto sender,
        string expectedCallId)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(sender);
        if (!string.Equals(envelope.RecipientId, selfId, StringComparison.Ordinal) ||
            !string.Equals(envelope.SenderId, senderId, StringComparison.Ordinal) ||
            !string.Equals(sender.Id, senderId, StringComparison.Ordinal))
        {
            throw new CryptographicException("Конверт ключа звонка адресован не этому участнику.");
        }

        var json = MessageCrypto.Decrypt(
            envelope,
            identity.EncryptionPrivateKey,
            sender.SigningPublicKey);
        var payload = JsonSerializer.Deserialize<CallKeyPayload>(json, JsonOptions);
        if (payload is null ||
            !string.Equals(payload.CallId, expectedCallId, StringComparison.Ordinal) ||
            !IsValidKey(payload.Key))
        {
            throw new CryptographicException("Ключ звонка не подходит к этому вызову.");
        }

        return payload.Key;
    }
}
