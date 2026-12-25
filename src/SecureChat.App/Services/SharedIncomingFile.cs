namespace SecureChat.App.Services;

/// <summary>Файл/текст, переданный в SecureChat через системный Android Share.</summary>
public sealed record SharedIncomingFile(
    string FileName,
    string ContentType,
    byte[] Bytes)
{
    /// <summary>Текст, которым поделились без вложения.</summary>
    public string? SharedText { get; init; }

    /// <summary>Подпись, приложенная к вложению при шаринге.</summary>
    public string? Caption { get; init; }
}

public sealed record ShareSendProgress(int Completed, int Total, double CurrentFraction, string Label)
{
    public double Overall => Total <= 0
        ? 0
        : Math.Clamp((Completed + Math.Clamp(CurrentFraction, 0, 1)) / Total, 0, 1);
}

public sealed record ShareSendResult(
    int SentChats,
    int FailedChats,
    int SentItems,
    int FailedItems,
    string? LastError);
