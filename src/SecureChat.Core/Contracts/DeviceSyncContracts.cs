namespace SecureChat.Core.Contracts;

public static class SyncEventKinds
{
    public const string Incoming = "incoming";
    public const string Outgoing = "outgoing";
}

/// <summary>Событие журнала синхронизации устройств (сервер видит только шифротекст).</summary>
public sealed class SyncEventDto
{
    public long Seq { get; set; }
    public string EventId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public long CreatedAtUnixMs { get; set; }
}

public sealed class SyncEventsResponse
{
    public List<SyncEventDto> Events { get; set; } = new();
    public long LatestSeq { get; set; }
    public bool HasMore { get; set; }
}

/// <summary>Локальные метаданные контакта для синхронизации между своими устройствами.</summary>
public sealed class ContactMetaEntryDto
{
    public string Alias { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public long UpdatedAtUnixMs { get; set; }
    public long AliasUpdatedAtUnixMs { get; set; }
    public long NoteUpdatedAtUnixMs { get; set; }
    public long FavoriteUpdatedAtUnixMs { get; set; }
    public bool IsPinned { get; set; }
    public long PinnedUpdatedAtUnixMs { get; set; }
}

public sealed class ContactMetaSyncPayload
{
    public int Version { get; set; } = 1;
    public Dictionary<string, ContactMetaEntryDto> Contacts { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public long UpdatedAtUnixMs { get; set; }
}

public sealed class DeviceSyncArchiveInfo
{
    public bool Exists { get; set; }
    public long Size { get; set; }
    public long UpdatedAtUnixMs { get; set; }
}

public sealed class ContactMetaRecord
{
    public string Payload { get; set; } = string.Empty;
    public long UpdatedAtUnixMs { get; set; }
}

public sealed class ContactMetaPutRequest
{
    public required string Payload { get; set; }
}
