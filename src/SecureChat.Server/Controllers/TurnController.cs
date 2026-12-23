using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/turn")]
public sealed class TurnController : ControllerBase
{
    private readonly TurnCredentialService _turn;

    public TurnController(TurnCredentialService turn)
    {
        _turn = turn;
    }

    [HttpGet("credentials")]
    public IActionResult Credentials()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (!_turn.IsConfigured)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "TURN сервер не настроен."
            });
        }

        return Ok(_turn.CreateCredentials(userId));
    }
}
