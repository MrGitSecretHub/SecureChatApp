using System.Text.Json;

namespace SecureChat.App.Services;

/// <summary>Мультимодальное вложение сообщения ИИ-чата (изображение или PDF).</summary>
public sealed record AiChatAttachment(
    string Kind,
    string Name,
    string ContentType,
    string? Base64 = null);

/// <summary>Локально сохранённый диалог с ассистентом.</summary>
public sealed class AiChatSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Новый чат";
    public bool IsFavorite { get; set; }
    public string Style { get; set; } = "default";
    public string Model { get; set; } = string.Empty;
    public long UpdatedAtUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public List<AiChatMessage> Messages { get; set; } = new();
}

/// <summary>Хранилище диалогов AI в JSON-файле приложения.</summary>
public sealed class AiChatStore
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private List<AiChatSession>? _sessions;

    private string Path => System.IO.Path.Combine(
        FileSystem.AppDataDirectory, "ai.chats.json");

    public async Task<List<AiChatSession>> LoadAsync()
    {
        lock (_gate)
        {
            if (_sessions is not null) return _sessions;
            try
            {
                _sessions = File.Exists(Path)
                    ? JsonSerializer.Deserialize<List<AiChatSession>>(
                        File.ReadAllText(Path), JsonOptions) ?? new()
                    : new();
            }
            catch
            {
                _sessions = new();
            }
            return _sessions;
        }
    }

    public async Task SaveAsync()
    {
        List<AiChatSession> snapshot;
        lock (_gate)
        {
            if (_sessions is null) return;
            snapshot = _sessions;
        }
        try
        {
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            await File.WriteAllTextAsync(Path, json);
        }
        catch { }
    }

    public async Task<AiChatSession> CreateAsync()
    {
        var sessions = await LoadAsync();
        var chat = new AiChatSession();
        lock (_gate)
        {
            sessions.Insert(0, chat);
        }
        await SaveAsync();
        return chat;
    }

    public async Task DeleteAsync(string id)
    {
        var sessions = await LoadAsync();
        lock (_gate)
        {
            sessions.RemoveAll(item => item.Id == id);
            if (sessions.Count == 0) sessions.Add(new AiChatSession());
        }
        await SaveAsync();
    }

    public async Task ToggleFavoriteAsync(string id)
    {
        var sessions = await LoadAsync();
        lock (_gate)
        {
            var chat = sessions.FirstOrDefault(item => item.Id == id);
            if (chat is not null) chat.IsFavorite = !chat.IsFavorite;
        }
        await SaveAsync();
    }

    public async Task TouchAsync(AiChatSession chat)
    {
        chat.UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await SaveAsync();
    }
}
