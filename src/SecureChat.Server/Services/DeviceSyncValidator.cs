using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;
using SecureChat.Server.Data;

namespace SecureChat.Server.Services;

/// <summary>Результат проверки самокопии исходящего сообщения.</summary>
public sealed record SelfCopyValidationResult(bool IsValid, string? SerializedPayload, string? Error)
{
    public static SelfCopyValidationResult Accepted(string payload) => new(true, payload, null);
    public static SelfCopyValidationResult Rejected(string error) => new(false, null, error);
}

/// <summary>
/// Проверка самокопии исходящего сообщения (для других устройств отправителя).
/// Вынесена из ChatHub/TcpChatServer, чтобы транспорты применяли одинаковые
/// правила и это можно было тестировать отдельно.
/// </summary>
public static class DeviceSyncValidator
{
    public const int MaxEnvelopeBytes = 100_000;

    /// <summary>Имя события SignalR, уведомляющего о новых данных синхронизации.</summary>
    public const string SyncAvailableSignalREvent = "SyncAvailable";

    public static SelfCopyValidationResult ValidateSelfCopy(
        EncryptedEnvelope outerEnvelope,
        EncryptedEnvelope? selfCopy,
        UserRecord sender)
    {
        ArgumentNullException.ThrowIfNull(outerEnvelope);
        ArgumentNullException.ThrowIfNull(sender);

        if (selfCopy is null)
        {
            return SelfCopyValidationResult.Rejected("Самокопия сообщения отсутствует.");
        }

        if (!string.Equals(selfCopy.Id, outerEnvelope.Id, StringComparison.Ordinal))
        {
            return SelfCopyValidationResult.Rejected(
                "Идентификатор самокопии не совпадает с сообщением.");
        }

        if (!string.Equals(selfCopy.SenderId, sender.Id, StringComparison.Ordinal))
        {
            return SelfCopyValidationResult.Rejected(
                "Отправитель самокопии не совпадает с авторизованным.");
        }

        if (!string.Equals(selfCopy.SenderUsername, sender.Username, StringComparison.Ordinal))
        {
            return SelfCopyValidationResult.Rejected("Имя отправителя самокопии не совпадает.");
        }

        if (!string.Equals(selfCopy.RecipientId, sender.Id, StringComparison.Ordinal))
        {
            return SelfCopyValidationResult.Rejected(
                "Получатель самокопии должен быть отправителем.");
        }

        if (!string.Equals(selfCopy.RecipientUsername, sender.Username, StringComparison.Ordinal))
        {
            return SelfCopyValidationResult.Rejected("Имя получателя самокопии не совпадает.");
        }

        if (!MessageCrypto.VerifyEnvelope(selfCopy, sender.SigningPublicKey))
        {
            return SelfCopyValidationResult.Rejected("Недействительная подпись самокопии.");
        }

        string serialized;
        try
        {
            serialized = ChatJson.Serialize(selfCopy);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return SelfCopyValidationResult.Rejected("Не удалось сериализовать самокопию.");
        }

        if (serialized.Length > MaxEnvelopeBytes)
        {
            return SelfCopyValidationResult.Rejected("Самокопия слишком большая.");
        }

        return SelfCopyValidationResult.Accepted(serialized);
    }
}
