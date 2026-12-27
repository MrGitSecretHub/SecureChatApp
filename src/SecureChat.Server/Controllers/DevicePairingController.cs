using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Server.Data;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

/// <summary>
/// QR-привязка нового устройства: новое устройство создаёт запрос (анонимно)
/// и опрашивает его по секрету, подтверждающее устройство (JWT) одобряет запрос
/// и загружает непрозрачный зашифрованный ECDH-бандл. Сервер не расшифровывает
/// бандл и не хранит секрет опроса в открытом виде.
/// </summary>
[ApiController]
[Route("api/device-pairing")]
public sealed class DevicePairingController : ControllerBase
{
    public const long PairingTtlMs = 180_000;
    public const int MaxCiphertextBytes = 16 * 1024;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int PollSecretHashSize = 32;
    private const int MaxSecretBytes = 256;

    private readonly DeviceSessionRepository _sessions;
    private readonly ChatRepository _users;
    private readonly JwtTokenService _tokens;
    private readonly LiveConnectionRegistry? _live;
    private readonly ILogger<DevicePairingController> _logger;

    public DevicePairingController(
        DeviceSessionRepository sessions,
        ChatRepository users,
        JwtTokenService tokens,
        ILogger<DevicePairingController> logger,
        LiveConnectionRegistry? liveConnections = null)
    {
        _sessions = sessions;
        _users = users;
        _tokens = tokens;
        _logger = logger;
        _live = liveConnections;
    }

