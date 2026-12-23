using System.Security.Cryptography;
using System.Text.Json;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Services;

/// <summary>История, готовая к показу (расшифрованная на этом устройстве).</summary>
public sealed class StoryItem
{
    public string Id { get; set; } = string.Empty;
    public string OwnerUsername { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string ImageBase64 { get; set; } = string.Empty;
    public string? AvatarBase64 { get; set; }
    public long CreatedAtUnixMs { get; set; }
    public long ExpiresAtUnixMs { get; set; }
    public bool IsMine { get; set; }
    public int ViewCount { get; set; }
    public bool ViewedByMe { get; set; }
    public string BackgroundHex { get; set; } = "#3B6FE8";
    public string? TextHex { get; set; }
    public int FontSize { get; set; } = 18;
    public string? SpaceId { get; set; }
    public string SpaceName { get; set; } = string.Empty;
    public string LinkUrl { get; set; } = string.Empty;
    public string VideoBase64 { get; set; } = string.Empty;
    public string VideoContentType { get; set; } = string.Empty;
    public StorySticker? Sticker { get; set; }
}

/// <summary>Интерактивная наклейка истории: опрос, вопрос или слайдер.</summary>
public sealed record StorySticker(string Type, string Question, List<string> Options);

internal sealed class StoryContent
{
    public string Text { get; set; } = string.Empty;
    public string ImageBase64 { get; set; } = string.Empty;
    public string BackgroundHex { get; set; } = "#3B6FE8";
    public string? TextHex { get; set; }
    public int FontSize { get; set; } = 18;
    public string LinkUrl { get; set; } = string.Empty;
    public string VideoBase64 { get; set; } = string.Empty;
    public string VideoContentType { get; set; } = string.Empty;
    public StorySticker? Sticker { get; set; }
}

/// <summary>Публикация и загрузка историй с E2E-шифрованием для каждого получателя.</summary>
public sealed class StoryService
{
    private readonly ApiClient _api = AppServices.Get<ApiClient>();
    private readonly AppSession _session = AppServices.Get<AppSession>();
    private readonly LocalStore _store = AppServices.Get<LocalStore>();
    private readonly StoryHighlightStore _highlights = AppServices.Get<StoryHighlightStore>();

    public async Task MarkViewedAsync(string storyId)
    {
        if (string.IsNullOrWhiteSpace(storyId) || _session.Token is null) return;
        try
        {
            await _api.MarkStoryViewedAsync(_session.ServerUrl, _session.Token, storyId);
        }
        catch { }
    }

    private const string ReplyPrefix = "securechat:story-reply:";
    private const string ReactionPrefix = "securechat:story-react:";
    private const string PollPrefix = "securechat:story-poll:";
    private const string AnswerPrefix = "securechat:story-answer:";
    private const string SliderPrefix = "securechat:story-slider:";

    public sealed record StoryStats(
        Dictionary<int, int> PollVotes,
        List<string> Answers,
        List<int> Sliders);

    public sealed record StoryReaction(string Emoji, string Author);
    public sealed record StoryReply(string Author, string Text, long SentAtUnixMs);

    /// <summary>Отправить реакцию владельцу истории зашифрованным сообщением.</summary>
    public async Task SendReactionAsync(string storyId, string ownerUsername, string emoji)
    {
        var chat = AppServices.Get<ChatManager>();
        await chat.RefreshContactProfileAsync(ownerUsername);
        await chat.SendMessageAsync(
            ownerUsername,
            ReactionPrefix + storyId + ":" + emoji);
    }

    public async Task SendReplyAsync(string storyId, string ownerUsername, string text)
    {
        var chat = AppServices.Get<ChatManager>();
        await chat.RefreshContactProfileAsync(ownerUsername);
        await chat.SendMessageAsync(
            ownerUsername,
            ReplyPrefix + storyId + ":" + text.Trim());
    }

