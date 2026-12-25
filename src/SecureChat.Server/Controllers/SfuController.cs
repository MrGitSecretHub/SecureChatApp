using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Core.Contracts;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/calls")]
public sealed class SfuController : ControllerBase
{
    private readonly SfuTokenService _sfu;
    private readonly SfuMetricsService _metrics;

    public SfuController(SfuTokenService sfu, SfuMetricsService metrics)
    {
        _sfu = sfu;
        _metrics = metrics;
    }


    [HttpGet("sfu-metrics")]
    public async Task<IActionResult> Metrics(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(await _metrics.GetMetricsAsync(cancellationToken));
    }

    [HttpPost("sfu-token")]
    public IActionResult Token([FromBody] SfuTokenRequest? request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }
        if (request is null || string.IsNullOrWhiteSpace(request.CallId) || request.CallId.Length > 128)
        {
            return BadRequest(new { error = "Некорректный идентификатор звонка." });
        }
        if (!_sfu.IsConfigured)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "SFU не настроен."
            });
        }

        var username = User.FindFirstValue(ClaimTypes.Name)
            ?? User.FindFirstValue("username")
            ?? string.Empty;
        return Ok(_sfu.CreateToken(
            userId,
            username,
            request.CallId,
            string.IsNullOrWhiteSpace(request.DisplayName) ? username : request.DisplayName));
    }
}
