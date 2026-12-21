using System.Threading;
using System.Threading.Tasks;

namespace SecureChat.App.Services;

/// <summary>Запись аудио для голосовых сообщений.</summary>
public interface IAudioRecorder
{
    /// <summary>Записывает аудио в временный файл и возвращает путь к нему.</summary>
    Task<string?> RecordAsync(CancellationToken cancellationToken = default);

    /// <summary>Длительность последней успешно завершённой записи в мс.</summary>
    long LastDurationMs { get; }

    /// <summary>Запись сейчас на паузе.</summary>
    bool IsPaused { get; }

    /// <summary>Ставит запись на паузу.</summary>
    Task PauseAsync();

    /// <summary>Продолжает запись после паузы.</summary>
    Task ResumeAsync();

    /// <summary>Прерывает запись и удаляет временный файл.</summary>
    Task CancelAsync();
}
