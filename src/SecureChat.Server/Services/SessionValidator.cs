using System.Security.Claims;
using Microsoft.Extensions.Logging;

namespace SecureChat.Server.Services;

public sealed class SessionValidationResult
{
    public bool IsValid { get; init; }
    public string? Error { get; init; }
    public string? UserId { get; init; }
    public string? SessionId { get; init; }
    public int TokenVersion { get; init; }
    public bool IsLegacyToken => IsValid && string.IsNullOrEmpty(SessionId);

    public static SessionValidationResult Invalid(string error, string? userId = null) => new()
    {
        IsValid = false,
        Error = error,
        UserId = userId
    };
}

/// <summary>
/// Проверка JWT-сессии: token_version должен совпадать с Users.TokenVersion,
/// а при наличии claim "sid" строка UserSessions должна существовать, принадлежать
/// пользователю и быть не отозванной. Токены без sid (старые клиенты) принимаются
/// по token_version для обратной совместимости.
/// </summary>
public sealed class SessionValidator
{
    public const long LastSeenTouchIntervalMs = 15_000;

    private readonly Data.ChatRepository _repository;
    private readonly Data.DeviceSessionRepository _sessions;
    private readonly ILogger<SessionValidator>? _logger;

    public SessionValidator(
        Data.ChatRepository repository,
        Data.DeviceSessionRepository sessions,
        ILogger<SessionValidator>? logger = null)
    {
        _repository = repository;
        _sessions = sessions;
        _logger = logger;
    }

    public async Task<SessionValidationResult> ValidateAsync(
        ClaimsPrincipal? principal,
        CancellationToken cancellationToken = default)
    {
        if (principal is null)
        {
            return SessionValidationResult.Invalid("Нет данных аутентификации.");
        }

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var rawVersion = principal.FindFirstValue(JwtClaims.TokenVersionClaim);
        if (string.IsNullOrEmpty(userId) || !int.TryParse(rawVersion, out var tokenVersion))
        {
            return SessionValidationResult.Invalid("Отсутствует версия сессии в токене.", userId);
        }

        var currentVersion = await _repository.GetTokenVersionAsync(userId, cancellationToken);
        if (currentVersion != tokenVersion)
        {
            return SessionValidationResult.Invalid("Сессия отозвана.", userId);
        }

        var sessionId = JwtClaims.GetSessionId(principal);
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            // Легаси-токен без sid: обратная совместимость по token_version.
            return new SessionValidationResult
            {
                IsValid = true,
                UserId = userId,
                TokenVersion = tokenVersion
            };
        }

        var session = await _sessions.GetSessionAsync(sessionId, cancellationToken);
        if (session is null ||
            !string.Equals(session.UserId, userId, StringComparison.Ordinal) ||
            session.RevokedAtUnixMs is not null)
        {
            return SessionValidationResult.Invalid("Сессия отозвана.", userId);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - session.LastSeenUnixMs >= LastSeenTouchIntervalMs)
        {
            try
            {
                await _sessions.TouchSessionAsync(
                    sessionId, now, LastSeenTouchIntervalMs, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Обновление LastSeen не должно ломать аутентификацию запроса.
                _logger?.LogDebug(ex, "Не удалось обновить LastSeen сессии {SessionId}", sessionId);
            }
        }

        return new SessionValidationResult
        {
            IsValid = true,
            UserId = userId,
            SessionId = sessionId,
            TokenVersion = tokenVersion
        };
    }
}
