using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SecureChat.App.Services;

/// <summary>
/// Шифрованное хранилище секретов устройства.
/// Windows — DPAPI (CurrentUser), Android — AES-GCM с ключом в Android Keystore.
/// Файл с зашифрованными значениями лежит в приватной папке приложения.
/// </summary>
public sealed partial class SecretStore
{
    private static readonly byte[] Entropy =
        SHA256.HashData(Encoding.UTF8.GetBytes("SecureChat.SecretStore.v1"));

    private readonly SemaphoreSlim _lock = new(1, 1);
    private Dictionary<string, string>? _values;
    // Зашифрованные значения, прочитанные с диска или успешно сохранённые,
    // вместе с исходным открытым текстом. Позволяет не перешифровывать все
    // записи хранилища при каждом сохранении — только реально изменённые.
    private Dictionary<string, string>? _protectedValues;
    private Dictionary<string, string>? _protectedPlainValues;

    private static string FilePath =>
        Path.Combine(FileSystem.AppDataDirectory, "securechat.secrets.json");

    public async Task<string?> GetAsync(string key)
    {
        var values = await GetManyAsync(new[] { key }).ConfigureAwait(false);
        return values.TryGetValue(key, out var value) ? value : null;
    }

    /// <summary>
    /// Читает несколько ключей за один захват блокировки и одно обращение
    /// к файлу хранилища. Для отсутствующих ключей возвращается null.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string?>> GetManyAsync(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var requested = keys.ToArray();
        var result = new Dictionary<string, string?>(requested.Length, StringComparer.Ordinal);

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var values = await LoadAsync().ConfigureAwait(false);
            foreach (var key in requested)
            {
                result[key] = values.TryGetValue(key, out var value) ? value : null;
            }
        }
        finally
        {
            _lock.Release();
        }

        return result;
    }

    public async Task SetAsync(string key, string value)
    {
        await SetManyAsync(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [key] = value
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Записывает несколько ключей за один захват блокировки и одну атомарную
    /// перезапись файла. Неизменённые значения переиспользуют зашифрованные
    /// байты из кэша, поэтому шифруются только изменившиеся/новые ключи.
    /// </summary>
    public async Task SetManyAsync(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var updates = values.ToArray();
        if (updates.Length == 0)
        {
            return;
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = await LoadAsync().ConfigureAwait(false);
            foreach (var pair in updates)
            {
                current[pair.Key] = pair.Value;
            }

            await SaveAsync(current).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RemoveAsync(string key)
    {
        await RemoveManyAsync(new[] { key }).ConfigureAwait(false);
    }

    /// <summary>
    /// Удаляет несколько ключей за один захват блокировки; файл перезаписывается
    /// один раз и только если действительно что-то удалено.
    /// </summary>
    public async Task RemoveManyAsync(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var targets = keys.ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var values = await LoadAsync().ConfigureAwait(false);
            var removed = false;
            foreach (var key in targets)
            {
                removed |= values.Remove(key);
            }

            if (removed)
            {
                await SaveAsync(values).ConfigureAwait(false);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ClearAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            _values = new Dictionary<string, string>(StringComparer.Ordinal);
            _protectedValues = new Dictionary<string, string>(StringComparer.Ordinal);
            _protectedPlainValues = new Dictionary<string, string>(StringComparer.Ordinal);
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<Dictionary<string, string>> LoadAsync()
    {
        if (_values is not null)
        {
            return _values;
        }

        // Чтение и расшифровка всего файла — потенциально тяжёлая операция
        // (DPAPI/Keystore), поэтому выполняем её вне UI-потока.
        var loaded = await Task.Run(LoadFromDisk).ConfigureAwait(false);
        _values = loaded.Values;
        _protectedValues = loaded.ProtectedValues;
        _protectedPlainValues = loaded.PlainValues;
        return _values;
    }

    private (Dictionary<string, string> Values,
        Dictionary<string, string> ProtectedValues,
        Dictionary<string, string> PlainValues) LoadFromDisk()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var protectedCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var plainCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = FilePath;
        if (File.Exists(path))
        {
            var protectedValues =
                JsonSerializer.Deserialize<Dictionary<string, string>>(
                    File.ReadAllText(path))
                ?? new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var pair in protectedValues)
            {
                try
                {
                    var protectedBytes = Convert.FromBase64String(pair.Value);
                    var plainBytes = Unprotect(protectedBytes);
                    try
                    {
                        var plain = Encoding.UTF8.GetString(plainBytes);
                        values[pair.Key] = plain;
                        protectedCache[pair.Key] = pair.Value;
                        plainCache[pair.Key] = plain;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plainBytes);
                    }
                }
                catch
                {
                    // Одна повреждённая запись не должна делать всё хранилище
                    // нечитаемым — пропускаем её, остальные ключи остаются доступны.
                }
            }
        }

        return (values, protectedCache, plainCache);
    }

    private async Task SaveAsync(Dictionary<string, string> values)
    {
        var previousProtected = _protectedValues;
        var previousPlain = _protectedPlainValues;
        var saved = await Task.Run(
                () => WriteToDisk(values, previousProtected, previousPlain))
            .ConfigureAwait(false);
        _protectedValues = saved.ProtectedValues;
        _protectedPlainValues = saved.PlainValues;
    }

    private (Dictionary<string, string> ProtectedValues,
        Dictionary<string, string> PlainValues) WriteToDisk(
        Dictionary<string, string> values,
        Dictionary<string, string>? previousProtected,
        Dictionary<string, string>? previousPlain)
    {
        var protectedValues = new Dictionary<string, string>(values.Count, StringComparer.Ordinal);
        var nextProtected = new Dictionary<string, string>(values.Count, StringComparer.Ordinal);
        var nextPlain = new Dictionary<string, string>(values.Count, StringComparer.Ordinal);

        foreach (var pair in values)
        {
            string protectedBase64;
            if (previousProtected is not null &&
                previousPlain is not null &&
                previousPlain.TryGetValue(pair.Key, out var cachedPlain) &&
                string.Equals(cachedPlain, pair.Value, StringComparison.Ordinal) &&
                previousProtected.TryGetValue(pair.Key, out var cachedProtected))
            {
                protectedBase64 = cachedProtected;
            }
            else
            {
                var plainBytes = Encoding.UTF8.GetBytes(pair.Value);
                try
                {
                    protectedBase64 = Convert.ToBase64String(Protect(plainBytes));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plainBytes);
                }
            }

            protectedValues[pair.Key] = protectedBase64;
            nextProtected[pair.Key] = protectedBase64;
            nextPlain[pair.Key] = pair.Value;
        }

        var path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(protectedValues));
        File.Move(tempPath, path, overwrite: true);

        return (nextProtected, nextPlain);
    }

    private partial byte[] Protect(byte[] plaintext);

    private partial byte[] Unprotect(byte[] protectedData);
}
