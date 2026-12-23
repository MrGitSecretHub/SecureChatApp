namespace SecureChat.Core.Contracts;

/// <summary>Сброс пароля по сид-коду.</summary>
public sealed class RecoverRequest
{
    public required string Username { get; set; }
    public required string RecoveryCode { get; set; }
    public required string NewAuthSecret { get; set; }
}

/// <summary>Ответ на сброс пароля: новый резервный код.</summary>
public sealed class RecoverResponse
{
    public required string RecoveryCode { get; set; }
}

/// <summary>Перевыпуск резервного кода для действующей сессии.</summary>
public sealed class RegenerateRecoveryRequest
{
    /// <summary>Текущий пароль — подтверждение действия.</summary>
    public required string CurrentAuthSecret { get; set; }
}

public sealed class RegenerateRecoveryResponse
{
    public required string RecoveryCode { get; set; }
}

/// <summary>Ответ на смену пароля: новый токен для текущего устройства.</summary>
public sealed class ChangePasswordResponse
{
    public required string Token { get; set; }
    public string? SessionId { get; set; }
}
