namespace SecureChat.Core.Contracts;

public sealed class RegisterRequest
{
    public required string Username { get; set; }
    public required string AuthSecret { get; set; }
    public required string EncryptionPublicKey { get; set; }
    public required string SigningPublicKey { get; set; }
    public DeviceInfoDto? Device { get; set; }
}

public sealed class LoginRequest
{
    public required string Username { get; set; }
    public required string AuthSecret { get; set; }
    public DeviceInfoDto? Device { get; set; }
}

/// <summary>Смена пароля аккаунта: текущий и новый auth-secret.</summary>
public sealed class ChangePasswordRequest
{
    public required string CurrentAuthSecret { get; set; }
    public required string NewAuthSecret { get; set; }
}

/// <summary>Удаление аккаунта: подтверждение паролем.</summary>
public sealed class DeleteAccountRequest
{
    public required string AuthSecret { get; set; }
}

public sealed class AuthResponse
{
    public required string Token { get; set; }
    public required UserProfileDto User { get; set; }

    /// <summary>
    /// Резервный код восстановления. Приходит только при регистрации:
    /// сохраните его, без него сброс пароля невозможен.
    /// </summary>
    public string? RecoveryCode { get; set; }

    /// <summary>Идентификатор созданной серверной сессии (для управления устройствами).</summary>
    public string? SessionId { get; set; }
}

public sealed class UserProfileDto
{
    public required string Id { get; set; }
    public required string Username { get; set; }

    /// <summary>
    /// Публичный уникальный тег (@username) для упоминаний и поиска.
    /// Меняется в настройках; логин <see cref="Username"/> остаётся ключом аккаунта.
    /// Пусто/отсутствует — используется <see cref="Username"/>.
    /// </summary>
    public string? Tag { get; set; }

    public required string EncryptionPublicKey { get; set; }
    public required string SigningPublicKey { get; set; }
    public required string Fingerprint { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? OnlineStatus { get; set; } = "Онлайн";
    public string? OnlineStatusColor { get; set; } = "#3BA55D";
    public string? AvatarBase64 { get; set; }

    /// <summary>Отображаемое имя (публичный профиль).</summary>
    public string? Nickname { get; set; }

    /// <summary>Описание «о себе» (публичный профиль).</summary>
    public string? Bio { get; set; }

    /// <summary>Личный статус: Онлайн / Неактивен / Занят.</summary>
    public string? StatusMessage { get; set; } = "Онлайн";

    /// <summary>Обложка профиля (base64 JPEG/PNG).</summary>
    public string? CoverBase64 { get; set; }

    /// <summary>Текстовый статус со сроком действия (emoji + текст).</summary>
    public string? StatusText { get; set; }

    /// <summary>Когда истекает статус (Unix, мс); 0 — бессрочно.</summary>
    public long StatusExpiresAtUnixMs { get; set; }

    /// <summary>Когда пользователь был в сети (Unix, мс).</summary>
    public long LastSeenUnixMs { get; set; }

    /// <summary>Случайный topic для push-уведомлений ntfy (только своему владельцу).</summary>
    public string? PushTopic { get; set; }
}

/// <summary>Запрос обновления публичного профиля.</summary>
public sealed class UpdateProfileRequest
{
    public string? Nickname { get; set; }

    /// <summary>Новый публичный тег (@username); null — не менять.</summary>
    public string? Tag { get; set; }

    public string? Bio { get; set; }
    public string? AvatarBase64 { get; set; }
    public string? StatusMessage { get; set; }
    public string? CoverBase64 { get; set; }
    public string? StatusText { get; set; }
    public long? StatusExpiresAtUnixMs { get; set; }
}

public sealed class AvatarHistoryEntryDto
{
    public string Id { get; set; } = string.Empty;
    public string Base64 { get; set; } = string.Empty;
    public long CreatedAtUnixMs { get; set; }
}

public sealed class ApiError
{
    public required string Error { get; set; }
}
