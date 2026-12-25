using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Services;

/// <summary>Регистрация, вход и восстановление сохранённой сессии.</summary>
public sealed class AccountService
{
    private static readonly Regex UsernamePattern =
        new("^[A-Za-z0-9_]{3,32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ApiClient _apiClient;
    private readonly SessionStore _sessionStore;
    private readonly AppSession _session;
    private readonly LocalStore _localStore;
    private readonly KeyBackupService _keyBackup;
    private readonly HistorySyncService _historySync;
    private readonly SecretStore _secrets;

    private const string RecoveryCodeKey = "recovery.code";

    public AccountService(
        ApiClient apiClient,
        SessionStore sessionStore,
        AppSession session,
        LocalStore localStore,
        KeyBackupService keyBackup,
        HistorySyncService historySync,
        SecretStore secrets)
    {
        _apiClient = apiClient;
        _sessionStore = sessionStore;
        _session = session;
        _localStore = localStore;
        _keyBackup = keyBackup;
        _historySync = historySync;
        _secrets = secrets;
    }

    public async Task<string?> RegisterAsync(
        string serverUrl,
        string username,
        string password)
    {
        Validate(serverUrl, username, password);

        var identity = IdentityKeys.Create();
        var device = DeviceIdentity.GetInfo();
        var auth = await _apiClient.RegisterAsync(
            serverUrl,
            username.Trim(),
            password,
            identity,
            device);

        await _sessionStore.SaveIdentityAsync(username, identity);

        _session.SignIn(auth, identity, serverUrl);
        await _sessionStore.SaveProfileAsync(auth.User);
        await _sessionStore.SaveSessionAsync(new SavedSession
        {
            Token = auth.Token,
            ServerUrl = _session.ServerUrl,
            Username = auth.User.Username,
            UserId = auth.User.Id,
            SessionId = auth.SessionId
        });

        // Копия ключей на сервере нужна для входа с других устройств.
        try
        {
            var backup = KeyBackupService.EncryptIdentity(identity, username, password);
            await _apiClient.UploadIdentityBackupAsync(
                serverUrl, auth.Token, Encoding.UTF8.GetBytes(backup));
        }
        catch
        {
            // Старый сервер может не иметь эндпоинта — регистрация не ломается.
        }

        await SaveRecoveryCodeAsync(auth.RecoveryCode);
        return auth.RecoveryCode;
    }

    public async Task<string?> LoginAsync(
        string serverUrl,
        string username,
        string password)
    {
        Validate(serverUrl, username, password);

        var auth = await _apiClient.LoginAsync(
            serverUrl, username.Trim(), password, DeviceIdentity.GetInfo());
        var identity = await _sessionStore.LoadIdentityAsync(auth.User.Username);

        if (identity is null)
        {
            // Новое устройство: достаём зашифрованную копию ключей с сервера.
            // Пароль уже проверен сервером при входе.
            byte[]? backup = null;
            try
            {
                backup = await _apiClient.DownloadIdentityBackupAsync(
                    serverUrl, auth.Token);
            }
            catch { }

            if (backup is null || backup.Length == 0)
            {
                throw new InvalidOperationException(
                    "На сервере нет зашифрованной копии ключей. " +
                    "Восстановите идентичность из SCKEY1-бэкапа на экране входа.");
            }

            try
            {
                await _keyBackup.ImportAsync(
                    Encoding.UTF8.GetString(backup), password, auth.User.Username);
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException(
                    "Не удалось расшифровать ключи. Проверьте пароль аккаунта " +
                    "или восстановите идентичность из SCKEY1-бэкапа.");
            }

            identity = await _sessionStore.LoadIdentityAsync(auth.User.Username)
                ?? throw new InvalidOperationException("Ключи устройства не загружены.");
        }
        else
        {
            // Если копии на сервере нет — создаём её с текущего устройства.
            try
            {
                var existing = await _apiClient.DownloadIdentityBackupAsync(
                    serverUrl, auth.Token);
                if (existing is null || existing.Length == 0)
                {
                    var payload = KeyBackupService.EncryptIdentity(
                        identity, auth.User.Username, password);
                    await _apiClient.UploadIdentityBackupAsync(
                        serverUrl, auth.Token, Encoding.UTF8.GetBytes(payload));
                }
            }
            catch { }
        }

        _session.SignIn(auth, identity, serverUrl);
        await _sessionStore.SaveProfileAsync(auth.User);
        await _sessionStore.SaveSessionAsync(new SavedSession
        {
            Token = auth.Token,
            ServerUrl = _session.ServerUrl,
            Username = auth.User.Username,
            UserId = auth.User.Id,
            SessionId = auth.SessionId
        });

        // Сервер может выдать код для старого аккаунта — сохраняем и отдаём в UI.
        await SaveRecoveryCodeAsync(auth.RecoveryCode);
        return auth.RecoveryCode;
    }

    /// <summary>Сброс пароля по резервному коду; возвращает новый код.</summary>
    public async Task<string> RecoverAsync(
        string serverUrl,
        string username,
        string recoveryCode,
        string newPassword)
    {
        if (string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(recoveryCode))
        {
            throw new ArgumentException("Введите логин и резервный код.");
        }

        if (newPassword.Length < 8)
        {
            throw new ArgumentException("Новый пароль должен содержать не менее 8 символов.");
        }

        var code = await _apiClient.RecoverAsync(
            serverUrl, username.Trim(), recoveryCode, newPassword);
        await SaveRecoveryCodeAsync(code, username.Trim());
        return code;
    }

    /// <summary>Перевыпуск кода из настроек; текущий код перестаёт работать.</summary>
    public async Task<string> RegenerateRecoveryCodeAsync(string currentPassword)
    {
        var code = await _apiClient.RegenerateRecoveryAsync(
            _session.ServerUrl,
            RequireToken(),
            _session.Username,
            currentPassword);
        await SaveRecoveryCodeAsync(code);
        return code;
    }

    /// <summary>Сохранённый на устройстве код (для повторного скачивания TXT).</summary>
    public Task<string?> GetSavedRecoveryCodeAsync() =>
        _secrets.GetAsync(RecoveryCodeKey + "." + _session.Username.ToLowerInvariant());

    private async Task SaveRecoveryCodeAsync(string? code, string? username = null)
    {
        var owner = string.IsNullOrWhiteSpace(username)
            ? _session.Username
            : username;

        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        await _secrets.SetAsync(RecoveryCodeKey + "." + owner.ToLowerInvariant(), code);
    }

    public async Task<bool> TryRestoreAsync()
    {
        var saved = await _sessionStore.LoadSessionAsync();
        if (saved is null)
        {
            return false;
        }

        // HTTP-сессию не восстанавливаем автоматически: пользователь должен
        // каждый раз явно подтвердить небезопасный режим.
        if (saved.ServerUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var identity = await _sessionStore.LoadIdentityAsync(saved.Username);
        if (identity is null)
        {
            return false;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var profile = await _apiClient.GetMeAsync(
                saved.ServerUrl,
                saved.Token,
                timeout.Token);

            _session.SignIn(
                new Core.Contracts.AuthResponse
                {
                    Token = saved.Token,
                    User = profile,
                    SessionId = saved.SessionId
                },
                identity,
                saved.ServerUrl);

            await _sessionStore.SaveProfileAsync(profile);
            return true;
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Токен отозван — офлайн-профиль тоже больше не актуален.
            await _sessionStore.ClearSessionAsync();
            return false;
        }
        catch
        {
            // Сервер недоступен: входим по сохранённому профилю и работаем
            // с локальной историей. Связь восстановится в фоне.
            var cached = await _sessionStore.LoadProfileAsync(saved.Username)
                ?? await BuildOfflineProfileAsync(saved, identity);

            if (cached is null)
            {
                return false;
            }

            await _sessionStore.SaveProfileAsync(cached);
            _session.SignIn(
                new Core.Contracts.AuthResponse
                {
                    Token = saved.Token,
                    User = cached,
                    SessionId = saved.SessionId
                },
                identity,
                saved.ServerUrl);
            _session.RestoredOffline = true;
            return true;
        }
    }

    /// <summary>
    /// Собирает профиль для офлайн-входа из сохранённых данных, если кэш
    /// профиля ещё не успел появиться (например, после обновления приложения).
    /// </summary>
    private async Task<Core.Contracts.UserProfileDto?> BuildOfflineProfileAsync(
        SavedSession saved,
        IdentityKeys identity)
    {
        var userId = saved.UserId;
        if (string.IsNullOrWhiteSpace(userId))
        {
            // В старых сохранённых сессиях нет поля UserId, но JWT содержит
            // идентификатор аккаунта в claim "sub" — читаем его без проверки
            // подписи, только для локального профиля.
            userId = TryReadUserIdFromToken(saved.Token);
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            try
            {
                await _localStore.InitializeAsync(saved.Username);
                var self = (await _localStore.GetConversationsAsync())
                    .FirstOrDefault(item => string.Equals(
                        item.Username,
                        ChatManager.SelfChatUsername,
                        StringComparison.OrdinalIgnoreCase));
                userId = self?.UserId;
            }
            catch
            {
                return null;
            }
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        return new Core.Contracts.UserProfileDto
        {
            Id = userId,
            Username = saved.Username,
            Tag = saved.Username,
            EncryptionPublicKey = identity.EncryptionPublicKey,
            SigningPublicKey = identity.SigningPublicKey,
            Fingerprint = identity.Fingerprint,
            CreatedAt = DateTimeOffset.UtcNow,
            OnlineStatus = "Офлайн"
        };
    }

    private static string? TryReadUserIdFromToken(string token)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length < 2)
            {
                return null;
            }

            var payload = parts[1]
                .Replace('-', '+')
                .Replace('_', '/');

            payload = (payload.Length % 4) switch
            {
                2 => payload + "==",
                3 => payload + "=",
                _ => payload
            };

            var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("sub", out var sub)
                ? sub.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Меняет пароль аккаунта. Текущая сессия на этом устройстве остаётся активной.</summary>
    public async Task ChangePasswordAsync(string currentPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(currentPassword))
        {
            throw new ArgumentException("Введите текущий пароль.");
        }

        if (newPassword.Length < 8)
        {
            throw new ArgumentException("Новый пароль должен содержать не менее 8 символов.");
        }

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
        {
            throw new ArgumentException("Новый пароль должен отличаться от текущего.");
        }

        var changed = await _apiClient.ChangePasswordAsync(
            _session.ServerUrl,
            RequireToken(),
            _session.Username,
            currentPassword,
            newPassword);

        // Сервер отозвал старые сессии: сохраняем токен/сессию новой версии,
        // иначе перезапись бэкапов упадёт с 401.
        _session.UpdateToken(changed.Token, changed.SessionId);
        await _sessionStore.UpdateSessionTokenAsync(changed.Token, changed.SessionId);

        // Бэкапы шифруются паролем — после его смены их нужно перезаписать.
        try
        {
            if (_session.Identity is not null)
            {
                var payload = KeyBackupService.EncryptIdentity(
                    _session.Identity, _session.Username, newPassword);
                await _apiClient.UploadIdentityBackupAsync(
                    _session.ServerUrl, RequireToken(), Encoding.UTF8.GetBytes(payload));
            }

            await _historySync.UploadAsync(newPassword);
        }
        catch
        {
            // Сеть/старый сервер — пароль уже изменён, бэкапы можно обновить позже.
        }
    }

    /// <summary>
    /// Удаляет аккаунт на сервере, затем стирает локальную историю, ключи
    /// устройства и сохранённую сессию. Действие необратимо.
    /// </summary>
    public async Task DeleteAccountAsync(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("Введите пароль.");
        }

        await _apiClient.DeleteAccountAsync(
            _session.ServerUrl,
            RequireToken(),
            _session.Username,
            password);

        await _localStore.DeleteAllAsync();
        await _sessionStore.ClearAllAsync();
        _session.SignOut();
#if ANDROID
        try { HomeWidgetUpdater.Clear(); } catch { }
#endif
    }

