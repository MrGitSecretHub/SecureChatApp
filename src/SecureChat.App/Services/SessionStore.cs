using System.Security.Cryptography;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;

namespace SecureChat.App.Services;

public sealed class SavedSession
{
    public required string Token { get; set; }
    public required string ServerUrl { get; set; }
    public required string Username { get; set; }

    /// <summary>Идентификатор аккаунта (для восстановления профиля без сервера).</summary>
    public string? UserId { get; set; }

    /// <summary>Идентификатор серверной сессии текущего устройства.</summary>
    public string? SessionId { get; set; }

    /// <summary>Последний обработанный номер события журнала синхронизации устройств.</summary>
    public long SyncCursor { get; set; }
}

/// <summary>Долговременное хранение сессии и ключей идентичности.</summary>
public sealed class SessionStore
{
    private const string SessionKey = "session";
    private const string IdentityPrefix = "identity:";
    private const string ProfilePrefix = "profile:";

    private readonly SecretStore _secrets;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SessionStore(SecretStore secrets) => _secrets = secrets;

    private async Task<SavedSession?> LoadCoreAsync()
    {
        var json = await _secrets.GetAsync(SessionKey);
        return string.IsNullOrWhiteSpace(json)
            ? null
            : ChatJson.Deserialize<SavedSession>(json);
    }

    private Task SaveCoreAsync(SavedSession session) =>
        _secrets.SetAsync(SessionKey, ChatJson.Serialize(session));

    public async Task<SavedSession?> LoadSessionAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return await LoadCoreAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveSessionAsync(SavedSession session)
    {
        await _gate.WaitAsync();
        try
        {
            await SaveCoreAsync(session);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Сохраняет новый токен (и id сессии после смены пароля/отзыва других сессий).</summary>
    public async Task UpdateSessionTokenAsync(string token, string? sessionId = null)
    {
        await _gate.WaitAsync();
        try
        {
            var session = await LoadCoreAsync();
            if (session is null) return;
            session.Token = token;
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                session.SessionId = sessionId;
            }
            await SaveCoreAsync(session);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Сохраняет курсор журнала синхронизации, не теряя остальные поля сессии.</summary>
    public async Task UpdateSyncCursorAsync(long cursor)
    {
        if (cursor < 0) cursor = 0;
        await _gate.WaitAsync();
        try
        {
            var session = await LoadCoreAsync();
            if (session is null || session.SyncCursor == cursor) return;
            session.SyncCursor = cursor;
            await SaveCoreAsync(session);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Сохраняет профиль для входа в офлайн-режиме без сервера.</summary>
    public Task SaveProfileAsync(UserProfileDto profile) =>
        _secrets.SetAsync(
            ProfilePrefix + profile.Username.ToLowerInvariant(),
            ChatJson.Serialize(profile));

    public async Task<UserProfileDto?> LoadProfileAsync(string username)
    {
        var json = await _secrets.GetAsync(ProfilePrefix + username.ToLowerInvariant());
        return string.IsNullOrWhiteSpace(json)
            ? null
            : ChatJson.Deserialize<UserProfileDto>(json);
    }

    public Task ClearProfileAsync(string username) =>
        _secrets.RemoveAsync(ProfilePrefix + username.ToLowerInvariant());

    public async Task ClearSessionAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var saved = await LoadCoreAsync();
            if (saved is not null)
            {
                await ClearProfileAsync(saved.Username);
            }

            await _secrets.RemoveAsync(SessionKey);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IdentityKeys?> LoadIdentityAsync(string username)
    {
        var json = await _secrets.GetAsync(IdentityPrefix + username.ToLowerInvariant());
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var identity = ChatJson.Deserialize<IdentityKeys>(json);
        identity.Validate();
        return identity;
    }

    public Task SaveIdentityAsync(string username, IdentityKeys identity) =>
        _secrets.SetAsync(
            IdentityPrefix + username.ToLowerInvariant(),
            ChatJson.Serialize(identity));

    public Task ClearAllAsync() => _secrets.ClearAsync();
}
