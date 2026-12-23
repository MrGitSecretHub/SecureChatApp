using System.Security.Cryptography;
using System.Text;

namespace SecureChat.App.Services;

/// <summary>
/// Общий ограниченный LRU-кэш аватаров. Ключ — SHA-256 от base64, поэтому
/// длинные строки не удерживаются в памяти; размер ограничен числом записей
/// и суммарным объёмом декодированных байт. Очищается при выходе из аккаунта.
/// </summary>
public static class AvatarImageCache
{
    private const int MaxEntries = 128;
    private const long MaxDecodedBytes = 8L * 1024 * 1024;

    private sealed record Entry(string Key, ImageSource Image, long Bytes);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, LinkedListNode<Entry>> Map = new(StringComparer.Ordinal);
    private static readonly LinkedList<Entry> Lru = new();
    private static long _totalBytes;

    public static ImageSource? Get(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        string key;
        try
        {
            key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(base64)));
        }
        catch
        {
            return null;
        }

        lock (Gate)
        {
            if (Map.TryGetValue(key, out var existing))
            {
                Lru.Remove(existing);
                Lru.AddFirst(existing);
                return existing.Value.Image;
            }
        }

        try
        {
            var bytes = Convert.FromBase64String(base64);
            var image = SafeImageSource.FromStream(() => new MemoryStream(bytes));
            lock (Gate)
            {
                if (Map.TryGetValue(key, out var existing))
                {
                    Lru.Remove(existing);
                    Lru.AddFirst(existing);
                    return existing.Value.Image;
                }

                var node = new LinkedListNode<Entry>(new Entry(key, image, bytes.LongLength));
                Lru.AddFirst(node);
                Map[key] = node;
                _totalBytes += bytes.LongLength;

                while (Map.Count > MaxEntries ||
                       _totalBytes > MaxDecodedBytes && Lru.Last is not null && Map.Count > 1)
                {
                    var last = Lru.Last;
                    if (last is null) break;
                    Lru.RemoveLast();
                    Map.Remove(last.Value.Key);
                    _totalBytes -= last.Value.Bytes;
                }

                return image;
            }
        }
        catch
        {
            return null;
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Map.Clear();
            Lru.Clear();
            _totalBytes = 0;
        }
    }
}
