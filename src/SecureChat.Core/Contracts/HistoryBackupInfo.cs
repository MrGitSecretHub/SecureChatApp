namespace SecureChat.Core.Contracts;

/// <summary>Сведения о резервной копии истории на сервере.</summary>
public sealed class HistoryBackupInfo
{
    public bool Exists { get; set; }

    /// <summary>Размер зашифрованного архива в байтах.</summary>
    public long Size { get; set; }

    /// <summary>Время последней загрузки (Unix ms).</summary>
    public long UpdatedAtUnixMs { get; set; }
}
