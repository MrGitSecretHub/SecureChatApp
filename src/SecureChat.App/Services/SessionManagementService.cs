using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

/// <summary>Список активных устройств и отзыв сессий через REST API.</summary>
public sealed class SessionManagementService
{
    private readonly ApiClient _api;
    private readonly AppSession _session;
    private readonly SessionStore _sessionStore;

    public SessionManagementService(ApiClient api, AppSession session, SessionStore sessionStore)
    {
        _api = api;
        _session = session;
        _sessionStore = sessionStore;
    }

    public Task<SessionListResponse> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        var token = RequireToken();
        return _api.GetSessionsAsync(_session.ServerUrl, token, cancellationToken);
    }

    public async Task RevokeSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var token = RequireToken();
        await _api.RevokeSessionAsync(_session.ServerUrl, token, sessionId, cancellationToken);
    }

    /// <summary>Завершает все сессии, кроме текущей, и сохраняет новый токен текущего устройства.</summary>
    public async Task RevokeOtherSessionsAsync(CancellationToken cancellationToken = default)
    {
        var token = RequireToken();
        var result = await _api.RevokeOtherSessionsAsync(
            _session.ServerUrl,
            token,
            DeviceIdentity.GetInfo(),
            cancellationToken);
        _session.UpdateToken(result.Token, result.SessionId);
        await _sessionStore.UpdateSessionTokenAsync(result.Token, result.SessionId);
    }

    private string RequireToken() =>
        _session.Token
        ?? throw new InvalidOperationException("Сессия не активна. Войдите заново.");
}
