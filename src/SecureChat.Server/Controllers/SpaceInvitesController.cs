using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;

namespace SecureChat.Server.Controllers;

/// <summary>Публичная информация о ссылке-приглашении в пространство.</summary>
[ApiController]
[Route("api/invites")]
public sealed class SpaceInvitesController : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("{token}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Get(
        string token,
        [FromServices] SpaceRepository spaces,
        CancellationToken cancellationToken)
    {
        var invite = await spaces.GetInviteAsync(token, cancellationToken);
        if (invite is null || invite.RevokedAtUnixMs > 0)
        {
            return NotFound(new ApiError { Error = "Приглашение недействительно или отозвано." });
        }

        return Ok(invite);
    }
}
