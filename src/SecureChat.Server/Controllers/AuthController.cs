using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Server.Data;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

[ApiController]
[Route("api/auth")]
[EnableRateLimiting("auth")]
public sealed class AuthController : ControllerBase
{
    private static readonly Regex UsernamePattern =
        new("^[A-Za-z0-9_]{3,32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ChatRepository _repository;
    private readonly PasswordHasher _hasher;
    private readonly JwtTokenService _tokens;
    private readonly LoginGuard _guard;
    private readonly ILogger<AuthController> _logger;
    private readonly DeviceSessionRepository _sessions;
    private readonly LiveConnectionRegistry? _live;

    public AuthController(
        ChatRepository repository,
        PasswordHasher hasher,
        JwtTokenService tokens,
        LoginGuard guard,
        ILogger<AuthController> logger,
        DeviceSessionRepository? deviceSessions = null,
        LiveConnectionRegistry? liveConnections = null)
    {
        _repository = repository;
        _hasher = hasher;
        _tokens = tokens;
        _guard = guard;
        _logger = logger;
        // Fallback-репозиторий для прямого создания контроллера в тестах без DI.
        _sessions = deviceSessions ?? new DeviceSessionRepository(
            repository.ConnectionString,
            NullLogger<DeviceSessionRepository>.Instance);
        _live = liveConnections;
    }

    private IActionResult? CheckLocked(string key)
    {
        if (!_guard.IsLocked(key, out var until)) return null;
        var minutes = Math.Max(1, (int)Math.Ceiling((until - DateTimeOffset.UtcNow).TotalMinutes));
        _logger.LogWarning(
            "Попытка входа/восстановления заблокирована: {Key}, IP {Ip}",
            ServerLog.Safe(key), HttpContext.Connection.RemoteIpAddress);
        return StatusCode(StatusCodes.Status423Locked, new ApiError
        {
            Error = $"Слишком много неудачных попыток. Повторите через {minutes} мин."
        });
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        var username = request.Username?.Trim() ?? string.Empty;

        if (!UsernamePattern.IsMatch(username))
        {
            return BadRequest(new ApiError
            {
                Error = "Имя пользователя: 3–32 символа, только латиница, цифры и «_»."
            });
        }

        if (!IsValidAuthSecret(request.AuthSecret))
        {
            return BadRequest(new ApiError { Error = "Некорректный auth-secret." });
        }

        if (!PublicKeyValidator.IsValidEncryptionKey(request.EncryptionPublicKey))
        {
            return BadRequest(new ApiError { Error = "Некорректный ключ шифрования ECDH." });
        }

        if (!PublicKeyValidator.IsValidSigningKey(request.SigningPublicKey))
        {
            return BadRequest(new ApiError { Error = "Некорректный ключ подписи ECDSA." });
        }

        if (await _repository.GetUserByUsernameAsync(username, cancellationToken) is not null)
        {
            return Conflict(new ApiError { Error = "Это имя уже занято." });
        }

        var (hash, salt) = _hasher.Hash(request.AuthSecret);

        // Резервный код восстановления: показывается один раз, на сервере — только хеш.
        var recoveryCode = RecoveryCode.Generate();
        var (recoveryHash, recoverySalt) = _hasher.Hash(RecoveryCode.Normalize(recoveryCode));

        var user = new UserRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Username = username,
            Tag = username,
            AuthHash = hash,
            AuthSalt = salt,
            EncryptionPublicKey = request.EncryptionPublicKey,
            SigningPublicKey = request.SigningPublicKey,
            PushTopic = "sc-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            CreatedAt = DateTimeOffset.UtcNow,
            RecoveryHash = recoveryHash,
            RecoverySalt = recoverySalt
        };

        if (!await _repository.CreateUserAsync(user, cancellationToken))
        {
            return Conflict(new ApiError { Error = "Это имя уже занято." });
        }

        _logger.LogInformation("Зарегистрирован пользователь {Username}", username);

        // Новая серверная сессия устройства; повторный вход с тем же DeviceId
        // всегда создаёт новую строку (не воскрешает отозванные).
        var device = DeviceInfoNormalizer.Normalize(request.Device);
        var session = await _sessions.CreateSessionAsync(user.Id, device, cancellationToken: cancellationToken);

        return Ok(new AuthResponse
        {
            Token = _tokens.CreateToken(user, session.Id),
            User = ToProfile(user),
            RecoveryCode = recoveryCode,
            SessionId = session.Id
        });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        var login = request.Username?.Trim() ?? string.Empty;
        var guardKey = $"login:{login.ToLowerInvariant()}";
        var locked = CheckLocked(guardKey);
        if (locked is not null) return locked;

        var user = await _repository.GetUserByUsernameAsync(login, cancellationToken);

        if (user is null || !IsValidAuthSecret(request.AuthSecret))
        {
            _hasher.VerifyDummy(request.AuthSecret ?? string.Empty);
            _guard.RecordFailure(guardKey);
            _logger.LogWarning(
                "Неудачная попытка входа: пользователь {Username}, IP {Ip}",
                ServerLog.Safe(login), HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new ApiError { Error = "Неверное имя пользователя или пароль." });
        }

        if (!_hasher.Verify(request.AuthSecret, user.AuthHash, user.AuthSalt))
        {
            _guard.RecordFailure(guardKey);
            _logger.LogWarning(
                "Неудачная попытка входа: пользователь {Username}, IP {Ip}",
                ServerLog.Safe(login), HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new ApiError { Error = "Неверное имя пользователя или пароль." });
        }

        _guard.Reset(guardKey);

        // Аккаунты, зарегистрированные до добавления push, не имеют topic —
        // создаём его при первом входе.
        if (string.IsNullOrWhiteSpace(user.PushTopic))
        {
            user.PushTopic = "sc-" +
                Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            await _repository.SetPushTopicAsync(user.Id, user.PushTopic, cancellationToken);
        }

        // Старые аккаунты могли не иметь сид-кода: выдаём при первом входе.
        var recoveryCode = await EnsureRecoveryCodeAsync(user, cancellationToken);

        // Каждый вход создаёт новую сессию устройства.
        var device = DeviceInfoNormalizer.Normalize(request.Device);
        var session = await _sessions.CreateSessionAsync(user.Id, device, cancellationToken: cancellationToken);

        return Ok(new AuthResponse
        {
            Token = _tokens.CreateToken(user, session.Id),
            User = ToProfile(user),
            RecoveryCode = recoveryCode,
            SessionId = session.Id
        });
    }

