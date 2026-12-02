using System.Text.Json;

namespace SecureChat.App.Services;

/// <summary>Данные контакта, закодированные в QR-коде.</summary>
public sealed record ContactQrPayload(
    string Username,
    string UserId,
    string EncryptionPublicKey,
    string SigningPublicKey,
    string Fingerprint,
    string ServerUrl)
{
    private const string Prefix = "securechat:contact:";
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public string Encode()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);
        return Prefix + Convert.ToBase64String(json);
    }

    public static bool TryDecode(string? text, out ContactQrPayload payload)
    {
        payload = null!;
        if (string.IsNullOrWhiteSpace(text) || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            var json = Convert.FromBase64String(text[Prefix.Length..].Trim());
            var result = JsonSerializer.Deserialize<ContactQrPayload>(json, JsonOptions);
            if (result is null || string.IsNullOrWhiteSpace(result.Username) ||
                string.IsNullOrWhiteSpace(result.SigningPublicKey))
            {
                return false;
            }
            payload = result;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
