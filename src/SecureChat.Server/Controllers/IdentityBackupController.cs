using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Core.Crypto;
using SecureChat.Server.Data;

namespace SecureChat.Server.Controllers;

/// <summary>
/// Зашифрованная копия Identity-ключей аккаунта. Позволяет входить с нескольких
/// устройств с одной и той же идентичностью: сервер хранит только шифротекст,
/// расшифровать который можно паролем аккаунта.
/// </summary>
[ApiController]
[Authorize]
[Route("api/users/me/identity")]
public sealed class IdentityBackupController : ControllerBase
{
    private const long MaxBackupBytes = 16 * 1024;
    private readonly IHostEnvironment _environment;
    private readonly ChatRepository _repository;

    public IdentityBackupController(IHostEnvironment environment, ChatRepository repository)
    {
        _environment = environment;
        _repository = repository;
    }

    private string BackupDirectory =>
        Path.Combine(ServerDataPaths.ResolveDataDirectory(_environment), "identity");

    private string? BackupPath()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId) || !Guid.TryParse(userId, out _))
        {
            return null;
        }
        return Path.Combine(BackupDirectory, userId + ".bin");
    }

    [HttpGet]
    public IActionResult Download()
    {
        var path = BackupPath();
        if (path is null) return Unauthorized();
        if (!System.IO.File.Exists(path)) return NoContent();
        return PhysicalFile(path, "application/octet-stream", "identity.bin");
    }

    [HttpPut]
    [RequestSizeLimit(MaxBackupBytes + 1024)]
    public async Task<IActionResult> Upload(CancellationToken cancellationToken)
    {
        var path = BackupPath();
        if (path is null) return Unauthorized();

        // Только владелец ключей может перезаписать бэкап. Сам JWT украсть
        // можно, приватный ключ — нельзя; отпечаток привязывает бэкап к аккаунту.
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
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
        if (buffer.Length == 0 || buffer.Length > MaxBackupBytes)
        {
            return BadRequest(new { error = "Некорректный размер бэкапа." });
        }

        Directory.CreateDirectory(BackupDirectory);
        var temp = path + ".tmp";
        await System.IO.File.WriteAllBytesAsync(temp, buffer.ToArray(), cancellationToken);
        System.IO.File.Move(temp, path, overwrite: true);
        return Ok(new { ok = true, size = buffer.Length });
    }

    [HttpDelete]
    public IActionResult Delete()
    {
        var path = BackupPath();
        if (path is null) return Unauthorized();
        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        return NoContent();
    }
}