    /// <summary>Сброс пароля по сид-коду.</summary>
    [HttpPost("recover")]
    [AllowAnonymous]
    public async Task<IActionResult> Recover(
        [FromBody] RecoverRequest request,
        CancellationToken cancellationToken)
    {
        var username = request.Username?.Trim() ?? string.Empty;
        var guardKey = $"recover:{username.ToLowerInvariant()}";
        var locked = CheckLocked(guardKey);
        if (locked is not null) return locked;

        if (string.IsNullOrWhiteSpace(username) ||
            !IsValidAuthSecret(request.NewAuthSecret))
        {
            return BadRequest(new ApiError { Error = "Некорректные данные восстановления." });
        }

        var user = await _repository.GetUserByUsernameAsync(username, cancellationToken);

        var normalized = RecoveryCode.Normalize(request.RecoveryCode);
        if (user?.RecoveryHash is null || user.RecoverySalt is null ||
            string.IsNullOrEmpty(normalized) ||
            !_hasher.Verify(normalized, user.RecoveryHash, user.RecoverySalt))
        {
            _hasher.VerifyDummy(normalized);
            _guard.RecordFailure(guardKey);
            _logger.LogWarning(
                "Неудачная попытка восстановления: пользователь {Username}, IP {Ip}",
                ServerLog.Safe(username), HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new ApiError
            {
                Error = "Неверный логин или резервный код."
            });
        }

        _guard.Reset(guardKey);

        var (hash, salt) = _hasher.Hash(request.NewAuthSecret);
        await _repository.UpdateUserPasswordAsync(user.Id, hash, salt, cancellationToken);
        await _repository.IncrementTokenVersionAsync(user.Id, cancellationToken);

        // Сброс пароля завершает все активные сессии и отменяет выданные
        // подтверждения привязки новых устройств.
        await RevokeEverythingAsync(user.Id, "password-reset", cancellationToken);

        // Код одноразовый: после успешного сброса выдаём новый.
        var newCode = await EnsureRecoveryCodeAsync(user, cancellationToken, forceNew: true);

        _logger.LogInformation("Пароль восстановлен по резервному коду: {Username}", user.Username);
        return Ok(new RecoverResponse { RecoveryCode = newCode });
    }

