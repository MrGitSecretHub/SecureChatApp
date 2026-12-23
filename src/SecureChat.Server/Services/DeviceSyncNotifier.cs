using Microsoft.AspNetCore.SignalR;
using SecureChat.Server.Hubs;

namespace SecureChat.Server.Services;

/// <summary>
/// Best-effort рассылка события SyncAvailable всем устройствам пользователя
/// (SignalR и TCP). Ошибки транспортов не должны ломать сохранение данных.
/// </summary>
public static class DeviceSyncNotifier
{
    public static async Task NotifyAsync(
        IHubContext<ChatHub>? hub,
        TcpSessionRegistry? tcpSessions,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return;
        }

        if (hub is not null)
        {
            try
            {
                await hub.Clients.User(userId)
                    .SendAsync(DeviceSyncValidator.SyncAvailableSignalREvent, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Ошибка SignalR-рассылки не критична: устройство подтянет данные позже.
            }
        }

        if (tcpSessions is not null)
        {
            try
            {
                await tcpSessions.NotifySyncAvailableAsync(userId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Ошибка TCP-рассылки не критична.
            }
        }
    }
}
