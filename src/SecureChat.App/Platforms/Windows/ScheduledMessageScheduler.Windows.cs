#if WINDOWS
namespace SecureChat.App.Services;

public static partial class ScheduledMessageSender
{
    // Unpackaged Windows-приложение не имеет фоновых задач: отложенные
    // сообщения отправляются при запуске и возврате в передний план.
    private static partial void ScheduleNextPlatform(
        long? nextUnixMs, CancellationToken cancellationToken) { }
}
#endif
