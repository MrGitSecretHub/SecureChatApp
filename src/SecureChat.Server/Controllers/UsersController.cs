using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.SignalR;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;
using SecureChat.Server.Hubs;
using SecureChat.Server.Services;

namespace SecureChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/users")]
public sealed class UsersController : ControllerBase
{
    private static readonly Regex TagPattern =
        new("^[A-Za-z0-9_]{3,32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ChatRepository _repository;
    private readonly PresenceTracker _presence;
    private readonly IHubContext<ChatHub>? _hub;
    private readonly TcpSessionRegistry? _tcpSessions;
    private readonly IConfiguration _configuration;

    public UsersController(
        ChatRepository repository,
        PresenceTracker presence,
        IHubContext<ChatHub>? hub = null,
        TcpSessionRegistry? tcpSessions = null,
        IConfiguration? configuration = null)
    {
        _repository = repository;
        _presence = presence;
        _hub = hub;
        _tcpSessions = tcpSessions;
        _configuration = configuration ?? new ConfigurationBuilder().Build();
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        return user is null
            ? NotFound()
            : Ok(AuthController.ToProfile(user, _presence));
    }

    [HttpGet("me/push-topic")]
    public async Task<IActionResult> MyPushTopic(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId)) return Unauthorized();
        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return NotFound();
        }
        var publicUrl = (_configuration["Ntfy:PublicUrl"] ?? string.Empty).Trim().TrimEnd('/');
        return Ok(new PushTopicDto
        {
            Topic = user.PushTopic,
            Url = publicUrl,
            WsUrl = NtfySettings.BuildWsUrl(publicUrl, user.PushTopic)
        });
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var users = await _repository.ListUsersAsync(cancellationToken);
        return Ok(users.Select(u => AuthController.ToProfile(u, _presence)).ToList());
    }

    [HttpGet("{username}/avatars")]
    public async Task<IActionResult> AvatarHistory(
        string username,
        CancellationToken cancellationToken)
    {
        var user = await _repository.GetUserByUsernameAsync(username, cancellationToken);
        if (user is null) return NotFound();
        var history = await _repository.GetAvatarHistoryAsync(user.Id, cancellationToken);
        return Ok(history);
    }

    [HttpGet("{username}/avatar-history")]
    public async Task<IActionResult> AvatarHistoryWithDates(
        string username,
        CancellationToken cancellationToken)
    {
        var user = await _repository.GetUserByUsernameAsync(username, cancellationToken);
        if (user is null) return NotFound();
        var history = await _repository.GetAvatarHistoryEntriesAsync(user.Id, cancellationToken);
        return Ok(history);
    }

    [HttpDelete("me/avatar-history/{entryId}")]
    public async Task<IActionResult> DeleteAvatarHistoryEntry(
        string entryId,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(entryId) || entryId.Length > 128)
        {
            return BadRequest(new ApiError { Error = "Некорректный идентификатор записи." });
        }

        var deleted = await _repository.DeleteAvatarHistoryEntryAsync(
            userId,
            entryId,
            cancellationToken);
        return deleted
            ? NoContent()
            : NotFound(new ApiError
            {
                Error = "Запись не найдена или является текущим аватаром."
            });
    }

    [HttpGet("contacts")]
    public async Task<IActionResult> Contacts(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId)) return Unauthorized();
        var users = await _repository.GetContactsAsync(userId, cancellationToken);
        return Ok(users.Select(u => AuthController.ToProfile(u, _presence)).ToList());
    }

    [HttpGet("{username}")]
    public async Task<IActionResult> GetByUsername(
        string username,
        CancellationToken cancellationToken)
    {
        var user = await _repository.GetUserByUsernameAsync(username, cancellationToken);
        return user is null
            ? NotFound(new ApiError { Error = "Пользователь не найден." })
            : Ok(AuthController.ToProfile(user, _presence));
    }

    /// <summary>Обновляет публичный профиль текущего пользователя.</summary>
    [HttpPut("me/profile")]
    public async Task<IActionResult> UpdateProfile(
        UpdateProfileRequest request,
        CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized();
        }

        var user = await _repository.GetUserByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return NotFound(new ApiError { Error = "Пользователь не найден." });
        }

        var nickname = (request.Nickname ?? string.Empty).Trim();
        if (nickname.Length > 64)
        {
            return BadRequest(new ApiError { Error = "Имя не длиннее 64 символов." });
        }

        // Публичный тег (@username): можно менять; старые клиенты поле не
        // передают — тогда сохраняется текущий тег. Логин аккаунта не меняется.
        var currentTag = string.IsNullOrWhiteSpace(user.Tag) ? user.Username : user.Tag;
        var tag = currentTag;
        if (request.Tag is not null)
        {
            tag = request.Tag.Trim().TrimStart('@');
            if (!TagPattern.IsMatch(tag) || string.Equals(tag, "all", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new ApiError
                {
                    Error = "Тег: 3–32 символа, только латиница, цифры и «_»."
                });
            }

            if (!await _repository.IsUsernameOrTagAvailableAsync(tag, userId, cancellationToken))
            {
                return Conflict(new ApiError { Error = "Этот тег уже занят." });
            }
        }

        var bio = (request.Bio ?? string.Empty).Trim();
        if (bio.Length > 500)
        {
            return BadRequest(new ApiError { Error = "Описание не длиннее 500 символов." });
        }

        var avatar = request.AvatarBase64 ?? string.Empty;
        if (avatar.Length > 512 * 1024)
        {
            return BadRequest(new ApiError { Error = "Аватар слишком большой (максимум 512 КБ)." });
        }

        var status = request.StatusMessage ?? user.StatusMessage;
        if (status is not ("Онлайн" or "Неактивен" or "Занят"))
        {
            status = "Онлайн";
        }

        var cover = request.CoverBase64 ?? string.Empty;
        if (cover.Length > 1024 * 1024)
        {
            return BadRequest(new ApiError { Error = "Обложка слишком большая (максимум 1 МБ)." });
        }

        var statusText = (request.StatusText ?? string.Empty).Trim();
        if (statusText.Length > 100)
        {
            return BadRequest(new ApiError { Error = "Статус не длиннее 100 символов." });
        }

        var expires = request.StatusExpiresAtUnixMs ?? 0;
        if (expires < 0) expires = 0;

        await _repository.UpdateProfileAsync(
            userId,
            nickname,
            bio,
            avatar,
            status,
            cover,
            statusText,
            expires,
            tag,
            cancellationToken);

        var updated = await _repository.GetUserByIdAsync(userId, cancellationToken);
        if (updated is null)
        {
            return NotFound();
        }

        var previousAvatar = user.AvatarBase64 ?? string.Empty;
        var currentAvatar = updated.AvatarBase64 ?? string.Empty;
        var avatarChanged = !string.Equals(previousAvatar, currentAvatar, StringComparison.Ordinal);
        var profileChanged =
            avatarChanged ||
            !string.Equals(user.Nickname ?? string.Empty, updated.Nickname ?? string.Empty, StringComparison.Ordinal) ||
            !string.Equals(currentTag, updated.Tag ?? string.Empty, StringComparison.Ordinal) ||
            !string.Equals(user.Bio ?? string.Empty, updated.Bio ?? string.Empty, StringComparison.Ordinal) ||
            !string.Equals(user.StatusMessage ?? string.Empty, updated.StatusMessage ?? string.Empty, StringComparison.Ordinal) ||
            !string.Equals(user.CoverBase64 ?? string.Empty, updated.CoverBase64 ?? string.Empty, StringComparison.Ordinal) ||
            !string.Equals(user.StatusText ?? string.Empty, updated.StatusText ?? string.Empty, StringComparison.Ordinal) ||
            user.StatusExpiresAtUnixMs != updated.StatusExpiresAtUnixMs;

        if (profileChanged)
        {
            var broadcast = AuthController.ToProfile(updated, _presence);
            // Неизменившийся аватар не шлём повторно: тяжелый base64 не должен
            // уходить всем клиентам при правке только имени или описания.
            if (!avatarChanged)
            {
                broadcast.AvatarBase64 = null;
            }

            await BroadcastProfileUpdatedAsync(broadcast, cancellationToken);
        }

        return Ok(AuthController.ToProfile(updated, _presence));
    }

    /// <summary>Мгновенно рассылает публичный профиль всем онлайн-клиентам (SignalR и TCP).</summary>
    private async Task BroadcastProfileUpdatedAsync(UserProfileDto profile, CancellationToken cancellationToken)
    {
        if (_hub is not null)
        {
            try
            {
                await _hub.Clients.All.SendAsync("ProfileUpdated", profile, cancellationToken);
            }
            catch
            {
                // Ошибка рассылки не должна отменять сохранение профиля.
            }
        }

        if (_tcpSessions is not null)
        {
            try
            {
                await _tcpSessions.BroadcastAsync(new SecureChat.Server.Services.TcpFrame
                {
                    Type = "profileUpdated",
                    Payload = JsonSerializer.SerializeToElement(profile, TcpChatServer.FrameJsonOptions)
                }, cancellationToken);
            }
            catch
            {
                // Ошибка TCP-рассылки не критична: клиенты подтянут профиль позже.
            }
        }
    }
}
