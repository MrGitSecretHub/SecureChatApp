namespace SecureChat.App.Services;

/// <summary>Вложение, выбранное для отправки, но ещё не отправленное (ждёт подпись).</summary>
public sealed class StagedAttachmentVm
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required byte[] Data { get; init; }
    public string? MessageKind { get; init; }

    public string KindEmoji => ContentType switch
    {
        var c when c.StartsWith("image/", StringComparison.OrdinalIgnoreCase) => "🖼",
        var c when c.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) => "🎵",
        var c when c.StartsWith("video/", StringComparison.OrdinalIgnoreCase) => "🎬",
        _ => "📄"
    };

    public string SizeText => FormatSize(Data.LongLength);

    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} Б";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.#} КБ";
        }

        return $"{bytes / (1024.0 * 1024.0):0.#} МБ";
    }
}