    /// <summary>Создаёт запрос привязки (QR). Доступно без аутентификации.</summary>
    [HttpPost("requests")]
    [AllowAnonymous]
    [EnableRateLimiting("pairing-create")]
    public async Task<IActionResult> CreateRequest(
        [FromBody] DevicePairingCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new ApiError { Error = "Некорректный запрос." });
        }

        if (string.IsNullOrWhiteSpace(request.EphemeralPublicKey) ||
            request.EphemeralPublicKey.Length > 2048 ||
            !PublicKeyValidator.IsValidEncryptionKey(request.EphemeralPublicKey))
        {
            return BadRequest(new ApiError { Error = "Некорректный одноразовый публичный ключ." });
        }

        if (!TryDecodeBase64(request.PollSecretHash, out var pollSecretHash) ||
            pollSecretHash.Length != PollSecretHashSize)
        {
            return BadRequest(new ApiError { Error = "Некорректный хеш секрета опроса." });
        }

        var now = NowMs();
        await PurgeExpiredAsync(now, cancellationToken);

        var pairingId = Guid.NewGuid().ToString("N");
        var expiresAt = now + PairingTtlMs;
        await _sessions.CreatePairingAsync(
            request, pairingId, pollSecretHash, now, expiresAt, cancellationToken);

        return Ok(new DevicePairingCreateResponse
        {
            PairingId = pairingId,
            ExpiresAtUnixMs = expiresAt,
            PollIntervalMs = 1000
        });
    }

    /// <summary>Данные запроса для подтверждающего устройства (без секрета опроса).</summary>
    [HttpGet("requests/{id}/info")]
    [Authorize]
    public async Task<IActionResult> GetInfo(string id, CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var now = NowMs();
        await PurgeExpiredAsync(now, cancellationToken);

        if (!IsValidPairingId(id))
        {
            return PairingNotFound();
        }

        var row = await _sessions.GetPairingAsync(id, cancellationToken);
        if (row is null ||
            row.ExpiresAtUnixMs <= now ||
            row.Status is not (PairingStatuses.Pending or PairingStatuses.Approved))
        {
            return PairingNotFound();
        }

        return Ok(new DevicePairingInfoDto
        {
            PairingId = row.Id,
            EphemeralPublicKey = row.EphemeralPublicKey,
            DeviceName = row.DeviceName,
            Platform = row.Platform,
            AppVersion = row.AppVersion,
            ExpiresAtUnixMs = row.ExpiresAtUnixMs,
            Status = row.Status
        });
    }

    /// <summary>
    /// Подтверждает привязку: pending → approved и выдаёт токен новой сессии.
    /// Строка UserSessions ещё НЕ создаётся — токен заработает только после
    /// загрузки бандла подтверждающим устройством.
    /// </summary>
    [HttpPost("requests/{id}/approve")]
    [Authorize]
    public async Task<IActionResult> Approve(string id, CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var now = NowMs();
        await PurgeExpiredAsync(now, cancellationToken);

        if (!IsValidPairingId(id))
        {
            return PairingNotFound();
        }

        var row = await _sessions.GetPairingAsync(id, cancellationToken);
        if (row is null || row.ExpiresAtUnixMs <= now)
        {
            return PairingNotFound();
        }

        if (!string.Equals(row.Status, PairingStatuses.Pending, StringComparison.Ordinal))
        {
            return Conflict(new ApiError { Error = "Запрос привязки уже обработан." });
        }

        var user = await _users.GetUserByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Unauthorized();
        }

        // Новый sid генерируется заранее, но сессия появится в БД только
        // при загрузке бандла (атомарно с approved → ready).
        var sessionId = Guid.NewGuid().ToString("N");
        if (!await _sessions.ApprovePairingAsync(id, userId, sessionId, now, cancellationToken))
        {
            var latest = await _sessions.GetPairingAsync(id, cancellationToken);
            return latest is null || latest.ExpiresAtUnixMs <= now
                ? PairingNotFound()
                : Conflict(new ApiError { Error = "Запрос привязки уже обработан." });
        }

        var token = _tokens.CreateToken(user, sessionId);
        return Ok(new DevicePairingApproveResponse
        {
            Token = token,
            SessionId = sessionId,
            ExpiresAtUnixMs = row.ExpiresAtUnixMs
        });
    }

    /// <summary>
    /// Загружает зашифрованный бандл (ключи идентичности + токен) и атомарно
    /// создаёт серверную сессию новой устройство с метаданными из запроса.
    /// </summary>
    [HttpPut("requests/{id}/bundle")]
    [Authorize]
    public async Task<IActionResult> UploadBundle(
        string id,
        [FromBody] DevicePairingBundleRequest request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var now = NowMs();
        await PurgeExpiredAsync(now, cancellationToken);

        if (!IsValidPairingId(id))
        {
            return PairingNotFound();
        }

        var row = await _sessions.GetPairingAsync(id, cancellationToken);
        if (row is null || row.ExpiresAtUnixMs <= now)
        {
            return PairingNotFound();
        }

        if (!string.Equals(row.Status, PairingStatuses.Approved, StringComparison.Ordinal))
        {
            return Conflict(new ApiError
            {
                Error = row.Status == PairingStatuses.Pending
                    ? "Запрос привязки ещё не подтверждён."
                    : "Запрос привязки уже обработан."
            });
        }

        if (!string.Equals(row.ApprovedByUserId, userId, StringComparison.Ordinal))
        {
            return Forbid();
        }

        var user = await _users.GetUserByIdAsync(userId, cancellationToken);
        if (user is null || !IsValidIdentityFingerprint(user))
        {
            return Forbid();
        }

        string? validationError = null;
        if (request is null || !IsValidBundleRequest(request, out validationError))
        {
            return BadRequest(new ApiError { Error = validationError ?? "Некорректный бандл привязки." });
        }

        var bundle = new DevicePairingEncryptedBundle
        {
            EphemeralPublicKey = request.EphemeralPublicKey,
            Nonce = request.Nonce,
            Tag = request.Tag,
            Ciphertext = request.Ciphertext
        };
        var bundleJson = JsonSerializer.Serialize(bundle);

        if (!await _sessions.TryStorePairingBundleAsync(id, userId, bundleJson, now, cancellationToken))
        {
            var latest = await _sessions.GetPairingAsync(id, cancellationToken);
            return latest is null || latest.ExpiresAtUnixMs <= now
                ? PairingNotFound()
                : Conflict(new ApiError { Error = "Запрос привязки уже обработан." });
        }

        _logger.LogInformation(
            "Устройство {DeviceName} привязано пользователем {UserId}", row.DeviceName, userId);
        return Ok(new { ok = true });
    }

    /// <summary>
    /// Опрос статуса привязки новым устройством. Секрет передаётся в заголовке
    /// X-Pairing-Secret (base64); проверяется по SHA-256 в фиксированное время.
    /// Готовый бандл выдаётся ровно один раз.
    /// </summary>
    [HttpGet("requests/{id}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetStatus(string id, CancellationToken cancellationToken)
    {
        SetNoStore();
        var now = NowMs();
        await PurgeExpiredAsync(now, cancellationToken);

        if (!IsValidPairingId(id))
        {
            return PairingNotFound();
        }

        var row = await _sessions.GetPairingAsync(id, cancellationToken);
        if (row is null || row.ExpiresAtUnixMs <= now)
        {
            return PairingNotFound();
        }

        if (!VerifyPollSecret(row, Header("X-Pairing-Secret")))
        {
            return PairingNotFound();
        }

        switch (row.Status)
        {
            case PairingStatuses.Pending:
                return Ok(new DevicePairingStatusResponse
                {
                    Status = PairingStatuses.Pending,
                    ExpiresAtUnixMs = row.ExpiresAtUnixMs,
                    Bundle = null
                });
            case PairingStatuses.Approved:
                return Ok(new DevicePairingStatusResponse
                {
                    Status = PairingStatuses.Approved,
                    ExpiresAtUnixMs = row.ExpiresAtUnixMs,
                    Bundle = null
                });
            case PairingStatuses.Ready:
            {
                var claimed = await _sessions.ClaimReadyPairingAsync(id, now, cancellationToken);
                if (claimed?.BundleJson is null)
                {
                    return PairingNotFound();
                }

                DevicePairingEncryptedBundle? bundle;
                try
                {
                    bundle = JsonSerializer.Deserialize<DevicePairingEncryptedBundle>(claimed.BundleJson);
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Повреждённый бандл привязки {PairingId}", ServerLog.Safe(id));
                    return PairingNotFound();
                }

                if (bundle is null)
                {
                    return PairingNotFound();
                }

                return Ok(new DevicePairingStatusResponse
                {
                    Status = PairingStatuses.Ready,
                    ExpiresAtUnixMs = claimed.ExpiresAtUnixMs,
                    Bundle = bundle
                });
            }
            default:
                return PairingNotFound();
        }
    }

    /// <summary>Отмена запроса привязки новым устройством (по секрету опроса).</summary>
    [HttpDelete("requests/{id}")]
    [AllowAnonymous]
    public async Task<IActionResult> DeleteRequest(string id, CancellationToken cancellationToken)
    {
        SetNoStore();
        var now = NowMs();
        await PurgeExpiredAsync(now, cancellationToken);

        if (!IsValidPairingId(id))
        {
            return PairingNotFound();
        }

        var row = await _sessions.GetPairingAsync(id, cancellationToken);
        if (row is null || row.ExpiresAtUnixMs <= now)
        {
            return PairingNotFound();
        }

        if (!VerifyPollSecret(row, Header("X-Pairing-Secret")))
        {
            return PairingNotFound();
        }

        var sessionId = row.ApprovedSessionId;
        if (!await _sessions.DeletePairingAndSessionAsync(id, cancellationToken))
        {
            return PairingNotFound();
        }

        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            _live?.AbortSession(sessionId);
        }

        return NoContent();
    }

    private async Task PurgeExpiredAsync(long nowUnixMs, CancellationToken cancellationToken)
    {
        var expiredSessions = await _sessions.PurgeExpiredPairingsAsync(nowUnixMs, cancellationToken);
        if (expiredSessions.Count > 0)
        {
            _live?.AbortSessions(expiredSessions);
        }
    }

    private bool IsValidIdentityFingerprint(UserRecord user)
    {
        var supplied = Header("X-Identity-Fingerprint").Trim();
        if (string.IsNullOrWhiteSpace(supplied))
        {
            return false;
        }

        return TryComputeFingerprint(user.SigningPublicKey, out var expected) &&
               string.Equals(supplied, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryComputeFingerprint(string signingPublicKey, out string fingerprint)
    {
        try
        {
            fingerprint = Fingerprint.Compute(signingPublicKey);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            fingerprint = string.Empty;
            return false;
        }
    }

    private static bool IsValidBundleRequest(DevicePairingBundleRequest request, out string? error)
    {
        if (string.IsNullOrWhiteSpace(request.EphemeralPublicKey) ||
            request.EphemeralPublicKey.Length > 2048 ||
            !PublicKeyValidator.IsValidEncryptionKey(request.EphemeralPublicKey))
        {
            error = "Некорректный одноразовый публичный ключ.";
            return false;
        }

        if (!TryDecodeBase64(request.Nonce, out var nonce) || nonce.Length != NonceSize)
        {
            error = "Некорректный nonce (ожидается 12 байт base64).";
            return false;
        }

        if (!TryDecodeBase64(request.Tag, out var tag) || tag.Length != TagSize)
        {
            error = "Некорректный tag (ожидается 16 байт base64).";
            return false;
        }

        if (string.IsNullOrEmpty(request.Ciphertext) ||
            request.Ciphertext.Length > 32_768 ||
            !TryDecodeBase64(request.Ciphertext, out var ciphertext) ||
            ciphertext.Length == 0 ||
            ciphertext.Length > MaxCiphertextBytes)
        {
            error = "Некорректный шифротекст (1–16384 байт base64).";
            return false;
        }

        error = null;
        return true;
    }

    private static bool VerifyPollSecret(DevicePairingRecord row, string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return false;
        }

        var trimmed = headerValue.Trim();
        if (trimmed.Length > 512 || !TryDecodeBase64(trimmed, out var secret))
        {
            return false;
        }

        if (secret.Length == 0 || secret.Length > MaxSecretBytes)
        {
            return false;
        }

        var hash = SHA256.HashData(secret);
        return row.PollSecretHash.Length == hash.Length &&
               CryptographicOperations.FixedTimeEquals(row.PollSecretHash, hash);
    }

    private static bool TryDecodeBase64(string? value, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32_768)
        {
            return false;
        }

        try
        {
            bytes = Convert.FromBase64String(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsValidPairingId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        id.Length is >= 16 and <= 64 &&
        id.All(char.IsAsciiHexDigit);

    private static NotFoundObjectResult PairingNotFound() =>
        new(new ApiError { Error = "Запрос привязки не найден." });

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private string? CurrentUserId() =>
        HttpContext?.User?.FindFirstValue(ClaimTypes.NameIdentifier);

    private string Header(string name) =>
        HttpContext?.Request?.Headers[name].ToString() ?? string.Empty;

    private void SetNoStore()
    {
        if (HttpContext is not null)
        {
            HttpContext.Response.Headers["Cache-Control"] = "no-store";
            HttpContext.Response.Headers["Pragma"] = "no-cache";
        }
    }
}