    /// <summary>Собрать ответы и реакции по истории из локальной переписки.</summary>
    public async Task<(IReadOnlyList<StoryReaction> Reactions, IReadOnlyList<StoryReply> Replies)>
        GetInteractionsAsync(string storyId)
    {
        var messages = await _store.FindMessagesWithPrefixAsync(ReplyPrefix)
            .ConfigureAwait(false);
        var reactions = await _store.FindMessagesWithPrefixAsync(ReactionPrefix)
            .ConfigureAwait(false);

        var replies = new List<StoryReply>();
        foreach (var message in messages)
        {
            var payload = message.Text![ReplyPrefix.Length..];
            var separator = payload.IndexOf(':');
            if (separator <= 0) continue;
            if (!string.Equals(payload[..separator], storyId, StringComparison.Ordinal)) continue;
            var author = message.IsMine
                ? (_session.User?.Username ?? "Вы")
                : (!string.IsNullOrWhiteSpace(message.SenderUsername)
                    ? message.SenderUsername
                    : "Участник");
            replies.Add(new StoryReply(author, payload[(separator + 1)..], message.SentAtUnixMs));
        }

        var found = new List<StoryReaction>();
        foreach (var message in reactions)
        {
            var payload = message.Text![ReactionPrefix.Length..];
            var separator = payload.IndexOf(':');
            if (separator <= 0) continue;
            if (!string.Equals(payload[..separator], storyId, StringComparison.Ordinal)) continue;
            var author = message.IsMine
                ? (_session.User?.Username ?? "Вы")
                : (!string.IsNullOrWhiteSpace(message.SenderUsername)
                    ? message.SenderUsername
                    : "Участник");
            found.Add(new StoryReaction(payload[(separator + 1)..], author));
        }

        return (found, replies.OrderBy(item => item.SentAtUnixMs).ToList());
    }

    /// <summary>Отправить ответ на наклейку истории владельцу.</summary>
    public async Task SendStickerResponseAsync(
        string storyId,
        string ownerUsername,
        string kind,
        string value)
    {
        var prefix = kind switch
        {
            "poll" => PollPrefix,
            "answer" => AnswerPrefix,
            _ => SliderPrefix
        };
        var chat = AppServices.Get<ChatManager>();
        await chat.RefreshContactProfileAsync(ownerUsername);
        await chat.SendMessageAsync(ownerUsername, prefix + storyId + ":" + value);
    }

    /// <summary>Собрать ответы на опрос/вопрос/слайдер из локальной переписки.</summary>
    public async Task<StoryStats> GetStickerResponsesAsync(string storyId)
    {
        var polls = await _store.FindMessagesWithPrefixAsync(PollPrefix).ConfigureAwait(false);
        var answers = await _store.FindMessagesWithPrefixAsync(AnswerPrefix).ConfigureAwait(false);
        var sliders = await _store.FindMessagesWithPrefixAsync(SliderPrefix).ConfigureAwait(false);

        var votes = new Dictionary<int, int>();
        foreach (var message in polls)
        {
            if (TryParseResponse(message.Text, PollPrefix, storyId, out var value) &&
                int.TryParse(value, out var index))
            {
                votes[index] = votes.GetValueOrDefault(index) + 1;
            }
        }

        var texts = new List<string>();
        foreach (var message in answers)
        {
            if (TryParseResponse(message.Text, AnswerPrefix, storyId, out var value) &&
                !string.IsNullOrWhiteSpace(value))
            {
                texts.Add(value);
            }
        }

        var values = new List<int>();
        foreach (var message in sliders)
        {
            if (TryParseResponse(message.Text, SliderPrefix, storyId, out var value) &&
                int.TryParse(value, out var number))
            {
                values.Add(number);
            }
        }

        return new StoryStats(votes, texts, values);
    }

    private static bool TryParseResponse(string? text, string prefix, string storyId, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(text) || !text.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var payload = text[prefix.Length..];
        var separator = payload.IndexOf(':');
        if (separator <= 0 || !string.Equals(payload[..separator], storyId, StringComparison.Ordinal))
            return false;
        value = payload[(separator + 1)..];
        return true;
    }

    public async Task<IReadOnlyList<string>> GetViewersAsync(string storyId)
    {
        if (string.IsNullOrWhiteSpace(storyId) || _session.Token is null) return Array.Empty<string>();
        try
        {
            return await _api.GetStoryViewersAsync(_session.ServerUrl, _session.Token, storyId);
        }
        catch { return Array.Empty<string>(); }
    }

    public async Task DeleteAsync(string storyId)
    {
        if (string.IsNullOrWhiteSpace(storyId) || _session.Token is null) return;
        try
        {
            await _api.DeleteStoryAsync(_session.ServerUrl, _session.Token, storyId);
            await _store.RemoveStoryAsync(storyId);
        }
        catch { }
    }

    /// <summary>Сохранить историю в избранное своего профиля.</summary>
    public Task SaveHighlightAsync(StoryItem story) =>
        _highlights.AddAsync(new StoryHighlight
        {
            Id = story.Id,
            Text = story.Text,
            ImageBase64 = story.ImageBase64,
            VideoBase64 = story.VideoBase64,
            VideoContentType = story.VideoContentType,
            BackgroundHex = story.BackgroundHex,
            TextHex = story.TextHex,
            FontSize = story.FontSize,
            LinkUrl = story.LinkUrl,
            Sticker = story.Sticker
        });

