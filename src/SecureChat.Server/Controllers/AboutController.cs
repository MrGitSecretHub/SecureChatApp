using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/about")]
public sealed class AboutController : ControllerBase
{
    private readonly GitHubStarProxy _stars;

    public AboutController(GitHubStarProxy stars)
    {
        _stars = stars;
    }

    /// <summary>Публичное число звёзд репозитория с кэшем на сервере (без персональных данных).</summary>
    [HttpGet("stars")]
    public async Task<IActionResult> Stars(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var stars = await _stars.GetStarsAsync(false, cancellationToken);
        return Ok(new
        {
            repository = _stars.Repository,
            stars
        });
    }
}
