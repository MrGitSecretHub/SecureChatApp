using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Maui.Storage;

namespace SecureChat.App.Services;

/// <summary>Элемент каталога GIPHY.</summary>
public sealed class GiphyItem
{
    public required string Id { get; init; }
    public string Title { get; init; } = string.Empty;

    /// <summary>Превью (webp/gif небольшого размера).</summary>
    public required string PreviewUrl { get; init; }

    /// <summary>Полноразмерный файл для отправки.</summary>
    public required string FullUrl { get; init; }

    public required string ContentType { get; init; }
    public bool IsSticker { get; init; }
}

/// <summary>
/// Бесплатный каталог GIPHY: готовые наборы GIF и стикеров.
/// Ключ можно переопределить в настройках (Preferences "giphy.apiKey").
/// </summary>
public sealed class GiphyService
{
    private const string BaseUrl = "https://api.giphy.com/v1";

    /// <summary>Не качаем гигантские оригиналы: они роняют ленту на телефоне.</summary>
    private const int MaxGifBytes = 12 * 1024 * 1024;

    public const string ApiKeyPreference = "giphy.apiKey";

    private static readonly string BuiltInKey = ReadBuiltInKey();

    private static string ReadBuiltInKey()
    {
        try
        {
            return typeof(GiphyService).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "GiphyApiKey")
                ?.Value?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Ключ GIPHY задан пользователем или встроен при сборке.</summary>
    public static bool HasApiKey =>
        !string.IsNullOrWhiteSpace(Preferences.Get(ApiKeyPreference, string.Empty)) ||
        !string.IsNullOrWhiteSpace(BuiltInKey);

    public static void SetApiKey(string? key) =>
        Preferences.Set(ApiKeyPreference, key?.Trim() ?? string.Empty);

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    public static readonly (string Title, string Query, bool Sticker)[] Sets =
    {
        ("🔥 Тренды", "", false),
        ("😂 Реакции", "reaction", false),
        ("🐱 Котики", "cat", false),
        ("🤣 Смех", "laugh", false),
        ("❤️ Любовь", "love", false),
        ("🎉 Праздник", "party", false)
    };

    public static readonly (string Title, string Query)[] StickerSets =
    {
        ("Тренды", ""),
        ("Смайлы", "smile"),
        ("Животные", "animal"),
        ("Любовь", "love")
    };

    private static string ApiKey
    {
        get
        {
            var custom = Preferences.Get(ApiKeyPreference, string.Empty).Trim();
            return string.IsNullOrWhiteSpace(custom) ? BuiltInKey : custom;
        }
    }

    private static string CacheDirectory =>
        Path.Combine(FileSystem.CacheDirectory, "giphy");

    private static string CachePath(string url)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        return Path.Combine(CacheDirectory, hash + ".bin");
    }

    /// <summary>GIF-набор: пустой запрос — тренды.</summary>
    public async Task<IReadOnlyList<GiphyItem>> GetGifsAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        var endpoint = string.IsNullOrWhiteSpace(query)
            ? "gifs/trending"
            : "gifs/search";
        var url = $"{BaseUrl}/{endpoint}?api_key={Uri.EscapeDataString(ApiKey)}" +
                  "&limit=24&rating=pg-13";
        if (!string.IsNullOrWhiteSpace(query))
        {
            url += "&q=" + Uri.EscapeDataString(query);
        }

        return await FetchAsync(url, isSticker: false, cancellationToken);
    }

    /// <summary>Анимированные стикеры GIPHY (прозрачный фон).</summary>
    public async Task<IReadOnlyList<GiphyItem>> GetStickersAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        var endpoint = string.IsNullOrWhiteSpace(query)
            ? "stickers/trending"
            : "stickers/search";
        var url = $"{BaseUrl}/{endpoint}?api_key={Uri.EscapeDataString(ApiKey)}" +
                  "&limit=16&rating=pg-13";
        if (!string.IsNullOrWhiteSpace(query))
        {
            url += "&q=" + Uri.EscapeDataString(query);
        }

        return await FetchAsync(url, isSticker: true, cancellationToken);
    }

    private static async Task<IReadOnlyList<GiphyItem>> FetchAsync(
        string url,
        bool isSticker,
        CancellationToken cancellationToken)
    {
        if (!HasApiKey)
        {
            return Array.Empty<GiphyItem>();
        }

        var response = await Http.GetFromJsonAsync<GiphyResponse>(url, cancellationToken);
        if (response?.Data is null)
        {
            return Array.Empty<GiphyItem>();
        }

        var result = new List<GiphyItem>();
        foreach (var item in response.Data)
        {
            var fixedWidth = item.Images?.FixedWidth?.Url;
            var original = item.Images?.Original?.Url;
            var preview = item.Images?.FixedWidthSmall?.Url ?? fixedWidth ?? original;
            // Для отправки берём фиксированную ширину: оригинал может быть
            // в десятки мегабайт и закрывает приложение при повторном входе.
            var full = fixedWidth ?? original;
            if (string.IsNullOrWhiteSpace(preview) || string.IsNullOrWhiteSpace(full))
            {
                continue;
            }

            var contentType = full.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
                ? "image/webp"
                : "image/gif";

            result.Add(new GiphyItem
            {
                Id = item.Id ?? Guid.NewGuid().ToString("N"),
                Title = item.Title ?? string.Empty,
                PreviewUrl = preview,
                FullUrl = full,
                ContentType = contentType,
                IsSticker = isSticker
            });
        }

        return result;
    }

    /// <summary>Скачивает файл с дисковым кэшем: повторные отправки не тратят трафик.</summary>
    public static async Task<byte[]?> DownloadAsync(
        string url,
        CancellationToken cancellationToken = default)
    {
        var path = CachePath(url);
        if (File.Exists(path))
        {
            try { return await File.ReadAllBytesAsync(path, cancellationToken); }
            catch { }
        }

        try
        {
            var bytes = await Http.GetByteArrayAsync(url, cancellationToken);
            if (bytes.Length > MaxGifBytes)
            {
                return null;
            }

            Directory.CreateDirectory(CacheDirectory);
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private sealed class GiphyResponse
    {
        [JsonPropertyName("data")]
        public List<GiphyJson>? Data { get; set; }
    }

    private sealed class GiphyJson
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("images")]
        public GiphyImages? Images { get; set; }
    }

    private sealed class GiphyImages
    {
        [JsonPropertyName("original")]
        public GiphyImage? Original { get; set; }

        [JsonPropertyName("fixed_width")]
        public GiphyImage? FixedWidth { get; set; }

        [JsonPropertyName("fixed_width_small")]
        public GiphyImage? FixedWidthSmall { get; set; }
    }

    private sealed class GiphyImage
    {
        [JsonPropertyName("url")]
        public string? Url { get; set; }
    }
}
