namespace SecureChat.App.Services;

/// <summary>Результат локальной расшифровки голосового сообщения.</summary>
public sealed record VoiceTranscriptionResult(
    bool Success,
    string Text,
    string? Error = null)
{
    public static VoiceTranscriptionResult Ok(string text) => new(true, text);
    public static VoiceTranscriptionResult Fail(string error) => new(false, string.Empty, error);
}

/// <summary>Локальное преобразование речи в текст (без отправки аудио вовне).</summary>
public interface IVoiceTranscriber
{
    Task<VoiceTranscriptionResult> TranscribeAsync(byte[] audio, string language = "ru-RU");
}
