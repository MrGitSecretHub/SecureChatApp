using System.Security.Cryptography;
using System.Text;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Services;

/// <summary>
/// Обёртка над <see cref="MediaCrypto"/>: на Android большие вложения
/// расшифровываются через Java Cipher небольшими порциями, чтобы JNI не
/// копировал весь 100-мегабайтный файл двумя дополнительными массивами.
/// </summary>
public static class PlatformMediaCrypto
{
    public static MediaEncryptionResult Encrypt(byte[] plaintext, string mediaId)
    {
#if ANDROID
        if (plaintext.Length >= 8 * 1024 * 1024)
        {
            return EncryptAndroid(plaintext, mediaId);
        }
#endif
        return MediaCrypto.Encrypt(plaintext, mediaId);
    }

    public static byte[] Decrypt(
        string mediaId,
        byte[] ciphertext,
        string keyBase64,
        string nonceBase64,
        string tagBase64)
    {
#if ANDROID
        if (ciphertext.Length >= 8 * 1024 * 1024)
        {
            return DecryptAndroid(mediaId, ciphertext, keyBase64, nonceBase64, tagBase64);
        }
#endif
        return MediaCrypto.Decrypt(mediaId, ciphertext, keyBase64, nonceBase64, tagBase64);
    }

#if ANDROID
    private static MediaEncryptionResult EncryptAndroid(byte[] plaintext, string mediaId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaId);

        var key = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        try
        {
            const int chunkSize = 1024 * 1024;
            var buffer = new byte[chunkSize];
            using var keySpec = new Javax.Crypto.Spec.SecretKeySpec(key, "AES");
            using var gcmSpec = new Javax.Crypto.Spec.GCMParameterSpec(128, nonce);
            using var cipher = Javax.Crypto.Cipher.GetInstance("AES/GCM/NoPadding");
            cipher.Init(Javax.Crypto.CipherMode.EncryptMode, keySpec, gcmSpec);
            cipher.UpdateAAD(Encoding.UTF8.GetBytes($"SecureChat/v1/media|{mediaId}"));

            var written = 0;
            for (var offset = 0; offset < plaintext.Length; offset += chunkSize)
            {
                var length = Math.Min(chunkSize, plaintext.Length - offset);
                Buffer.BlockCopy(plaintext, offset, buffer, 0, length);
                var part = cipher.Update(buffer, 0, length);
                if (part is { Length: > 0 })
                {
                    if (written + part.Length > ciphertext.Length)
                    {
                        throw new CryptographicException("Некорректный размер вложения.");
                    }

                    Buffer.BlockCopy(part, 0, ciphertext, written, part.Length);
                    written += part.Length;
                }
            }

            var final = cipher.DoFinal();
            if (final is null || final.Length < tag.Length)
            {
                throw new CryptographicException("Не удалось зашифровать вложение.");
            }

            var tail = final.Length - tag.Length;
            if (tail > 0)
            {
                if (written + tail > ciphertext.Length)
                {
                    throw new CryptographicException("Некорректный размер вложения.");
                }

                Buffer.BlockCopy(final, 0, ciphertext, written, tail);
                written += tail;
            }

            Buffer.BlockCopy(final, tail, tag, 0, tag.Length);
            if (written != ciphertext.Length)
            {
                throw new CryptographicException("Некорректный размер вложения.");
            }

            return new MediaEncryptionResult
            {
                Ciphertext = ciphertext,
                Key = Convert.ToBase64String(key),
                Nonce = Convert.ToBase64String(nonce),
                Tag = Convert.ToBase64String(tag)
            };
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
        catch (Exception ex)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new CryptographicException("Не удалось зашифровать вложение.", ex);
        }
    }

    private static byte[] DecryptAndroid(
        string mediaId,
        byte[] ciphertext,
        string keyBase64,
        string nonceBase64,
        string tagBase64)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaId);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyBase64);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonceBase64);
        ArgumentException.ThrowIfNullOrWhiteSpace(tagBase64);

        var key = Convert.FromBase64String(keyBase64);
        var nonce = Convert.FromBase64String(nonceBase64);
        var tag = Convert.FromBase64String(tagBase64);
        if (key.Length != 32 || nonce.Length != 12 || tag.Length != 16)
        {
            throw new CryptographicException("Некорректные параметры шифрования вложения.");
        }

        var plaintext = new byte[ciphertext.Length];
        const int chunkSize = 1024 * 1024;
        var buffer = new byte[chunkSize];
        try
        {
            using var keySpec = new Javax.Crypto.Spec.SecretKeySpec(key, "AES");
            using var gcmSpec = new Javax.Crypto.Spec.GCMParameterSpec(128, nonce);
            using var cipher = Javax.Crypto.Cipher.GetInstance("AES/GCM/NoPadding");
            cipher.Init(Javax.Crypto.CipherMode.DecryptMode, keySpec, gcmSpec);
            cipher.UpdateAAD(Encoding.UTF8.GetBytes($"SecureChat/v1/media|{mediaId}"));

            var written = 0;
            for (var offset = 0; offset < ciphertext.Length; offset += chunkSize)
            {
                var length = Math.Min(chunkSize, ciphertext.Length - offset);
                Buffer.BlockCopy(ciphertext, offset, buffer, 0, length);
                var part = cipher.Update(buffer, 0, length);
                if (part is { Length: > 0 })
                {
                    if (written + part.Length > plaintext.Length)
                    {
                        throw new CryptographicException("Некорректный размер вложения.");
                    }

                    Buffer.BlockCopy(part, 0, plaintext, written, part.Length);
                    written += part.Length;
                }
            }

            var final = cipher.DoFinal(tag);
            if (final is { Length: > 0 })
            {
                if (written + final.Length != plaintext.Length)
                {
                    throw new CryptographicException("Некорректный размер вложения.");
                }

                Buffer.BlockCopy(final, 0, plaintext, written, final.Length);
                written += final.Length;
            }

            if (written != plaintext.Length)
            {
                throw new CryptographicException("Некорректный размер вложения.");
            }

            return plaintext;
        }
        catch (CryptographicException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new CryptographicException("Не удалось расшифровать вложение.", ex);
        }
    }
#endif
}
