using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using SecureChat.Server.Data;

namespace SecureChat.Server.Services;

/// <summary>
/// Хранит приглашения по хэшу токена. Исходный токен возвращается только
/// администратору пространства и лежит в БД в зашифрованном виде.
/// </summary>
public sealed class InviteTokenProtection
{
    private static readonly byte[] Aad = Encoding.UTF8.GetBytes("SecureChat.InviteToken.v1");
    private readonly byte[] _key;

    public InviteTokenProtection(IConfiguration configuration, IHostEnvironment environment)
    {
        var dataDirectory = ServerDataPaths.ResolveDataDirectory(environment);
        var keyPath = configuration["Invites:KeyPath"]
            ?? Path.Combine(dataDirectory, "invite.key");

        if (File.Exists(keyPath))
        {
            var stored = File.ReadAllText(keyPath).Trim();
            _key = Convert.FromBase64String(stored);
            RestrictPermissions(keyPath);
            if (_key.Length != 32)
            {
                throw new InvalidDataException("Некорректный ключ шифрования приглашений.");
            }

            return;
        }

        _key = RandomNumberGenerator.GetBytes(32);
        Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
        File.WriteAllText(keyPath, Convert.ToBase64String(_key));
        RestrictPermissions(keyPath);
    }

    private static void RestrictPermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // Файл уже создан; ошибка не должна мешать запуску сервера.
            }
        }
    }

    public string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()))).ToLowerInvariant();

    public string Encrypt(string token)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(token.Trim());
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(_key, 16))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Aad);
        }

        var result = new byte[nonce.Length + tag.Length + ciphertext.Length];
        nonce.CopyTo(result, 0);
        tag.CopyTo(result, nonce.Length);
        ciphertext.CopyTo(result, nonce.Length + tag.Length);
        CryptographicOperations.ZeroMemory(plaintext);
        return Convert.ToBase64String(result);
    }

    public string? Decrypt(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(payload);
            if (bytes.Length < 12 + 16)
            {
                return null;
            }

            var nonce = bytes.AsSpan(0, 12);
            var tag = bytes.AsSpan(12, 16);
            var ciphertext = bytes.AsSpan(28);
            var plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Aad);
            return Encoding.UTF8.GetString(plaintext);
        }
        catch
        {
            return null;
        }
    }
}
