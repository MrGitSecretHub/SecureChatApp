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
/// Резервная копия истории чатов. Сервер хранит только зашифрованный клиентом
/// архив и не умеет его читать: пароль остаётся у пользователя.
/// </summary>
[ApiController]
[Authorize]
[Route("api/users/me/history")]
public sealed class HistoryController : ControllerBase
{
    /// <summary>Ограничение размера архива (32 МБ).</summary>
    public const long MaxArchiveBytes = 32L * 1024 * 1024;

    private readonly IHostEnvironment _environment;
    private readonly ChatRepository _repository;
    private readonly IHubContext<ChatHub>? _hub;
    private readonly TcpSessionRegistry? _tcpSessions;

    public HistoryController(
        IHostEnvironment environment,
        ChatRepository repository,
        IHubContext<ChatHub>? hub = null,
        TcpSessionRegistry? tcpSessions = null)
    {
        _environment = environment;
        _repository = repository;
        _hub = hub;
        _tcpSessions = tcpSessions;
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

    private string? AutoBackupPath(out string userId)
    {
        userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        if (!Guid.TryParse(userId, out _))
        {
            return null;
        }

        return Path.Combine(BackupDirectory, userId + ".auto.bin");
    }

    private async Task<bool> IsFingerprintValidAsync(
        string userId,
        CancellationToken cancellationToken)
    {
        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        var supplied = Request.Headers["X-Identity-Fingerprint"].ToString();
        return user is not null &&
               !string.IsNullOrWhiteSpace(supplied) &&
               string.Equals(
                   supplied,
                   Fingerprint.Compute(user.SigningPublicKey),
                   StringComparison.OrdinalIgnoreCase);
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

        if (!await IsFingerprintValidAsync(userId, cancellationToken))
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

    // ============================================================
    // Автоматическая синхронизация истории между устройствами
    // (отдельный файл {userId}.auto.bin, не пересекается с {userId}.bin).
    // ============================================================

    private static DeviceSyncArchiveInfo BuildAutoInfo(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            return new DeviceSyncArchiveInfo
            {
                Exists = false,
                Size = 0,
                UpdatedAtUnixMs = 0
            };
        }

        return new DeviceSyncArchiveInfo
        {
            Exists = true,
            Size = file.Length,
            UpdatedAtUnixMs = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)
                .ToUnixTimeMilliseconds()
        };
    }

    [HttpGet("sync/info")]
    public IActionResult SyncInfo()
    {
        var path = AutoBackupPath(out _);
        if (path is null) return Unauthorized();

        Response.Headers.CacheControl = "no-store";
        return Ok(BuildAutoInfo(path));
    }

    [HttpGet("sync")]
    public IActionResult DownloadSync()
    {
        var path = AutoBackupPath(out _);
        if (path is null) return Unauthorized();

        Response.Headers.CacheControl = "no-store";
        if (!System.IO.File.Exists(path)) return NoContent();

        return PhysicalFile(path, "application/octet-stream", "history-sync.bin");
    }

    [HttpPut("sync")]
    [RequestSizeLimit(MaxArchiveBytes + 1024 * 1024)]
    public async Task<IActionResult> UploadSync(CancellationToken cancellationToken)
    {
        var path = AutoBackupPath(out var userId);
        if (path is null) return Unauthorized();

        if (!await IsFingerprintValidAsync(userId, cancellationToken))
        {
            return Forbid();
        }

        Directory.CreateDirectory(BackupDirectory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        long total = 0;
        var tooLarge = false;

        try
        {
            await using (var output = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                while (true)
                {
                    var read = await Request.Body.ReadAsync(
                        buffer.AsMemory(0, buffer.Length), cancellationToken);
                    if (read <= 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > MaxArchiveBytes)
                    {
                        tooLarge = true;
                        break;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            if (tooLarge)
            {
                TryDelete(temp);
                return StatusCode(StatusCodes.Status413PayloadTooLarge,
                    new { error = "Архив слишком большой." });
            }

            if (total == 0)
            {
                TryDelete(temp);
                return BadRequest(new { error = "Пустой архив." });
            }

            // Атомарная замена: читатель видит либо старый, либо новый файл.
            System.IO.File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        Response.Headers.CacheControl = "no-store";
        var info = BuildAutoInfo(path);
        await DeviceSyncNotifier.NotifyAsync(_hub, _tcpSessions, userId, cancellationToken);
        return Ok(info);
    }

    [HttpDelete("sync")]
    public IActionResult DeleteSync()
    {
        var path = AutoBackupPath(out _);
        if (path is null) return Unauthorized();

        if (System.IO.File.Exists(path))
        {
            System.IO.File.Delete(path);
        }

        Response.Headers.CacheControl = "no-store";
        return NoContent();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (System.IO.File.Exists(path))
            {
                System.IO.File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Временный файл мог не создаться или уже удалён.
        }
    }
}
