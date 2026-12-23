using System.Security.Cryptography;
using System.Text;

namespace SecureChat.Core.Crypto;

/// <summary>
/// Ключ синхронизации собственных устройств, выводимый из ключа идентичности
/// (ECDH private key). Все устройства одного аккаунта имеют одинаковую
/// идентичность, поэтому могут расшифровывать архив/метаданные, а сервер — нет.
/// </summary>
public static class DeviceSyncCrypto
{
    private const string Prefix = "SCSYNC1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static byte[] DeriveKey(IdentityKeys identity, string username)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);

        var ikm = Encoding.UTF8.GetBytes(identity.EncryptionPrivateKey);
        var salt = SHA256.HashData(Encoding.UTF8.GetBytes("SecureChat/device-sync-salt/v1"));
        var info = BuildContext(username);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, info);
        CryptographicOperations.ZeroMemory(ikm);
        return key;
    }

    private static byte[] BuildContext(string username) =>
        Encoding.UTF8.GetBytes(
            $"SecureChat/device-sync/v1|{username.Trim().ToLowerInvariant()}");

    public static string Encrypt(IdentityKeys identity, string username, byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var key = DeriveKey(identity, username);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var cipher = new byte[plaintext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, cipher, tag, BuildContext(username));
            var result = new byte[NonceSize + TagSize + cipher.Length];
            Buffer.BlockCopy(nonce, 0, result, 0, NonceSize);
            Buffer.BlockCopy(tag, 0, result, NonceSize, TagSize);
            Buffer.BlockCopy(cipher, 0, result, NonceSize + TagSize, cipher.Length);
            return Prefix + Convert.ToBase64String(result);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] Decrypt(IdentityKeys identity, string username, string payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        if (!payload.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("Неизвестный формат синхронизации.");
        }

        var data = Convert.FromBase64String(payload[Prefix.Length..]);
        if (data.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("Данные синхронизации повреждены.");
        }

        var key = DeriveKey(identity, username);
        var plain = new byte[data.Length - NonceSize - TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(
                data.AsSpan(0, NonceSize),
                data.AsSpan(NonceSize + TagSize),
                data.AsSpan(NonceSize, TagSize),
                plain,
                BuildContext(username));
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static string EncryptText(IdentityKeys identity, string username, string plaintext) =>
        Encrypt(identity, username, Encoding.UTF8.GetBytes(plaintext));

    public static string DecryptText(IdentityKeys identity, string username, string payload) =>
        Encoding.UTF8.GetString(Decrypt(identity, username, payload));
}
