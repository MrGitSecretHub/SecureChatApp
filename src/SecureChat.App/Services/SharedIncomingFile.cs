namespace SecureChat.App.Services;

/// <summary>Файл/текст, переданный в SecureChat из другого приложения через Android Share.</summary>
public sealed record SharedIncomingFile(
    string FileName,
    string ContentType,
    byte[] Bytes);
