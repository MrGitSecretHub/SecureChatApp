using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Server.Data;
using SecureChat.Server.Hubs;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

/// <summary>
/// Журнал событий синхронизации устройств и зашифрованное состояние устройств
/// (прочитанные курсоры, черновики, реакции). Устройства пользователя забирают
/// новые события по курсору afterSeq; сервер видит только шифротекст payload.
/// </summary>
[ApiController]
[Authorize]
[Route("api/sync")]
public sealed class SyncController : ControllerBase
{
    private const int DefaultLimit = 200;
    private const int MinLimit = 1;
    private const int MaxLimit = 500;

    public const int MaxPayloadChars = 262_144;
    public const string PayloadPrefix = "SCSYNC1:";
    public const string DefaultStateKind = "state";

    private static readonly Regex DeviceIdPattern = new(
        "^[A-Za-z0-9_-]{1,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KindPattern = new(
        "^[A-Za-z0-9_-]{1,32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly DeviceSyncRepository _repository;
    private readonly ChatRepository? _users;
    private readonly IHubContext<ChatHub>? _hub;
    private readonly TcpSessionRegistry? _tcpSessions;

    public SyncController(
        DeviceSyncRepository repository,
        ChatRepository? users = null,
        IHubContext<ChatHub>? hub = null,
        TcpSessionRegistry? tcpSessions = null)
    {
        _repository = repository;
        _users = users;
        _hub = hub;
        _tcpSessions = tcpSessions;
    }

    [HttpGet("events")]
    public async Task<IActionResult> Events(
        [FromQuery] long afterSeq = 0,
        [FromQuery] int limit = DefaultLimit,
        CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        // Истёкшие сообщения не должны доставляться/храниться в ретрансляторе.
        await _repository.EnforceMessageExpiryAsync(cancellationToken);

        if (afterSeq < 0)
        {
            afterSeq = 0;
        }

        limit = Math.Clamp(limit, MinLimit, MaxLimit);
        Response.Headers.CacheControl = "no-store";

        var events = await _repository.GetEventsAsync(
            userId, afterSeq, limit, cancellationToken);
        var latestSeq = await _repository.GetLatestSeqAsync(userId, cancellationToken);
        var hasMore = events.Count > 0 &&
                      events.Count == limit &&
                      latestSeq > events[^1].Seq;

        return Ok(new SyncEventsResponse
        {
            Events = events,
            LatestSeq = latestSeq,
            HasMore = hasMore
        });
    }

    /// <summary>Зашифрованное состояние всех устройств аккаунта, обновлённое после afterUnixMs.</summary>
    [HttpGet("device-state")]
    public async Task<IActionResult> DeviceStates(
        [FromQuery] long afterUnixMs = 0,
        [FromQuery] int limit = DefaultLimit,
        CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        await _repository.EnforceMessageExpiryAsync(cancellationToken);
        Response.Headers.CacheControl = "no-store";

        var states = await _repository.GetDeviceStatesAsync(
            userId, afterUnixMs, Math.Clamp(limit, MinLimit, MaxLimit), cancellationToken);
        var latest = await _repository.GetDeviceStatesAsync(userId, 0, MaxLimit, cancellationToken);

        return Ok(new DeviceStateResponse
        {
            States = states,
            LatestUpdatedAtUnixMs = latest.Count == 0 ? 0 : latest.Max(s => s.UpdatedAtUnixMs)
        });
    }

    /// <summary>Публикует зашифрованное состояние текущего устройства.</summary>
    [HttpPut("device-state")]
    public async Task<IActionResult> PutDeviceState(
        [FromBody] DeviceStatePutRequest? request,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (!await IsFingerprintValidAsync(userId, cancellationToken))
        {
            return Forbid();
        }

        if (request is null ||
            string.IsNullOrWhiteSpace(request.DeviceId) ||
            !DeviceIdPattern.IsMatch(request.DeviceId))
        {
            return BadRequest(new ApiError { Error = "Некорректный идентификатор устройства." });
        }

        var kind = string.IsNullOrWhiteSpace(request.Kind) ? DefaultStateKind : request.Kind.Trim();
        if (!KindPattern.IsMatch(kind))
        {
            return BadRequest(new ApiError { Error = "Некорректный вид состояния." });
        }

        var payload = request.Payload;
        if (string.IsNullOrEmpty(payload) || payload.Length > MaxPayloadChars)
        {
            return BadRequest(new ApiError { Error = "Некорректный размер полезной нагрузки." });
        }

        if (!payload.StartsWith(PayloadPrefix, StringComparison.Ordinal))
        {
            return BadRequest(new ApiError { Error = "Неизвестный формат синхронизации." });
        }

        await _repository.EnforceMessageExpiryAsync(cancellationToken);
        var record = await _repository.PutDeviceStateAsync(
            userId, request.DeviceId, kind, payload, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        await DeviceSyncNotifier.NotifyAsync(_hub, _tcpSessions, userId, cancellationToken);
        return Ok(record);
    }

    /// <summary>Удаляет сохранённое состояние своего устройства (при выходе/сбросе).</summary>
    [HttpDelete("device-state")]
    public async Task<IActionResult> DeleteDeviceState(
        [FromQuery] string? deviceId = null,
        [FromQuery] string? kind = null,
        CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (!await IsFingerprintValidAsync(userId, cancellationToken))
        {
            return Forbid();
        }

        if (string.IsNullOrWhiteSpace(deviceId) || !DeviceIdPattern.IsMatch(deviceId))
        {
            return BadRequest(new ApiError { Error = "Некорректный идентификатор устройства." });
        }

        await _repository.DeleteDeviceStateAsync(
            userId, deviceId, string.IsNullOrWhiteSpace(kind) ? DefaultStateKind : kind,
            cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return NoContent();
    }

    private async Task<bool> IsFingerprintValidAsync(
        string userId,
        CancellationToken cancellationToken)
    {
        if (_users is null)
        {
            return false;
        }

        var user = await _users.GetUserByIdAsync(userId, cancellationToken);
        var supplied = Request.Headers["X-Identity-Fingerprint"].ToString();
        return user is not null &&
               !string.IsNullOrWhiteSpace(supplied) &&
               string.Equals(
                   supplied,
                   Fingerprint.Compute(user.SigningPublicKey),
                   StringComparison.OrdinalIgnoreCase);
    }
}
