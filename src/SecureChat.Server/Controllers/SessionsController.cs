using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

/// <summary>
/// Управление серверными сессиями (устройствами) пользователя.
/// Текущая сессия определяется claim'ом "sid" в JWT.
/// </summary>
[ApiController]
[Authorize]
[Route("api/auth/sessions")]
public sealed class SessionsController : ControllerBase
{
    private readonly ChatRepository _repository;
    private readonly DeviceSessionRepository _sessions;
    private readonly JwtTokenService _tokens;
    private readonly LiveConnectionRegistry? _live;

    public SessionsController(
        ChatRepository repository,
        DeviceSessionRepository sessions,
        JwtTokenService tokens,
        LiveConnectionRegistry? liveConnections = null)
    {
        _repository = repository;
        _sessions = sessions;
        _tokens = tokens;
        _live = liveConnections;
    }

    /// <summary>Список активных сессий пользователя (свежие сверху).</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var currentSessionId = JwtClaims.GetSessionId(User);
        var sessions = await _sessions.ListActiveSessionsAsync(userId, cancellationToken);
        var items = sessions
            .Select(session => new SessionInfoDto
            {
                Id = session.Id,
                DeviceId = session.DeviceId,
                DeviceName = session.DeviceName,
                Platform = session.Platform,
                AppVersion = session.AppVersion,
                CreatedAtUnixMs = session.CreatedAtUnixMs,
                LastSeenAtUnixMs = session.LastSeenUnixMs,
                IsCurrent = !string.IsNullOrEmpty(currentSessionId) &&
                            string.Equals(session.Id, currentSessionId, StringComparison.Ordinal)
            })
            .ToList();

        return Ok(new SessionListResponse
        {
            CurrentSessionId = currentSessionId ?? string.Empty,
            Sessions = items
        });
    }

    /// <summary>Отзывает одну свою активную сессию и обрывает её живые соединения.</summary>
    [HttpDelete("{sessionId}")]
    public async Task<IActionResult> Revoke(string sessionId, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 128)
        {
            return NotFound(new ApiError { Error = "Сессия не найдена." });
        }

        // RevokeSessionAsync проверяет владельца и что сессия ещё активна.
        if (!await _sessions.RevokeSessionAsync(userId, sessionId, "revoked", cancellationToken))
        {
            return NotFound(new ApiError { Error = "Сессия не найдена." });
        }

        _live?.AbortSession(sessionId);
        return NoContent();
    }

    /// <summary>
    /// Отзывает все остальные сессии (и текущую строку сессии), увеличивает
    /// TokenVersion для легаси-токенов и выдаёт новой устройству свежий токен
    /// с новой серверной сессией.
    /// </summary>
    [HttpPost("revoke-others")]
    public async Task<IActionResult> RevokeOthers(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeviceInfoDto? device,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var currentSessionId = JwtClaims.GetSessionId(User);
        UserSessionRecord? currentSession = null;
        if (!string.IsNullOrEmpty(currentSessionId))
        {
            currentSession = await _sessions.GetSessionAsync(currentSessionId, cancellationToken);
            if (currentSession is not null &&
                !string.Equals(currentSession.UserId, userId, StringComparison.Ordinal))
            {
                currentSession = null;
            }
        }

        // Метаданные нового устройства: из тела запроса, иначе копия текущей
        // сессии, иначе пустые значения.
        var targetDevice = device is not null
            ? DeviceInfoNormalizer.Normalize(device)
            : DeviceInfoNormalizer.FromSession(currentSession);

        if (!await _repository.IncrementTokenVersionAsync(userId, cancellationToken))
        {
            return NotFound();
        }

        // Включая текущий sid: его строка отзывается, а ниже создаётся новая.
        await _sessions.RevokeAllSessionsAsync(
            userId, "revoke-others", cancellationToken: cancellationToken);
        _live?.AbortUser(userId);

        var updated = await _repository.GetUserByIdAsync(userId, cancellationToken);
        if (updated is null)
        {
            return NotFound();
        }

        var freshSession = await _sessions.CreateSessionAsync(
            userId, targetDevice, cancellationToken: cancellationToken);
        var token = _tokens.CreateToken(updated, freshSession.Id);

        return Ok(new RevokeOtherSessionsResponse
        {
            Token = token,
            SessionId = freshSession.Id
        });
    }
}
