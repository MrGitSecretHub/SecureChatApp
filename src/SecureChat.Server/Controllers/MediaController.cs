using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;

using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

/// <summary>
/// Приём и выдача зашифрованных вложений. Сервер хранит только шифротекст:
/// ключ и имя файла передаются внутри E2E-конверта или содержимого сообщения.
/// Вложение пространства доступно участникам этого пространства.
/// </summary>
[ApiController]
[Authorize]
[Route("api/media")]
public sealed class MediaController : ControllerBase
{
    private const int MaxRequestBytes = MediaLimits.MaxBytes + 64 * 1024;
    private const int UploadChunkBytes = 1024 * 1024;
    private const string SpacePrefix = "space:";

    private readonly ChatRepository _repository;
    private readonly SpaceRepository _spaces;
    private readonly ILogger<MediaController> _logger;

    public MediaController(
        ChatRepository repository,
        SpaceRepository spaces,
        ILogger<MediaController> logger)
    {
        _repository = repository;
        _spaces = spaces;
        _logger = logger;
    }

    [HttpPost("{mediaId}")]
    [RequestSizeLimit(MaxRequestBytes)]
    public async Task<IActionResult> Upload(
        string mediaId,
        [FromQuery] string? recipientId,
        [FromQuery] string? spaceId,
        CancellationToken cancellationToken)
    {
        var senderId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(senderId))
        {
            return Unauthorized();
        }

        if (!TryCanonicalMediaId(mediaId, out mediaId))
        {
            return BadRequest(new ApiError { Error = "Некорректный идентификатор вложения." });
        }

        string storedRecipient;
        if (!string.IsNullOrWhiteSpace(spaceId))
        {
            var members = await _spaces.GetMemberIdsAsync(spaceId, cancellationToken);
            if (!members.Contains(senderId))
            {
                return NotFound(new ApiError { Error = "Пространство не найдено." });
            }

            storedRecipient = SpacePrefix + spaceId;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(recipientId) ||
                string.Equals(recipientId, senderId, StringComparison.Ordinal))
            {
                return BadRequest(new ApiError { Error = "Некорректный получатель вложения." });
            }

            var recipient = await _repository.GetUserByIdAsync(recipientId, cancellationToken);
            if (recipient is null)
            {
                return NotFound(new ApiError { Error = "Получатель не найден." });
            }

