using System.Text.Json;

namespace SecureChat.App.Services;

/// <summary>Сохранённая история («хайлайтс»), живёт дольше 24 часов.</summary>
public sealed class StoryHighlight
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = string.Empty;
    public string ImageBase64 { get; set; } = string.Empty;
    public string VideoBase64 { get; set; } = string.Empty;
    public string VideoContentType { get; set; } = string.Empty;
    public string BackgroundHex { get; set; } = "#3B6FE8";
    public string? TextHex { get; set; }
    public int FontSize { get; set; } = 18;
    public string LinkUrl { get; set; } = string.Empty;
    public StorySticker? Sticker { get; set; }
    public long SavedAtUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

/// <summary>Локальное хранилище хайлайтс (только на этом устройстве).</summary>
public sealed class StoryHighlightStore
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private List<StoryHighlight>? _items;

    private string Path => System.IO.Path.Combine(
        FileSystem.AppDataDirectory, "story.highlights.json");

    public async Task<List<StoryHighlight>> LoadAsync()
    {
        lock (_gate)
        {
            if (_items is not null) return _items;
            try
            {
                _items = File.Exists(Path)
                    ? JsonSerializer.Deserialize<List<StoryHighlight>>(
                        File.ReadAllText(Path), JsonOptions) ?? new()
                    : new();
            }
            catch
            {
                _items = new();
            }
        }
        return await Task.FromResult(_items);
    }

    public async Task AddAsync(StoryHighlight highlight)
    {
        var items = await LoadAsync();
        lock (_gate)
        {
            items.Insert(0, highlight);
        }
        await SaveAsync();
    }

    public async Task RemoveAsync(string id)
    {
        var items = await LoadAsync();
        lock (_gate)
        {
            items.RemoveAll(item => item.Id == id);
        }
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        List<StoryHighlight> snapshot;
        lock (_gate)
        {
            if (_items is null) return;
            snapshot = _items;
        }
        try
        {
            await File.WriteAllTextAsync(
                Path, JsonSerializer.Serialize(snapshot, JsonOptions));
        }
        catch { }
    }
}
