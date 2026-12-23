using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;

namespace SecureChat.Server.Controllers;

/// <summary>
/// Журнал событий синхронизации устройств. Устройства пользователя забирают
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

    private readonly DeviceSyncRepository _repository;

    public SyncController(DeviceSyncRepository repository)
    {
        _repository = repository;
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
}