    /// <summary>Перевыпуск резервного кода для действующей сессии.</summary>
    [HttpPost("recovery/regenerate")]
    [Authorize]
    public async Task<IActionResult> RegenerateRecovery(
        [FromBody] RegenerateRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        if (user is null) return NotFound();

        if (!IsValidAuthSecret(request.CurrentAuthSecret) ||
            !_hasher.Verify(request.CurrentAuthSecret, user.AuthHash, user.AuthSalt))
        {
            return Unauthorized(new ApiError { Error = "Текущий пароль неверен." });
        }

        var code = await EnsureRecoveryCodeAsync(user, cancellationToken, forceNew: true);
        return Ok(new RegenerateRecoveryResponse { RecoveryCode = code });
    }

    /// <summary>
    /// Возвращает действующий резервный код, если его ещё нет.
    /// forceNew = true всегда перевыпускает код (старый перестаёт работать).
    /// </summary>
    private async Task<string?> EnsureRecoveryCodeAsync(
        UserRecord user,
        CancellationToken cancellationToken,
        bool forceNew = false)
    {
        if (!forceNew && user.RecoveryHash is not null && user.RecoverySalt is not null)
        {
            // Код уже есть, но открытым текстом его никто не хранит.
            return null;
        }

        var code = RecoveryCode.Generate();
        var (hash, salt) = _hasher.Hash(RecoveryCode.Normalize(code));
        await _repository.UpdateRecoveryCodeAsync(user.Id, hash, salt, cancellationToken);
        return code;
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return NotFound();
        }

        if (!IsValidAuthSecret(request.CurrentAuthSecret) ||
            !IsValidAuthSecret(request.NewAuthSecret))
        {
            return BadRequest(new ApiError { Error = "Некорректный auth-secret." });
        }

        if (!_hasher.Verify(request.CurrentAuthSecret, user.AuthHash, user.AuthSalt))
        {
            _logger.LogWarning(
                "Неверный текущий пароль при смене пароля: пользователь {Username}, IP {Ip}",
                user.Username, HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new ApiError { Error = "Текущий пароль неверен." });
        }

        if (string.Equals(
                request.CurrentAuthSecret,
                request.NewAuthSecret,
                StringComparison.Ordinal))
        {
            return BadRequest(new ApiError
            {
                Error = "Новый пароль должен отличаться от текущего."
            });
        }

        // Текущее устройство получает токен новой версии: остальные сессии
        // отозваны, а бэкапы можно сразу перезаписать новым паролем.
        var (hash, salt) = _hasher.Hash(request.NewAuthSecret);
        if (!await _repository.UpdateUserPasswordAsync(user.Id, hash, salt, cancellationToken))
        {
            return NotFound();
        }

        var currentSessionId = JwtClaims.GetSessionId(User);
        var currentSession = currentSessionId is null
            ? null
            : await _sessions.GetSessionAsync(currentSessionId, cancellationToken);

        await _repository.IncrementTokenVersionAsync(user.Id, cancellationToken);
        await RevokeEverythingAsync(user.Id, "password-change", cancellationToken);

        // Вместо отозванной текущей сессии создаём новую с тем же устройством.
        var device = DeviceInfoNormalizer.FromSession(currentSession);
        var freshSession = await _sessions.CreateSessionAsync(user.Id, device, cancellationToken: cancellationToken);

        var updated = await _repository.GetUserByIdAsync(userId, cancellationToken) ?? user;
        var token = _tokens.CreateToken(updated, freshSession.Id);

