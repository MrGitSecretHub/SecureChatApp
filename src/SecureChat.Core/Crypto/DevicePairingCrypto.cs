using System.Security.Cryptography;
using System.Text;
using SecureChat.Core.Contracts;

namespace SecureChat.Core.Crypto;

/// <summary>Одноразовая ECDH-пара для QR-привязки нового устройства.</summary>
public sealed class DevicePairingEphemeralKey
{
    public required string PublicKey { get; init; }
    public required string PrivateKey { get; init; }
}

/// <summary>
/// ECDH P-256 + HKDF-SHA256 + AES-256-GCM для передачи ключей идентичности
/// и токена новой сессии через сервер. Сервер видит только шифротекст.
/// </summary>
public static class DevicePairingCrypto
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static DevicePairingEphemeralKey CreateEphemeralKey()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return new DevicePairingEphemeralKey
        {
            PublicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            PrivateKey = Convert.ToBase64String(key.ExportPkcs8PrivateKey())
        };
    }

    /// <summary>Шифрует данные для получателя, зная его одноразовый публичный ключ.</summary>
    public static DevicePairingEncryptedBundle Encrypt(
        string senderPrivateKey,
        string recipientPublicKey,
        string pairingId,
        string plaintext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(senderPrivateKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientPublicKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(pairingId);

        using var sender = ECDiffieHellman.Create();
        sender.ImportPkcs8PrivateKey(Convert.FromBase64String(senderPrivateKey), out _);
        using var recipient = ECDiffieHellman.Create();
        recipient.ImportSubjectPublicKeyInfo(Convert.FromBase64String(recipientPublicKey), out _);

        var senderPublic = sender.ExportSubjectPublicKeyInfo();
        var recipientPublic = recipient.ExportSubjectPublicKeyInfo();
        var shared = sender.DeriveRawSecretAgreement(recipient.PublicKey);
        var salt = SHA256.HashData(Concat(senderPublic, recipientPublic));
        var info = Encoding.UTF8.GetBytes($"SecureChat/device-pair/v1|{pairingId}");
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, KeySize, salt, info);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(
                nonce,
                plain,
                cipher,
                tag,
                BuildAad(pairingId, senderPublic, recipientPublic));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(key);
        }

        return new DevicePairingEncryptedBundle
        {
            EphemeralPublicKey = Convert.ToBase64String(senderPublic),
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ciphertext = Convert.ToBase64String(cipher)
        };
    }

    /// <summary>Расшифровывает конверт собственным одноразовым приватным ключом.</summary>
    public static string Decrypt(
        string recipientPrivateKey,
        DevicePairingEncryptedBundle bundle,
        string pairingId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipientPrivateKey);
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentException.ThrowIfNullOrWhiteSpace(pairingId);

        using var recipient = ECDiffieHellman.Create();
        recipient.ImportPkcs8PrivateKey(Convert.FromBase64String(recipientPrivateKey), out _);
        using var sender = ECDiffieHellman.Create();
        sender.ImportSubjectPublicKeyInfo(Convert.FromBase64String(bundle.EphemeralPublicKey), out _);

        var senderPublic = sender.ExportSubjectPublicKeyInfo();
        var recipientPublic = recipient.ExportSubjectPublicKeyInfo();
        var shared = recipient.DeriveRawSecretAgreement(sender.PublicKey);
        var salt = SHA256.HashData(Concat(senderPublic, recipientPublic));
        var info = Encoding.UTF8.GetBytes($"SecureChat/device-pair/v1|{pairingId}");
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, KeySize, salt, info);
        var nonce = Convert.FromBase64String(bundle.Nonce);
        var tag = Convert.FromBase64String(bundle.Tag);
        var cipher = Convert.FromBase64String(bundle.Ciphertext);
        var plain = new byte[cipher.Length];

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(
                nonce,
                cipher,
                tag,
                plain,
                BuildAad(pairingId, senderPublic, recipientPublic));
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>6-значный код сверки (SAS), одинаковый на обоих устройствах.</summary>
    public static string DeriveSas(string ownPrivateKey, string peerPublicKey, string pairingId)
    {
        using var own = ECDiffieHellman.Create();
        own.ImportPkcs8PrivateKey(Convert.FromBase64String(ownPrivateKey), out _);
        using var peer = ECDiffieHellman.Create();
        peer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(peerPublicKey), out _);

        var ownPublic = own.ExportSubjectPublicKeyInfo();
        var peerPublic = peer.ExportSubjectPublicKeyInfo();
        var shared = own.DeriveRawSecretAgreement(peer.PublicKey);
        // Соль не зависит от того, кто отправитель, а кто получатель — иначе
        // код сверки на двух устройствах не совпадёт.
        var first = CompareBytes(ownPublic, peerPublic) <= 0 ? ownPublic : peerPublic;
        var second = ReferenceEquals(first, ownPublic) ? peerPublic : ownPublic;
        var salt = SHA256.HashData(Concat(first, second));
        var info = Encoding.UTF8.GetBytes($"SecureChat/device-pair-sas/v1|{pairingId}");
        var derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 4, salt, info);
        try
        {
            var value = ((uint)derived[0] << 24) | ((uint)derived[1] << 16) |
                        ((uint)derived[2] << 8) | derived[3];
            return (value % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(derived);
        }
    }

    private static byte[] Concat(byte[] left, byte[] right)
    {
        var result = new byte[left.Length + right.Length];
        Buffer.BlockCopy(left, 0, result, 0, left.Length);
        Buffer.BlockCopy(right, 0, result, left.Length, right.Length);
        return result;
    }

    private static int CompareBytes(byte[] left, byte[] right)
    {
        var length = Math.Min(left.Length, right.Length);
        for (var i = 0; i < length; i++)
        {
            var diff = left[i].CompareTo(right[i]);
            if (diff != 0) return diff;
        }
        return left.Length.CompareTo(right.Length);
    }

    private static byte[] BuildAad(string pairingId, byte[] senderPublic, byte[] recipientPublic) =>
        Encoding.UTF8.GetBytes(
            $"SecureChat/device-pair/v1|{pairingId}|" +
            $"{Convert.ToBase64String(senderPublic)}|{Convert.ToBase64String(recipientPublic)}");
}