    private string RequireToken() =>
        _session.Token
        ?? throw new InvalidOperationException("Сессия не активна. Войдите заново.");

    public async Task LogoutAsync()
    {
        // Отзываем именно текущую сессию на сервере; офлайн-выход всё равно
        // очищает локальную сессию. Другие устройства продолжат работать.
        try
        {
            if (!string.IsNullOrWhiteSpace(_session.Token))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await _apiClient.LogoutAsync(_session.ServerUrl, _session.Token, timeout.Token);
            }
        }
        catch
        {
            // Сервер недоступен — локальный выход важнее.
        }

        await _sessionStore.ClearSessionAsync();
        _session.SignOut();
#if ANDROID
        try { HomeWidgetUpdater.Clear(); } catch { }
#endif
    }

    public static void Validate(string serverUrl, string username, string password)
    {
        if (!AppSession.IsValidServerUrl(serverUrl))
        {
            throw new ArgumentException(
                "Укажите адрес сервера: домен или IP с портом. Схему (http:// или https://) можно не писать.");
        }

        if (!UsernamePattern.IsMatch(username.Trim()))
        {
            throw new ArgumentException(
                "Имя пользователя: 3–32 символа, только латиница, цифры и «_».");
        }

        if (password.Length < 8)
        {
            throw new ArgumentException("Пароль должен содержать не менее 8 символов.");
        }
    }

}