        _logger.LogInformation("Пользователь {Username} сменил пароль", user.Username);
        return Ok(new ChangePasswordResponse
        {
            Token = token,
            SessionId = freshSession.Id
        });
    }

    /// <summary>Отзывает все токены пользователя (выход со всех устройств).</summary>
    [HttpPost("revoke-all")]
    [Authorize]
    public async Task<IActionResult> RevokeAll(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (await _repository.IncrementTokenVersionAsync(userId, cancellationToken))
        {
            await RevokeEverythingAsync(userId, "revoke-all", cancellationToken);
            _logger.LogInformation("Все сессии отозваны пользователем {UserId}", userId);
            return NoContent();
        }

        return NotFound();
    }

    /// <summary>
    /// Выход на текущем устройстве: отзывает только текущую серверную сессию
    /// и обрывает её живые соединения. Легаси-токен без sid — no-op.
    /// </summary>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var sessionId = JwtClaims.GetSessionId(User);
        if (!string.IsNullOrEmpty(sessionId))
        {
            await _sessions.RevokeSessionAsync(userId, sessionId, "logout", cancellationToken);
            _live?.AbortSession(sessionId);
        }

        return NoContent();
    }

    /// <summary>Удаляет аккаунт и все связанные данные без возможности восстановления.</summary>
    [HttpPost("delete-account")]
    [Authorize]
    public async Task<IActionResult> DeleteAccount(
        [FromBody] DeleteAccountRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return NotFound();
        }

        if (!IsValidAuthSecret(request.AuthSecret) ||
            !_hasher.Verify(request.AuthSecret, user.AuthHash, user.AuthSalt))
        {
            return Unauthorized(new ApiError { Error = "Неверный пароль." });
        }

        if (!await _repository.DeleteUserAsync(user.Id, cancellationToken))
        {
            return NotFound();
        }

        // Явно чистим сессии и привязки (не полагаемся на FK/каскады).
        await _sessions.DeleteAllForUserAsync(user.Id, cancellationToken);
        _live?.AbortUser(user.Id);

        _logger.LogInformation("Аккаунт {Username} удалён", user.Username);
        return NoContent();
    }

    /// <summary>
    /// Отзывает все активные сессии, отменяет привязки устройств пользователя
    /// и обрывает все его живые соединения (SignalR/TCP).
    /// </summary>
    private async Task RevokeEverythingAsync(
        string userId,
        string reason,
        CancellationToken cancellationToken)
    {
        await _sessions.RevokeAllSessionsAsync(userId, reason, cancellationToken: cancellationToken);
        await _sessions.CancelPairingsForUserAsync(userId, cancellationToken);
        _live?.AbortUser(userId);
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        return user is null ? NotFound() : Ok(ToProfile(user));
    }

    public static UserProfileDto ToProfile(UserRecord user, PresenceTracker? presence = null)
    {
        var (status, color) = presence?.GetStatus(user) ?? ("Онлайн", "#3BA55D");

        return new UserProfileDto
        {
            Id = user.Id,
            Username = user.Username,
            Tag = string.IsNullOrWhiteSpace(user.Tag) ? user.Username : user.Tag,
            EncryptionPublicKey = user.EncryptionPublicKey,
            SigningPublicKey = user.SigningPublicKey,
            Fingerprint = SecureChat.Core.Crypto.Fingerprint.Compute(user.SigningPublicKey),
            CreatedAt = user.CreatedAt,
            Nickname = user.Nickname,
            Bio = user.Bio,
            CoverBase64 = string.IsNullOrEmpty(user.CoverBase64) ? null : user.CoverBase64,
            StatusText = user.StatusExpiresAtUnixMs > 0 &&
                         user.StatusExpiresAtUnixMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                ? string.Empty
                : string.IsNullOrEmpty(user.StatusText) ? null : user.StatusText,
            StatusExpiresAtUnixMs = user.StatusExpiresAtUnixMs,
            AvatarBase64 = string.IsNullOrEmpty(user.AvatarBase64) ? null : user.AvatarBase64,
            StatusMessage = user.StatusMessage,
            OnlineStatus = status,
            OnlineStatusColor = color,
            LastSeenUnixMs = user.LastSeenUnixMs
        };
    }

    private static bool IsValidAuthSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            return Convert.FromBase64String(value).Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
