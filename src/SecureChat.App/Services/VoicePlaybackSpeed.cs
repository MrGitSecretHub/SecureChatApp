namespace SecureChat.App.Services;

/// <summary>Скорость воспроизведения голосовых сообщений (общая для чатов и пространств).</summary>
public static class VoicePlaybackSpeed
{
    private static readonly double[] Steps = { 1.0, 1.5, 2.0 };

    public static double Current { get; private set; } = Steps[0];

    public static string Label => Current switch
    {
        < 1.25 => "1×",
        < 1.75 => "1.5×",
        _ => "2×"
    };

    public static double Next()
    {
        var index = Array.IndexOf(Steps, Current);
        Current = Steps[(index + 1) % Steps.Length];
        return Current;
    }
}
