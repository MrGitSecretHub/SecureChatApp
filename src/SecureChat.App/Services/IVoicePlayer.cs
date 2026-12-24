namespace SecureChat.App.Services;

/// <summary>Платформенный аудиоплеер.</summary>
public interface IVoicePlayer
{
    bool IsPlaying { get; }
    double PositionSeconds { get; }
    double DurationSeconds { get; }
    double PlaybackRate { get; set; }
    double Volume { get; set; }

    event EventHandler? Completed;
    event EventHandler? PlayRequested;
    event EventHandler? PauseRequested;
    event EventHandler? NextRequested;
    event EventHandler? PreviousRequested;

    Task<bool> OpenAsync(string path);
    void Play();
    void Pause();
    void SeekSeconds(double seconds);
    void Release();
}
