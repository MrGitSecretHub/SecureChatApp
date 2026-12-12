using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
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
    private readonly EmailCodeService _emailCodes;
    private readonly LoginGuard _guard;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        ChatRepository repository,
        PasswordHasher hasher,
        JwtTokenService tokens,
        EmailCodeService emailCodes,
        LoginGuard guard,
        ILogger<AuthController> logger)
    {
        _repository = repository;
        _hasher = hasher;
        _tokens = tokens;
        _emailCodes = emailCodes;
        _guard = guard;
        _logger = logger;
    }

    private IActionResult? CheckLocked(string key)
    {
        if (!_guard.IsLocked(key, out var until)) return null;
        var minutes = Math.Max(1, (int)Math.Ceiling((until - DateTimeOffset.UtcNow).TotalMinutes));
        return StatusCode(StatusCodes.Status423Locked, new ApiError
        {
            Error = $"Слишком много неудачных попыток. Повторите через {minutes} мин."
        });
    }

    [HttpPost("email/request")]
    [AllowAnonymous]
    public async Task<IActionResult> RequestEmailCode(
        [FromBody] EmailCodeRequest request,
        CancellationToken cancellationToken)
    {
        var email = (request.Email ?? string.Empty).Trim();
        var purpose = request.Purpose?.Trim() ?? string.Empty;
        if (!IsValidEmail(email))
        {
            return BadRequest(new ApiError { Error = "Некорректный e-mail." });
        }
        if (purpose is not ("register" or "login" or "reset"))
        {
            return BadRequest(new ApiError { Error = "Неизвестная цель кода." });
        }
        if (!_emailCodes.IsConfigured)
        {
            return BadRequest(new ApiError { Error = "SMTP-сервер не настроен на сервере." });
        }

        var existing = await _repository.GetUserByEmailAsync(email, cancellationToken);
        if (purpose == "register" && existing is not null)
            return Conflict(new ApiError { Error = "Этот e-mail уже занят." });
        if (purpose is "login" or "reset" && existing is null)
            return NotFound(new ApiError { Error = "Пользователь с таким e-mail не найден." });

        if (!_guard.CanRequestCode(email))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new ApiError
            {
                Error = "Слишком много запросов кода. Повторите позже."
            });
        }

        if (!await _emailCodes.SendAsync(email, purpose, cancellationToken))
        {
            return BadRequest(new ApiError
            {
                Error = "Не удалось отправить письмо. Проверьте SMTP-настройки и разрешённый IP-адрес сервера в Brevo."
            });
        }
        return Ok(new { status = "ok" });
    }

    [HttpPost("reset")]
    [AllowAnonymous]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var email = (request.Email ?? string.Empty).Trim();
        var code = (request.Code ?? string.Empty).Trim();
        if (!IsValidEmail(email) || !IsValidAuthSecret(request.NewAuthSecret))
        {
            return BadRequest(new ApiError { Error = "Некорректные данные." });
        }

        var codeKey = $"code:{email}:reset";
        var locked = CheckLocked(codeKey);
        if (locked is not null) return locked;

        if (!await _emailCodes.VerifyAsync(email, "reset", code, cancellationToken))
        {
            _guard.RecordFailure(codeKey);
            return BadRequest(new ApiError { Error = "Неверный или истёкший код." });
        }
        _guard.Reset(codeKey);

        var (hash, salt) = _hasher.Hash(request.NewAuthSecret);
        if (!await _repository.ResetPasswordAsync(email, hash, salt, cancellationToken))
            return NotFound(new ApiError { Error = "Пользователь не найден." });

        // Сброс пароля отзывает все старые сессии.
        var resetUser = await _repository.GetUserByEmailAsync(email, cancellationToken);
        if (resetUser is not null)
        {
            await _repository.IncrementTokenVersionAsync(resetUser.Id, cancellationToken);
        }
        return Ok(new { status = "ok" });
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

        var email = string.IsNullOrWhiteSpace(request.Email)
            ? null
            : request.Email.Trim();

        if (email is not null)
        {
            if (!IsValidEmail(email))
            {
                return BadRequest(new ApiError { Error = "Некорректный адрес электронной почты." });
            }

            if (await _repository.GetUserByEmailAsync(email, cancellationToken) is not null)
            {
                return Conflict(new ApiError { Error = "Эта почта уже зарегистрирована." });
            }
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

        var emailValue = request.Email?.Trim();
        if (!string.IsNullOrWhiteSpace(emailValue))
        {
            var codeKey = $"code:{emailValue}:register";
            var locked = CheckLocked(codeKey);
            if (locked is not null) return locked;

            if (string.IsNullOrWhiteSpace(request.EmailCode) ||
                !await _emailCodes.VerifyAsync(emailValue, "register", request.EmailCode!, cancellationToken))
            {
                _guard.RecordFailure(codeKey);
                return BadRequest(new ApiError { Error = "Неверный или истёкший код из письма." });
            }
            _guard.Reset(codeKey);
        }

        var (hash, salt) = _hasher.Hash(request.AuthSecret);

        // Резервный код восстановления: показывается один раз, на сервере — только хеш.
        var recoveryCode = RecoveryCode.Generate();
        var (recoveryHash, recoverySalt) = _hasher.Hash(RecoveryCode.Normalize(recoveryCode));

        var user = new UserRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Username = username,
            Email = email,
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

        return Ok(new AuthResponse
        {
            Token = _tokens.CreateToken(user),
            User = ToProfile(user),
            RecoveryCode = recoveryCode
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

        UserRecord? user;
        if (login.Contains('@') && IsValidEmail(login))
        {
            user = await _repository.GetUserByEmailAsync(login, cancellationToken);
        }
        else
        {
            user = await _repository.GetUserByUsernameAsync(login, cancellationToken);
        }

        if (user is null || !IsValidAuthSecret(request.AuthSecret))
        {
            _hasher.VerifyDummy(request.AuthSecret ?? string.Empty);
            _guard.RecordFailure(guardKey);
            return Unauthorized(new ApiError { Error = "Неверное имя пользователя/почта или пароль." });
        }

        if (!_hasher.Verify(request.AuthSecret, user.AuthHash, user.AuthSalt))
        {
            _guard.RecordFailure(guardKey);
            return Unauthorized(new ApiError { Error = "Неверное имя пользователя/почта или пароль." });
        }

        if (!string.IsNullOrWhiteSpace(request.EmailCode))
        {
            if (string.IsNullOrWhiteSpace(user.Email) ||
                !await _emailCodes.VerifyAsync(user.Email, "login", request.EmailCode!, cancellationToken))
            {
                _guard.RecordFailure(guardKey);
                return Unauthorized(new ApiError { Error = "Неверный или истёкший код из письма." });
            }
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

        // Старые аккаунты могли не иметь резервного кода: выдаём при первом входе,
        // чтобы пользователь сохранил его и мог восстановить доступ без почты.
        var recoveryCode = await EnsureRecoveryCodeAsync(user, cancellationToken);

        return Ok(new AuthResponse
        {
            Token = _tokens.CreateToken(user),
            User = ToProfile(user),
            RecoveryCode = recoveryCode
        });
    }

    /// <summary>Сброс пароля по резервному коду — без e-mail и SMTP.</summary>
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

        var user = username.Contains('@') && IsValidEmail(username)
            ? await _repository.GetUserByEmailAsync(username, cancellationToken)
            : await _repository.GetUserByUsernameAsync(username, cancellationToken);

        var normalized = RecoveryCode.Normalize(request.RecoveryCode);
        if (user?.RecoveryHash is null || user.RecoverySalt is null ||
            string.IsNullOrEmpty(normalized) ||
            !_hasher.Verify(normalized, user.RecoveryHash, user.RecoverySalt))
        {
            _hasher.VerifyDummy(normalized);
            _guard.RecordFailure(guardKey);
            return Unauthorized(new ApiError
            {
                Error = "Неверный логин или резервный код."
            });
        }

        _guard.Reset(guardKey);

        var (hash, salt) = _hasher.Hash(request.NewAuthSecret);
        await _repository.UpdateUserPasswordAsync(user.Id, hash, salt, cancellationToken);
        await _repository.IncrementTokenVersionAsync(user.Id, cancellationToken);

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

        var (hash, salt) = _hasher.Hash(request.NewAuthSecret);
        if (!await _repository.UpdateUserPasswordAsync(user.Id, hash, salt, cancellationToken))
        {
            return NotFound();
        }
        await _repository.IncrementTokenVersionAsync(user.Id, cancellationToken);

        // Текущее устройство получает токен новой версии: остальные сессии
        // отозваны, а бэкапы можно сразу перезаписать новым паролем.
        var updated = await _repository.GetUserByIdAsync(userId, cancellationToken) ?? user;
        var token = _tokens.CreateToken(updated);

        _logger.LogInformation("Пользователь {Username} сменил пароль", user.Username);
        return Ok(new ChangePasswordResponse { Token = token });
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

        return await _repository.IncrementTokenVersionAsync(userId, cancellationToken)
            ? NoContent()
            : NotFound();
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

        _logger.LogInformation("Аккаунт {Username} удалён", user.Username);
        return NoContent();
    }

    private static bool IsValidEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            var addr = new System.Net.Mail.MailAddress(value);
            return addr.Address == value;
        }
        catch
        {
            return false;
        }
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