            storedRecipient = recipientId;
        }

        if (Request.ContentLength is > MaxRequestBytes)
        {
            return StatusCode(
                StatusCodes.Status413PayloadTooLarge,
                new ApiError { Error = "Вложение слишком большое." });
        }

        var finalPath = _repository.GetMediaPath(mediaId);
        var tempPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            // Потоковая запись: 150 МБ не буферизуются в памяти.
            var size = await WriteLimitedAsync(
                Request.Body,
                tempPath,
                MediaLimits.MaxBytes,
                cancellationToken);
            if (size <= 0)
            {
                return StatusCode(
                    StatusCodes.Status413PayloadTooLarge,
                    new ApiError { Error = "Вложение слишком большое или пустое." });
            }

            var media = new MediaRecord
            {
                Id = mediaId,
                SenderId = senderId,
                RecipientId = storedRecipient,
                Size = size,
                CreatedAt = DateTimeOffset.UtcNow
            };

            // Сначала файл, потом строка БД: иначе сбой Move оставляет
            // запись без файла и вечный 404 при скачивании.
            System.IO.File.Move(tempPath, finalPath);
            if (!await _repository.CreateMediaAsync(media, cancellationToken))
            {
                try { System.IO.File.Delete(finalPath); } catch { }
                return Conflict(new ApiError
                {
                    Error = "Вложение с таким идентификатором уже существует."
                });
            }

            _logger.LogInformation(
                "Вложение {MediaId} сохранено: {Size} байт, получатель {Recipient}",
                ServerLog.Safe(mediaId),
                size,
                ServerLog.Safe(storedRecipient));

            return Ok(new { id = mediaId, size });
        }
        finally
        {
            if (System.IO.File.Exists(tempPath))
            {
                System.IO.File.Delete(tempPath);
            }
        }
    }

    /// <summary>Инициализирует докачиваемую загрузку. Повторный вызов идемпотентен.</summary>
    [HttpPost("{mediaId}/upload-init")]
    public async Task<IActionResult> InitUpload(
        string mediaId,
        [FromBody] MediaUploadInitRequest request,
        CancellationToken cancellationToken)
    {
        var senderId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(senderId)) return Unauthorized();
        if (!TryCanonicalMediaId(mediaId, out mediaId))
        {
            return BadRequest(new ApiError { Error = "Некорректный идентификатор вложения." });
        }
        if (request is null ||
            request.Size <= 0 || request.Size > MediaLimits.MaxBytes ||
            request.TotalChunks <= 0 || request.TotalChunks > 16_384 ||
            string.IsNullOrWhiteSpace(request.Hash))
        {
            return BadRequest(new ApiError { Error = "Некорректные параметры загрузки." });
        }

        var recipientError = await ResolveRecipientAsync(
            request.RecipientId, request.SpaceId, senderId, cancellationToken);
        if (recipientError is not null) return recipientError;

        CleanupExpiredUploads();

        var dir = UploadDirectory(mediaId);
        Directory.CreateDirectory(dir);
        var metaPath = Path.Combine(dir, "upload.json");

        MediaUploadMeta? meta = null;
        if (System.IO.File.Exists(metaPath))
        {
            try
            {
                meta = JsonSerializer.Deserialize<MediaUploadMeta>(
                    await System.IO.File.ReadAllTextAsync(metaPath, cancellationToken));
            }
            catch { }
        }

        if (meta is null || !string.Equals(meta.SenderId, senderId, StringComparison.Ordinal))
        {
            meta = new MediaUploadMeta
            {
                MediaId = mediaId,
                SenderId = senderId,
                RecipientId = request.RecipientId ?? string.Empty,
                SpaceId = request.SpaceId,
                Size = request.Size,
                TotalChunks = request.TotalChunks,
                Hash = request.Hash,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(24).ToString("O")
            };
            await System.IO.File.WriteAllTextAsync(
                metaPath, JsonSerializer.Serialize(meta), cancellationToken);
        }

        var received = Enumerable.Range(0, meta.TotalChunks)
            .Where(i => System.IO.File.Exists(Path.Combine(dir, i + ".part")))
            .ToArray();
        return Ok(new { uploadId = mediaId, chunkSize = UploadChunkBytes, received });
    }

    /// <summary>Загружает один чанк шифротекста.</summary>
    [HttpPut("{mediaId}/chunks/{index:int}")]
    [RequestSizeLimit(UploadChunkBytes + 64 * 1024)]
    public async Task<IActionResult> UploadChunk(
        string mediaId,
        int index,
        CancellationToken cancellationToken)
    {
        if (!TryCanonicalMediaId(mediaId, out mediaId)) return NotFound();
        if (!TryCanonicalMediaId(mediaId, out mediaId)) return NotFound();
        var meta = await LoadUploadMetaAsync(mediaId, cancellationToken);
        if (meta is null) return NotFound();
        var senderId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.Equals(meta.SenderId, senderId, StringComparison.Ordinal)) return Unauthorized();
        if (index < 0 || index >= meta.TotalChunks) return BadRequest();

        var dir = UploadDirectory(mediaId);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, index + ".part");
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var size = await WriteLimitedAsync(
                Request.Body, tempPath, UploadChunkBytes, cancellationToken);
            if (size <= 0)
            {
                return StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            try
            {
                // Повтор чанка идемпотентен: последняя успешная запись побеждает.
                System.IO.File.Move(tempPath, path, overwrite: true);
            }
            catch (DirectoryNotFoundException)
            {
                return StatusCode(StatusCodes.Status409Conflict,
                    new ApiError { Error = "Загрузка уже завершена." });
            }

            return Ok(new { index, size });
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    /// <summary>Какие чанки уже received — клиент пропускает их при повторе.</summary>
    [HttpGet("{mediaId}/upload-status")]
    public async Task<IActionResult> UploadStatus(
        string mediaId,
        CancellationToken cancellationToken)
    {
        if (!TryCanonicalMediaId(mediaId, out mediaId)) return NotFound();
        var meta = await LoadUploadMetaAsync(mediaId, cancellationToken);
        if (meta is null) return NotFound();
        var senderId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.Equals(meta.SenderId, senderId, StringComparison.Ordinal)) return Unauthorized();

        var dir = UploadDirectory(mediaId);
        var received = Enumerable.Range(0, meta.TotalChunks)
            .Where(i => System.IO.File.Exists(Path.Combine(dir, i + ".part")))
            .ToArray();
        return Ok(new
        {
            received,
            complete = System.IO.File.Exists(_repository.GetMediaPath(mediaId))
        });
    }

    /// <summary>Склеивает чанки, проверяет хэш и создаёт запись Media.</summary>
    [HttpPost("{mediaId}/upload-complete")]
    public async Task<IActionResult> CompleteUpload(
        string mediaId,
        CancellationToken cancellationToken)
    {
        if (!TryCanonicalMediaId(mediaId, out mediaId)) return NotFound();
        var meta = await LoadUploadMetaAsync(mediaId, cancellationToken);
        if (meta is null) return NotFound();
        var senderId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.Equals(meta.SenderId, senderId, StringComparison.Ordinal)) return Unauthorized();

        var dir = UploadDirectory(mediaId);
        for (var i = 0; i < meta.TotalChunks; i++)
        {
            if (!System.IO.File.Exists(Path.Combine(dir, i + ".part")))
            {
                return StatusCode(StatusCodes.Status409Conflict,
                    new ApiError { Error = "Не все чанки загружены." });
            }
        }

        var finalPath = _repository.GetMediaPath(mediaId);
        var tempPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, useAsync: true))
            {
                for (var i = 0; i < meta.TotalChunks; i++)
                {
                    var part = Path.Combine(dir, i + ".part");
                    await using var input = new FileStream(
                        part, FileMode.Open, FileAccess.Read, FileShare.Read,
                        81920, useAsync: true);
                    await input.CopyToAsync(output, cancellationToken);
                }
            }

            var info = new FileInfo(tempPath);
            if (info.Length != meta.Size)
            {
                return StatusCode(StatusCodes.Status409Conflict,
                    new ApiError { Error = "Неверный размер вложения." });
            }

            string hash;
            await using (var hashInput = System.IO.File.OpenRead(tempPath))
            {
                hash = Convert.ToHexString(
                    await SHA256.HashDataAsync(hashInput, cancellationToken));
            }
            if (!string.Equals(hash, meta.Hash, StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(StatusCodes.Status409Conflict,
                    new ApiError { Error = "Контрольная сумма не совпала." });
            }

            var recipientError = await ResolveRecipientAsync(
                meta.RecipientId, meta.SpaceId, senderId, cancellationToken);
            if (recipientError is not null) return recipientError;

            var storedRecipient = !string.IsNullOrWhiteSpace(meta.SpaceId)
                ? SpacePrefix + meta.SpaceId
                : meta.RecipientId;
            var media = new MediaRecord
            {
                Id = mediaId,
                SenderId = senderId,
                RecipientId = storedRecipient,
                Size = meta.Size,
                CreatedAt = DateTimeOffset.UtcNow
            };

            System.IO.File.Move(tempPath, finalPath, overwrite: true);
            if (!await _repository.CreateMediaAsync(media, cancellationToken))
            {
                // Уже загружено — это нормальный повтор после потери ответа.
                try { System.IO.File.Delete(finalPath); } catch { }
            }

            _logger.LogInformation("Докачиваемое вложение {MediaId} сохранено: {Size}", ServerLog.Safe(mediaId), meta.Size);
            return Ok(new { id = mediaId, size = meta.Size });
        }
        finally
        {
            if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath);
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [HttpGet("{mediaId}")]
    public async Task<IActionResult> Download(
        string mediaId,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("Скачивание вложения {MediaId}: запрос без авторизации", ServerLog.Safe(mediaId));
            return Unauthorized();
        }

        if (!TryCanonicalMediaId(mediaId, out mediaId))
        {
            _logger.LogWarning("Скачивание вложения {MediaId}: некорректный идентификатор", ServerLog.Safe(mediaId));
            return NotFound();
        }

        var media = await _repository.GetMediaAsync(mediaId, cancellationToken);
        if (media is null || !await CanReadAsync(media, userId, cancellationToken))
        {
            // Не раскрываем существование чужого вложения.
            _logger.LogWarning("Скачивание вложения {MediaId}: нет доступа у {UserId}", ServerLog.Safe(mediaId), ServerLog.Safe(userId));
            return NotFound();
        }

        var path = _repository.GetMediaPath(mediaId);
        if (!System.IO.File.Exists(path))
        {
            _logger.LogWarning("Скачивание вложения {MediaId}: файл отсутствует", ServerLog.Safe(mediaId));
            return NotFound();
        }

        _logger.LogInformation(
            "Скачивание вложения {MediaId} пользователем {UserId}, размер {Size} байт",
            ServerLog.Safe(mediaId),
            ServerLog.Safe(userId),
            media.Size);
        Response.Headers.CacheControl = "no-store";
        return PhysicalFile(path, "application/octet-stream", enableRangeProcessing: true);
    }

    /// <summary>
    /// Удаляет вложение. Используется для «смотреть один раз» и удаления сообщений:
    /// без этого получатель мог бы скачать файл по старому ID после просмотра.
    /// </summary>
    [HttpDelete("{mediaId}")]
    public async Task<IActionResult> Delete(
        string mediaId,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (!TryCanonicalMediaId(mediaId, out mediaId))
        {
            return NotFound();
        }

        var media = await _repository.GetMediaAsync(mediaId, cancellationToken);
        if (media is null || !await CanReadAsync(media, userId, cancellationToken))
        {
            return NotFound();
        }

        if (!await _repository.DeleteMediaAsync(mediaId, cancellationToken))
        {
            return NotFound();
        }

        try
        {
            System.IO.File.Delete(_repository.GetMediaPath(mediaId));
        }
        catch { }

        return NoContent();
    }

    private static bool TryCanonicalMediaId(string? raw, out string canonical)
    {
        if (Guid.TryParse(raw, out var guid))
        {
            canonical = guid.ToString("N");
            return true;
        }
        canonical = string.Empty;
        return false;
    }

    private string UploadDirectory(string mediaId)
    {
        if (!TryCanonicalMediaId(mediaId, out var canonical))
        {
            throw new ArgumentException("Некорректный идентификатор вложения.", nameof(mediaId));
        }
        return Path.Combine(_repository.MediaRoot, ".uploads", canonical);
    }

    /// <summary>Удаляет брошенные и просроченные директории докачки.</summary>
    private void CleanupExpiredUploads()
    {
        var root = Path.Combine(_repository.MediaRoot, ".uploads");
        if (!Directory.Exists(root)) return;

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                var metaPath = Path.Combine(dir, "upload.json");
                if (!System.IO.File.Exists(metaPath))
                {
                    Directory.Delete(dir, recursive: true);
                    continue;
                }

                var meta = JsonSerializer.Deserialize<MediaUploadMeta>(
                    System.IO.File.ReadAllText(metaPath));
                if (meta is null ||
                    !DateTimeOffset.TryParse(meta.ExpiresAt, out var expires) ||
                    expires < DateTimeOffset.UtcNow)
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Битая или чужая директория не мешает новой загрузке.
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        }
        catch
        {
            // Временный файл удалит следующая очистка.
        }
    }

    private async Task<MediaUploadMeta?> LoadUploadMetaAsync(
        string mediaId, CancellationToken cancellationToken)
    {
        var path = Path.Combine(UploadDirectory(mediaId), "upload.json");
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            var meta = JsonSerializer.Deserialize<MediaUploadMeta>(
                await System.IO.File.ReadAllTextAsync(path, cancellationToken));
            if (meta is null ||
                !string.Equals(meta.MediaId, mediaId, StringComparison.Ordinal) ||
                DateTimeOffset.Parse(meta.ExpiresAt) < DateTimeOffset.UtcNow)
            {
                return null;
            }
            return meta;
        }
        catch
        {
            return null;
        }
    }

    private async Task<IActionResult?> ResolveRecipientAsync(
        string? recipientId,
        string? spaceId,
        string senderId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(spaceId))
        {
            var members = await _spaces.GetMemberIdsAsync(spaceId, cancellationToken);
            return members.Contains(senderId)
                ? null
                : NotFound(new ApiError { Error = "Пространство не найдено." });
        }

        if (string.IsNullOrWhiteSpace(recipientId) ||
            string.Equals(recipientId, senderId, StringComparison.Ordinal))
        {
            return BadRequest(new ApiError { Error = "Некорректный получатель вложения." });
        }

        return await _repository.GetUserByIdAsync(recipientId, cancellationToken) is null
            ? NotFound(new ApiError { Error = "Получатель не найден." })
            : null;
    }

    private async Task<bool> CanReadAsync(MediaRecord media, string userId, CancellationToken cancellationToken)
    {
        if (media.RecipientId.StartsWith(SpacePrefix, StringComparison.Ordinal))
        {
            var spaceId = media.RecipientId[SpacePrefix.Length..];
            var members = await _spaces.GetMemberIdsAsync(spaceId, cancellationToken);
            return members.Contains(userId);
        }

        return string.Equals(media.SenderId, userId, StringComparison.Ordinal) ||
               string.Equals(media.RecipientId, userId, StringComparison.Ordinal);
    }

    /// <summary>
    /// Читает тело запроса кусками прямо в файл. Возвращает -1 при
    /// превышении лимита, 0 для пустого тела.
    /// </summary>
    private static async Task<long> WriteLimitedAsync(
        Stream body,
        string path,
        long limit,
        CancellationToken cancellationToken)
    {
        var total = 0L;
        var chunk = new byte[81920];
        await using var output = new FileStream(
            path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);

        while (true)
        {
            var read = await body.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > limit)
            {
                return -1;
            }

            await output.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        await output.FlushAsync(cancellationToken);
        return total;
    }
}

public sealed class MediaUploadInitRequest
{
    public long Size { get; set; }
    public int TotalChunks { get; set; }
    public required string Hash { get; set; }
    public string? RecipientId { get; set; }
    public string? SpaceId { get; set; }
}

public sealed class MediaUploadMeta
{
    public required string MediaId { get; set; }
    public required string SenderId { get; set; }
    public string RecipientId { get; set; } = string.Empty;
    public string? SpaceId { get; set; }
    public long Size { get; set; }
    public int TotalChunks { get; set; }
    public required string Hash { get; set; }
    public required string ExpiresAt { get; set; }
}
