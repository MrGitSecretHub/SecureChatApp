using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SecureChat.App.Services;

public static class VaultItemTypes
{
    public const string Note = "note";
    public const string Password = "password";
    public const string File = "file";
}

public sealed class VaultItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = VaultItemTypes.Note;
    public string Title { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string Login { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string FileBase64 { get; set; } = string.Empty;
    public long Size { get; set; }
    public long UpdatedAtUnixMs { get; set; }

    public VaultItem Clone() => new()
    {
        Id = Id,
        Type = Type,
        Title = Title,
        Text = Text,
        Login = Login,
        Password = Password,
        Url = Url,
        FileName = FileName,
        ContentType = ContentType,
        FileBase64 = FileBase64,
        Size = Size,
        UpdatedAtUnixMs = UpdatedAtUnixMs
    };
}

/// <summary>
/// Локальный сейф: заметки, пароли и файлы. Всё лежит в зашифрованном
/// AES-GCM файле приложения; ключ хранится в SecretStore устройства и
/// на сервер ничего не отправляется.
/// </summary>
public sealed class VaultService
{
    private const string VaultKeyName = "vault.key";
    private const string VaultFileName = "vault.dat";
    private const byte FormatVersion = 1;
    private static readonly byte[] Aad = Encoding.UTF8.GetBytes("SecureChat.Vault.v1");

    private readonly SecretStore _secrets = AppServices.Get<SecretStore>();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<VaultItem>? _items;

    private static string VaultPath => Path.Combine(FileSystem.AppDataDirectory, VaultFileName);

    public async Task<IReadOnlyList<VaultItem>> GetItemsAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await EnsureLoadedAsync();
            return _items!.OrderByDescending(item => item.UpdatedAtUnixMs).Select(item => item.Clone()).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<VaultItem?> GetItemAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            await EnsureLoadedAsync();
            return _items!.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal))?.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveItemAsync(VaultItem item)
    {
        await _gate.WaitAsync();
        try
        {
            await EnsureLoadedAsync();
            item.UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var index = _items!.FindIndex(existing => string.Equals(existing.Id, item.Id, StringComparison.Ordinal));
            if (index >= 0)
            {
                _items[index] = item.Clone();
            }
            else
            {
                _items.Add(item.Clone());
            }

            await PersistAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteItemAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            await EnsureLoadedAsync();
            if (_items!.RemoveAll(item => string.Equals(item.Id, id, StringComparison.Ordinal)) == 0)
            {
                return false;
            }

            await PersistAsync();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Сбрасывает расшифрованные данные из памяти (при блокировке/закрытии сейфа).</summary>
    public void ClearCache()
    {
        _gate.Wait();
        try
        {
            _items = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureLoadedAsync()
    {
        if (_items is not null)
        {
            return;
        }

        var key = await GetOrCreateKeyAsync();
        var path = VaultPath;
        if (!File.Exists(path))
        {
            _items = new List<VaultItem>();
            return;
        }

        try
        {
            var payload = await File.ReadAllBytesAsync(path);
            if (payload.Length < 1 + 12 + 16)
            {
                _items = new List<VaultItem>();
                return;
            }

            var version = payload[0];
            if (version != FormatVersion)
            {
                _items = new List<VaultItem>();
                return;
            }

            var nonce = payload.AsSpan(1, 12);
            var tag = payload.AsSpan(13, 16);
            var ciphertext = payload.AsSpan(29);
            var plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Aad);
            _items = JsonSerializer.Deserialize<List<VaultItem>>(plaintext) ?? new List<VaultItem>();
            CryptographicOperations.ZeroMemory(plaintext);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            _items = new List<VaultItem>();
        }
    }

    private async Task PersistAsync()
    {
        var key = await GetOrCreateKeyAsync();
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(_items ?? new List<VaultItem>());
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Aad);
        }

        var payload = new byte[1 + nonce.Length + tag.Length + ciphertext.Length];
        payload[0] = FormatVersion;
        nonce.CopyTo(payload, 1);
        tag.CopyTo(payload, 13);
        ciphertext.CopyTo(payload, 29);
        CryptographicOperations.ZeroMemory(plaintext);

        var path = VaultPath;
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, payload);
        File.Move(temp, path, overwrite: true);
    }

    private async Task<byte[]> GetOrCreateKeyAsync()
    {
        var stored = await _secrets.GetAsync(VaultKeyName);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            var existing = Convert.FromBase64String(stored);
            if (existing.Length == 32)
            {
                return existing;
            }
        }

        var key = RandomNumberGenerator.GetBytes(32);
        await _secrets.SetAsync(VaultKeyName, Convert.ToBase64String(key));
        return key;
    }
}
