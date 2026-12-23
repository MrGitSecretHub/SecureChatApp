using System.Security.Claims;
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
/// Синхронизация метаданных контактов между устройствами пользователя.
/// Сервер хранит только шифротекст SCSYNC1:... и не умеет его прочитать.
/// </summary>
[ApiController]
[Authorize]
[Route("api/users/me/contact-meta")]
public sealed class ContactMetaController : ControllerBase
{
    public const int MaxPayloadChars = 262_144;
    public const string PayloadPrefix = "SCSYNC1:";

    private readonly DeviceSyncRepository _repository;
    private readonly ChatRepository _users;
    private readonly IHubContext<ChatHub>? _hub;
    private readonly TcpSessionRegistry? _tcpSessions;

    public ContactMetaController(
        DeviceSyncRepository repository,
        ChatRepository users,
        IHubContext<ChatHub>? hub = null,
        TcpSessionRegistry? tcpSessions = null)
    {
        _repository = repository;
        _users = users;
        _hub = hub;
        _tcpSessions = tcpSessions;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        var record = await _repository.GetContactMetaAsync(userId, cancellationToken);
        return record is null ? NoContent() : Ok(record);
    }

    [HttpPut]
    public async Task<IActionResult> Put(
        [FromBody] ContactMetaPutRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var user = await _users.GetUserByIdAsync(userId, cancellationToken);
        var supplied = Request.Headers["X-Identity-Fingerprint"].ToString();
        if (user is null ||
            string.IsNullOrWhiteSpace(supplied) ||
            !string.Equals(
                supplied,
                Fingerprint.Compute(user.SigningPublicKey),
                StringComparison.OrdinalIgnoreCase))
        {
            return Forbid();
        }

        var payload = request?.Payload;
        if (string.IsNullOrEmpty(payload))
        {
            return BadRequest(new ApiError { Error = "Пустая полезная нагрузка." });
        }

        if (payload.Length > MaxPayloadChars)
        {
            return BadRequest(new ApiError { Error = "Полезная нагрузка слишком большая." });
        }

        if (!payload.StartsWith(PayloadPrefix, StringComparison.Ordinal))
        {
            return BadRequest(new ApiError { Error = "Неизвестный формат синхронизации." });
        }

        var record = await _repository.PutContactMetaAsync(userId, payload, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        await DeviceSyncNotifier.NotifyAsync(_hub, _tcpSessions, userId, cancellationToken);
        return Ok(record);
    }

    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        await _repository.DeleteContactMetaAsync(userId, cancellationToken);
        Response.Headers.CacheControl = "no-store";
        return NoContent();
    }
}
