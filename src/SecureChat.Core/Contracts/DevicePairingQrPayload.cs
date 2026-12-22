using System.Text;
using System.Text.Json;
using SecureChat.Core.Crypto;

namespace SecureChat.Core.Contracts;

/// <summary>Содержимое QR-кода «Войти на новом устройстве».</summary>
public sealed class DevicePairingQrPayload
{
    public const string Prefix = "securechat:pair:";
    private const int MaxLength = 1024;

    public int Version { get; set; } = 1;
    public string ServerUrl { get; set; } = string.Empty;
    public string PairingId { get; set; } = string.Empty;
    public string EphemeralPublicKey { get; set; } = string.Empty;

    public string Encode()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(this);
        return Prefix + Convert.ToBase64String(json)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static DevicePairingQrPayload? TryDecode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        if (text.Length > MaxLength || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var raw = text[Prefix.Length..]
                .Replace('-', '+')
                .Replace('_', '/');
            raw = (raw.Length % 4) switch
            {
                2 => raw + "==",
                3 => raw + "=",
                0 => raw,
                _ => throw new FormatException()
            };
            var payload = JsonSerializer.Deserialize<DevicePairingQrPayload>(
                Convert.FromBase64String(raw));
            if (payload is null ||
                payload.Version != 1 ||
                payload.PairingId.Length is < 16 or > 64 ||
                !IsValidId(payload.PairingId) ||
                !IsValidServerUrl(payload.ServerUrl) ||
                !PublicKeyValidator.IsValidEncryptionKey(payload.EphemeralPublicKey))
            {
                return null;
            }

            return payload;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsValidId(string value) =>
        value.All(ch => char.IsAsciiHexDigit(ch));

    private static bool IsValidServerUrl(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) &&
               string.IsNullOrEmpty(uri.UserInfo) &&
               value!.Length <= 256;
    }
}