    public async Task<IReadOnlyList<StoryItem>> GetHighlightsAsync()
    {
        var items = await _highlights.LoadAsync();
        return items.Select(item => new StoryItem
        {
            Id = item.Id,
            OwnerUsername = _session.Username,
            Text = item.Text,
            ImageBase64 = item.ImageBase64,
            VideoBase64 = item.VideoBase64,
            VideoContentType = item.VideoContentType,
            AvatarBase64 = _session.AvatarBase64,
            CreatedAtUnixMs = item.SavedAtUnixMs,
            ExpiresAtUnixMs = long.MaxValue,
            IsMine = true,
            ViewedByMe = true,
            BackgroundHex = item.BackgroundHex,
            TextHex = item.TextHex,
            FontSize = item.FontSize,
            LinkUrl = item.LinkUrl,
            Sticker = item.Sticker
        }).ToList();
    }

    public Task RemoveHighlightAsync(string id) => _highlights.RemoveAsync(id);

    public async Task PublishAsync(
        string text,
        string imageBase64,
        bool contactsOnly,
        int lifetimeHours = 24,
        string backgroundHex = "#3B6FE8",
        string? textHex = null,
        int fontSize = 18,
        string? spaceId = null,
        string linkUrl = "",
        StorySticker? sticker = null,
        IReadOnlyCollection<string>? excludedUsernames = null,
        string videoBase64 = "",
        string videoContentType = "")
    {
        var user = _session.User ?? throw new InvalidOperationException("Нет активного аккаунта.");
        var identity = _session.Identity ?? throw new InvalidOperationException("Нет ключей устройства.");
        var created = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Сервер ограничивает суммарный размер зашифрованных конвертов 32 МБ.
        // Одно фото на каждого получателя быстро превысит лимит, поэтому
        // уменьшаем изображение до 1080 px перед шифрованием.
        if (!string.IsNullOrWhiteSpace(imageBase64))
        {
            try
            {
                var raw = Convert.FromBase64String(imageBase64);
                var small = MediaCompression.MakeThumbnail(raw, "image/jpeg", 1080);
                imageBase64 = Convert.ToBase64String(small);
            }
            catch { }
        }

        var users = await _api.ListUsersAsync(_session.ServerUrl, _session.Token!);
        // Including self lets the author see their own story on any device.
        var recipients = users.ToList();
        if (!string.IsNullOrWhiteSpace(spaceId))
        {
            var members = await AppServices.Get<SpaceService>().GetMembersAsync(spaceId);
            var ids = members.Select(m => m.UserId).ToHashSet(StringComparer.Ordinal);
            ids.Add(user.Id);
            recipients = recipients.Where(u => ids.Contains(u.Id)).ToList();
            contactsOnly = false;
        }
        else if (contactsOnly)
        {
            var names = (await _api.GetContactsAsync(_session.ServerUrl, _session.Token!))
                .Select(u => u.Username).ToHashSet(StringComparer.OrdinalIgnoreCase);
            recipients = recipients.Where(u =>
                names.Contains(u.Username) ||
                string.Equals(u.Id, user.Id, StringComparison.Ordinal)).ToList();
        }
        if (excludedUsernames is { Count: > 0 })
        {
            var excluded = excludedUsernames
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item.Trim().TrimStart('@'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            recipients = recipients
                .Where(item => !excluded.Contains(item.Username) &&
                               (string.IsNullOrWhiteSpace(item.Tag) || !excluded.Contains(item.Tag!)))
                .ToList();
        }

        // Видео внутри E2E-конверта во много раз больше текста: сервер
        // ограничивает суммарный размер конвертов 32 МБ.
        if (!string.IsNullOrWhiteSpace(videoBase64) && recipients.Count > 6)
        {
            recipients = recipients.Take(6).ToList();
        }

        if (recipients.Count == 0)
            throw new InvalidOperationException("Нет получателей для истории.");

        var content = new StoryContent
        {
            Text = text.Trim(),
            ImageBase64 = imageBase64,
            BackgroundHex = string.IsNullOrWhiteSpace(backgroundHex) ? "#3B6FE8" : backgroundHex,
            TextHex = textHex,
            FontSize = Math.Clamp(fontSize, 12, 36),
            LinkUrl = linkUrl?.Trim() ?? string.Empty,
            VideoBase64 = videoBase64 ?? string.Empty,
            VideoContentType = videoContentType ?? string.Empty,
            Sticker = sticker
        };
        var request = new StoryPublishRequest
        {
            Visibility = !string.IsNullOrWhiteSpace(spaceId) ? "space:" + spaceId : (contactsOnly ? "contacts" : "all"),
            SpaceId = spaceId,
            CreatedAtUnixMs = created,
            LifetimeHours = Math.Clamp(lifetimeHours, 1, 24)
        };

        using var signingKey = identity.CreateSigningKey();
        foreach (var recipient in recipients.Take(500))
        {
            var payload = new MessagePayload
            {
                Kind = "text",
                Text = JsonSerializer.Serialize(content)
            };
            var envelope = MessageCrypto.EncryptPayload(
                Guid.NewGuid().ToString("N"),
                user.Id,
                user.Username,
                recipient.Id,
                recipient.Username,
                created,
                payload,
                recipient.EncryptionPublicKey,
                signingKey);
            request.Envelopes.Add(new StoryEnvelopeDto
            {
                RecipientUserId = recipient.Id,
                EnvelopeJson = JsonSerializer.Serialize(envelope)
            });
        }

        await _api.PublishStoryAsync(_session.ServerUrl, _session.Token!, request);
        await _store.AddStoryAsync(
            content.Text,
            content.ImageBase64,
            _session.User?.Username ?? string.Empty,
            created,
            lifetimeHours);
    }

    public async Task<IReadOnlyList<StoryItem>> GetAsync()
    {
        var identity = _session.Identity;
        if (identity is null || _session.Token is null) return Array.Empty<StoryItem>();

        var result = new List<StoryItem>();
        try
        {
            var dtos = await _api.GetStoriesAsync(_session.ServerUrl, _session.Token);
            foreach (var dto in dtos)
            {
                // Одна битая история не должна обрывать всю ленту.
                try
                {
                var envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(dto.EnvelopeJson);
                if (envelope is null) continue;
                var profile = await _api.GetUserAsync(_session.ServerUrl, _session.Token, dto.OwnerUsername);
                var payload = MessageCrypto.DecryptPayload(
                    envelope, identity.EncryptionPrivateKey, profile.SigningPublicKey);
                var content = JsonSerializer.Deserialize<StoryContent>(payload.Text);
                if (content is null) continue;

                var mine = string.Equals(dto.OwnerId, _session.User?.Id, StringComparison.Ordinal);
                string spaceName = string.Empty;
                if (!string.IsNullOrWhiteSpace(dto.SpaceId))
                {
                    try
                    {
                        var spaces = await AppServices.Get<SpaceService>().ListAsync();
                        spaceName = spaces.FirstOrDefault(x => x.Id == dto.SpaceId)?.Name ?? string.Empty;
                    }
                    catch { }
                }
                result.Add(new StoryItem
                {
                    Id = dto.Id,
                    OwnerUsername = mine ? (_session.User?.Username ?? dto.OwnerUsername) : dto.OwnerUsername,
                    Text = content.Text,
                    ImageBase64 = content.ImageBase64,
                    AvatarBase64 = mine ? _session.AvatarBase64 : profile.AvatarBase64,
                    CreatedAtUnixMs = dto.CreatedAtUnixMs,
                    ExpiresAtUnixMs = dto.ExpiresAtUnixMs,
                    IsMine = mine,
                    ViewCount = dto.ViewCount,
                    ViewedByMe = dto.ViewedByMe,
                    BackgroundHex = content.BackgroundHex,
                    TextHex = content.TextHex,
                    FontSize = content.FontSize,
                    SpaceId = dto.SpaceId,
                    SpaceName = spaceName,
                    LinkUrl = content.LinkUrl ?? string.Empty,
                    VideoBase64 = content.VideoBase64 ?? string.Empty,
                    VideoContentType = content.VideoContentType ?? string.Empty,
                    Sticker = content.Sticker
                });
                }
                catch { }
            }
            return result.OrderByDescending(s => s.CreatedAtUnixMs).ToList();
        }
        catch
        {
            // offline: локальная копия своих историй
            foreach (var own in await _store.GetActiveStoriesAsync())
            {
                result.Add(new StoryItem
                {
                    Id = own.Id,
                    OwnerUsername = own.OwnerUsername,
                    Text = own.Text,
                    ImageBase64 = own.ImageBase64,
                    AvatarBase64 = _session.AvatarBase64,
                    CreatedAtUnixMs = own.CreatedAtUnixMs,
                    ExpiresAtUnixMs = own.ExpiresAtUnixMs,
                    IsMine = true
                });
            }
            return result;
        }
    }
}
