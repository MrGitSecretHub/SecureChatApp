namespace SecureChat.Core.Contracts;

/// <summary>Метаданные устройства/сессии, передаваемые клиентом при входе.</summary>
public sealed class DeviceInfoDto
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
}

/// <summary>Активная сессия (устройство) пользователя.</summary>
public sealed class SessionInfoDto
{
    public required string Id { get; set; }
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public long CreatedAtUnixMs { get; set; }
    public long LastSeenAtUnixMs { get; set; }
    public bool IsCurrent { get; set; }
}

public sealed class SessionListResponse
{
    public string CurrentSessionId { get; set; } = string.Empty;
    public List<SessionInfoDto> Sessions { get; set; } = new();
}

/// <summary>Ответ на отзыв остальных сессий: текущее устройство получает новый токен.</summary>
public sealed class RevokeOtherSessionsResponse
{
    public required string Token { get; set; }
    public string SessionId { get; set; } = string.Empty;
}

/// <summary>Создание запроса привязки нового устройства (анонимно).</summary>
public sealed class DevicePairingCreateRequest
{
    public required string EphemeralPublicKey { get; set; }
    public required string PollSecretHash { get; set; }
    public DeviceInfoDto? Device { get; set; }
}

public sealed class DevicePairingCreateResponse
{
    public required string PairingId { get; set; }
    public long ExpiresAtUnixMs { get; set; }
    public int PollIntervalMs { get; set; } = 1000;
}

/// <summary>Данные запроса привязки для подтверждающего устройства.</summary>
public sealed class DevicePairingInfoDto
{
    public string PairingId { get; set; } = string.Empty;
    public string EphemeralPublicKey { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public long ExpiresAtUnixMs { get; set; }
    public string Status { get; set; } = "pending";
}

public sealed class DevicePairingApproveResponse
{
    public required string Token { get; set; }
    public required string SessionId { get; set; }
    public long ExpiresAtUnixMs { get; set; }
}

/// <summary>Зашифрованный ECDH конверт с ключами и токеном новой сессии.</summary>
public sealed class DevicePairingEncryptedBundle
{
    public required string EphemeralPublicKey { get; set; }
    public required string Nonce { get; set; }
    public required string Tag { get; set; }
    public required string Ciphertext { get; set; }
}

public sealed class DevicePairingBundleRequest
{
    public required string EphemeralPublicKey { get; set; }
    public required string Nonce { get; set; }
    public required string Tag { get; set; }
    public required string Ciphertext { get; set; }
}

public sealed class DevicePairingStatusResponse
{
    public required string Status { get; set; }
    public long ExpiresAtUnixMs { get; set; }
    public DevicePairingEncryptedBundle? Bundle { get; set; }
}

/// <summary>Расшифровываемое новой устройством содержимое QR-привязки.</summary>
public sealed class DevicePairingBundle
{
    public int Version { get; set; } = 1;
    public required string Username { get; set; }
    public required string UserId { get; set; }
    public required string SessionId { get; set; }
    public required string Token { get; set; }
    public required SecureChat.Core.Crypto.IdentityKeys Identity { get; set; }
    public long IssuedAtUnixMs { get; set; }
}
