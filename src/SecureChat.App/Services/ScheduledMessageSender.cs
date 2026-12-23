using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Services;

/// <summary>
/// Отправка отложенных сообщений и перепланирование ближайшего будильника.
/// Работает при открытом приложении и при запуске процесса системным будильником Android.
/// </summary>
public static partial class ScheduledMessageSender
{
    public static async Task FlushInBackgroundAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var session = AppServices.Get<AppSession>();
            var store = AppServices.Get<SessionStore>();
            if (!session.IsAuthenticated)
            {
                var saved = await store.LoadSessionAsync();
                if (saved is null) return;
                var identity = await store.LoadIdentityAsync(saved.Username);
                if (identity is null) return;
                var profile = await store.LoadProfileAsync(saved.Username) ?? new UserProfileDto
                {
                    Id = saved.UserId ?? string.Empty,
                    Username = saved.Username,
                    Tag = saved.Username,
                    EncryptionPublicKey = identity.EncryptionPublicKey,
                    SigningPublicKey = identity.SigningPublicKey,
                    Fingerprint = identity.Fingerprint,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                session.SignIn(new AuthResponse
                {
                    Token = saved.Token,
                    User = profile,
                    SessionId = saved.SessionId
                }, identity, saved.ServerUrl);
            }

            var local = AppServices.Get<LocalStore>();
            await local.InitializeAsync(session.Username);
            var chat = AppServices.Get<ChatManager>();
            if (!chat.IsStarted)
            {
                await chat.StartAsync();
            }

            var due = await local.GetDueScheduledPrivateMessagesAsync(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), cancellationToken);
            foreach (var message in due)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await chat.SendMessageAsync(message.Username, message.Text);
                    await local.RemoveScheduledPrivateMessageAsync(message.Id);
                }
                catch
                {
                    // Нет сети/ключ изменён — оставляем сообщение в очереди и повторим позже.
                    break;
                }
            }

            await ScheduleNextAsync(cancellationToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CrashLog.Step($"scheduled sender: {ex.GetType().Name}");
        }
    }

    public static async Task ScheduleNextAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var session = AppServices.Get<AppSession>();
            if (!session.IsAuthenticated) return;
            var local = AppServices.Get<LocalStore>();
            await local.InitializeAsync(session.Username);
            var pending = await local.GetScheduledPrivateMessagesAsync();
            var next = pending.Count == 0
                ? (long?)null
                : pending.Min(item => item.SendAtUnixMs);
            ScheduleNextPlatform(next, cancellationToken);
        }
        catch
        {
            // Перепланирование лучшего усилия.
        }
    }

    private static partial void ScheduleNextPlatform(long? nextUnixMs, CancellationToken cancellationToken);
}
