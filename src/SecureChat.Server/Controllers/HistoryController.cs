using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Core.Crypto;
using SecureChat.Server.Data;

namespace SecureChat.Server.Controllers;

/// <summary>
/// Резервная копия истории чатов. Сервер хранит только зашифрованный клиентом
/// архив и не умеет его читать: пароль остаётся у пользователя.
/// </summary>
[ApiController]
[Authorize]
[Route("api/users/me/history")]
public sealed class HistoryController : ControllerBase
{
    /// <summary>Ограничение размера архива (32 МБ).</summary>
    private const long MaxArchiveBytes = 32L * 1024 * 1024;

    private readonly IHostEnvironment _environment;
    private readonly ChatRepository _repository;

    public HistoryController(IHostEnvironment environment, ChatRepository repository)
    {
        _environment = environment;
        _repository = repository;
    }

    private string BackupDirectory =>
        Path.Combine(ServerDataPaths.ResolveDataDirectory(_environment), "history");

    private string? BackupPath(out string userId)
    {
        userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        if (!Guid.TryParse(userId, out _))
        {
            return null;
        }

        // Идентификатор пользователя — GUID, поэтому обход пути невозможен.
        return Path.Combine(BackupDirectory, userId + ".bin");
    }

    [HttpGet]
    public IActionResult Download()
    {
        var path = BackupPath(out _);
        if (path is null) return Unauthorized();
        if (!System.IO.File.Exists(path)) return NoContent();

        return PhysicalFile(path, "application/octet-stream", "history.bin");
    }

    [HttpGet("info")]
    public IActionResult Info()
    {
        var path = BackupPath(out _);
        if (path is null) return Unauthorized();

        var file = new FileInfo(path);
        if (!file.Exists)
        {
            return Ok(new { exists = false, size = 0L, updatedAtUnixMs = 0L });
        }

        return Ok(new
        {
            exists = true,
            size = file.Length,
            updatedAtUnixMs = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)
                .ToUnixTimeMilliseconds()
        });
    }

    [HttpPut]
    [RequestSizeLimit(MaxArchiveBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload(CancellationToken cancellationToken)
    {
        var path = BackupPath(out var userId);
        if (path is null) return Unauthorized();

        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        var supplied = Request.Headers["X-Identity-Fingerprint"].ToString();
        if (user is null ||
            string.IsNullOrWhiteSpace(supplied) ||
            !string.Equals(supplied, Fingerprint.Compute(user.SigningPublicKey),
                StringComparison.OrdinalIgnoreCase))
        {
            return Forbid();
        }

        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length == 0)
        {
            return BadRequest(new { error = "Пустой архив." });
        }

        if (buffer.Length > MaxArchiveBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                new { error = "Архив слишком большой." });
        }

        Directory.CreateDirectory(BackupDirectory);
        var temp = path + ".tmp";
        await System.IO.File.WriteAllBytesAsync(temp, buffer.ToArray(), cancellationToken);
        System.IO.File.Move(temp, path, overwrite: true);

        return Ok(new
        {
            exists = true,
            size = buffer.Length,
            updatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }

    [HttpDelete]
    public IActionResult Delete()
    {
        var path = BackupPath(out _);
        if (path is null) return Unauthorized();

        if (System.IO.File.Exists(path))
        {
            System.IO.File.Delete(path);
        }
        return NoContent();
    }
}
