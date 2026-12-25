using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Services;

public sealed record ServerHealthInfo(string? Version, string? MinClientVersion);

public sealed class ApiException : Exception
{
    public HttpStatusCode StatusCode { get; }

    public ApiException(HttpStatusCode statusCode, string message) : base(message) =>
        StatusCode = statusCode;
}

    /// <summary>
    /// HTTP-клиент REST API сервера. Системный прокси отключён намеренно:
    /// сервер находится в локальной сети, а прокси (например, 127.0.0.1:10809
    /// в Windows) рвёт TLS-соединение, из-за чего появляется ошибка
    /// «The SSL connection could not be established».
    /// </summary>
    public sealed class ApiClient : IDisposable
    {
        private HttpClient _http = CreateClient(null);
        private string? _proxyUrl;

    public ApiClient() { }

    private static HttpClient CreateClient(string? proxyUrl)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = !string.IsNullOrWhiteSpace(proxyUrl),
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = ServerCertificatePin.Validate
            }
        };
        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            handler.Proxy = new WebProxy(proxyUrl);
        }

        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
    }

    /// <summary>Меняет прокси без перезапуска приложения.</summary>
    public void SetProxy(string? proxyUrl)
    {
        proxyUrl = string.IsNullOrWhiteSpace(proxyUrl) ? null : proxyUrl.Trim();
        if (string.Equals(_proxyUrl, proxyUrl, StringComparison.Ordinal)) return;
        _proxyUrl = proxyUrl;
        var previous = _http;
        _http = CreateClient(proxyUrl);
        previous.Dispose();
    }

    public async Task<AuthResponse> RegisterAsync(
        string serverUrl,
        string username,
        string password,
        Core.Crypto.IdentityKeys identity,
        DeviceInfoDto? device = null,
        CancellationToken cancellationToken = default)
    {
        var request = new RegisterRequest
        {
            Username = username,
            AuthSecret = Core.Crypto.AuthSecret.Derive(password, username),
            EncryptionPublicKey = identity.EncryptionPublicKey,
            SigningPublicKey = identity.SigningPublicKey,
            Device = device
        };

        using var response = await _http.PostAsJsonAsync(
            BuildUri(serverUrl, "api/auth/register"),
            request,
            cancellationToken);

        return await ReadAsync<AuthResponse>(response, cancellationToken);
    }

    public async Task<AuthResponse> LoginAsync(
        string serverUrl,
        string username,
        string password,
        DeviceInfoDto? device = null,
        CancellationToken cancellationToken = default)
    {
        var request = new LoginRequest
        {
            Username = username,
            AuthSecret = Core.Crypto.AuthSecret.Derive(password, username),
            Device = device
        };

        using var response = await _http.PostAsJsonAsync(
            BuildUri(serverUrl, "api/auth/login"),
            request,
            cancellationToken);

        return await ReadAsync<AuthResponse>(response, cancellationToken);
    }

    /// <summary>Сброс пароля по сид-коду.</summary>
    public async Task<string> RecoverAsync(
        string serverUrl,
        string username,
        string recoveryCode,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var request = new RecoverRequest
        {
            Username = username,
            RecoveryCode = recoveryCode,
            NewAuthSecret = Core.Crypto.AuthSecret.Derive(newPassword, username)
        };

        using var response = await _http.PostAsJsonAsync(
            BuildUri(serverUrl, "api/auth/recover"),
            request,
            cancellationToken);
        var result = await ReadAsync<RecoverResponse>(response, cancellationToken);
        return result.RecoveryCode;
    }

    /// <summary>Перевыпуск резервного кода для действующей сессии.</summary>
    public async Task<string> RegenerateRecoveryAsync(
        string serverUrl,
        string token,
        string username,
        string currentPassword,
        CancellationToken cancellationToken = default)
    {
        var request = new RegenerateRecoveryRequest
        {
            CurrentAuthSecret = Core.Crypto.AuthSecret.Derive(currentPassword, username)
        };

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, "api/auth/recovery/regenerate"));
        message.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        message.Content = JsonContent.Create(request);

        using var response = await _http.SendAsync(message, cancellationToken);
        var result = await ReadAsync<RegenerateRecoveryResponse>(response, cancellationToken);
        return result.RecoveryCode;
    }

    public async Task<ChangePasswordResponse> ChangePasswordAsync(
        string serverUrl,
        string token,
        string username,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var request = new ChangePasswordRequest
        {
            CurrentAuthSecret = Core.Crypto.AuthSecret.Derive(currentPassword, username),
            NewAuthSecret = Core.Crypto.AuthSecret.Derive(newPassword, username)
        };

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, "api/auth/change-password"))
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(message, cancellationToken);
        return await ReadAsync<ChangePasswordResponse>(response, cancellationToken);
    }

    /// <summary>Выход со всех устройств: сервер увеличивает версию сессии.</summary>
    public async Task RevokeAllAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, "api/auth/revoke-all"));
        message.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteAccountAsync(
        string serverUrl,
        string token,
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        var request = new DeleteAccountRequest
        {
            AuthSecret = Core.Crypto.AuthSecret.Derive(password, username)
        };

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, "api/auth/delete-account"))
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<UserProfileDto> GetUserAsync(
        string serverUrl,
        string token,
        string username,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, $"api/users/{Uri.EscapeDataString(username)}"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<UserProfileDto>(response, cancellationToken);
    }

    /// <summary>Временные credentials для собственного STUN/TURN сервера.</summary>
    public async Task<TurnCredentialsDto?> GetTurnCredentialsAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, "api/turn/credentials"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return null;
        }

        return await ReadAsync<TurnCredentialsDto>(response, cancellationToken);
    }

    /// <summary>Токен подключения к SFU (LiveKit) для группового звонка.</summary>
    public async Task<SfuMetricsDto?> GetSfuMetricsAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, "api/calls/sfu-metrics"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return null;
        }

        return await ReadAsync<SfuMetricsDto>(response, cancellationToken);
    }

    public async Task<SfuTokenDto?> GetSfuTokenAsync(
        string serverUrl,
        string token,
        string callId,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, "api/calls/sfu-token"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new SfuTokenRequest
        {
            CallId = callId,
            DisplayName = displayName ?? string.Empty
        });

        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return null;
        }

        return await ReadAsync<SfuTokenDto>(response, cancellationToken);
    }

    public async Task<SpaceInviteDto?> GetSpaceInviteInfoAsync(
        string serverUrl,
        string inviteToken,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, $"api/invites/{Uri.EscapeDataString(inviteToken)}"));
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        return await ReadAsync<SpaceInviteDto>(response, cancellationToken);
    }

    public async Task<UserProfileDto> GetMeAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, "api/users/me"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<UserProfileDto>(response, cancellationToken);
    }

    /// <summary>Обновляет публичный профиль пользователя на сервере.</summary>
    public async Task<UserProfileDto> UpdateProfileAsync(
        string serverUrl,
        string token,
        string nickname,
        string bio,
        string avatarBase64,
        string statusMessage,
        string coverBase64 = "",
        string statusText = "",
        long statusExpiresAtUnixMs = 0,
        string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var request = new UpdateProfileRequest
        {
            Nickname = nickname,
            Tag = tag,
            Bio = bio,
            AvatarBase64 = avatarBase64,
            StatusMessage = statusMessage,
            CoverBase64 = coverBase64,
            StatusText = statusText,
            StatusExpiresAtUnixMs = statusExpiresAtUnixMs
        };

        using var message = new HttpRequestMessage(
            HttpMethod.Put,
            BuildUri(serverUrl, "api/users/me/profile"))
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(message, cancellationToken);
        return await ReadAsync<UserProfileDto>(response, cancellationToken);
    }


    public async Task<IReadOnlyList<UserProfileDto>> GetContactsAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(serverUrl, "api/users/contacts"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<IReadOnlyList<UserProfileDto>>(response, cancellationToken);
    }

    public async Task MarkStoryViewedAsync(
        string serverUrl, string token, string storyId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, BuildUri(serverUrl, $"api/stories/{Uri.EscapeDataString(storyId)}/view"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetStoryViewersAsync(
        string serverUrl, string token, string storyId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, $"api/stories/{Uri.EscapeDataString(storyId)}/viewers"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<IReadOnlyList<string>>(response, cancellationToken);
    }

    public async Task DeleteStoryAsync(
        string serverUrl, string token, string storyId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete, BuildUri(serverUrl, $"api/stories/{Uri.EscapeDataString(storyId)}"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<UserProfileDto>> ListUsersAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(serverUrl, "api/users"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<IReadOnlyList<UserProfileDto>>(response, cancellationToken);
    }

    public async Task PublishStoryAsync(
        string serverUrl,
        string token,
        StoryPublishRequest request,
        CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, "api/stories"))
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>История аватаров пользователя (base64, новые сначала).</summary>
    public async Task<IReadOnlyList<string>> GetAvatarHistoryAsync(
        string serverUrl,
        string token,
        string username,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, $"api/users/{Uri.EscapeDataString(username)}/avatars"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<IReadOnlyList<string>>(response, cancellationToken);
    }

    /// <summary>История аватаров с датами (новые сначала); для старых серверов — fallback без дат.</summary>
    public async Task<IReadOnlyList<AvatarHistoryEntryDto>> GetAvatarHistoryEntriesAsync(
        string serverUrl,
        string token,
        string username,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, $"api/users/{Uri.EscapeDataString(username)}/avatar-history"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            var legacy = await GetAvatarHistoryAsync(serverUrl, token, username, cancellationToken);
            return legacy
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => new AvatarHistoryEntryDto { Base64 = item })
                .ToList();
        }

        return await ReadAsync<IReadOnlyList<AvatarHistoryEntryDto>>(response, cancellationToken);
    }

    /// <summary>Удаляет запись из истории аватаров текущего пользователя.</summary>
    public async Task DeleteAvatarHistoryEntryAsync(
        string serverUrl,
        string token,
        string entryId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete,
            BuildUri(serverUrl, $"api/users/me/avatar-history/{Uri.EscapeDataString(entryId)}"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Свой случайный ntfy-topic для push-уведомлений.</summary>
    public async Task<string> GetPushTopicAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/users/me/push-topic"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        var data = await ReadAsync<Dictionary<string, string>>(response, cancellationToken);
        return data.TryGetValue("topic", out var topic) ? topic : string.Empty;
    }

    public async Task<IReadOnlyList<StoryDto>> GetStoriesAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(serverUrl, "api/stories"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<IReadOnlyList<StoryDto>>(response, cancellationToken);
    }
    public async Task<DateTimeOffset?> GetServerTimeAsync(        string serverUrl,
        CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(
            BuildUri(serverUrl, "api/health"),
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("serverTime", out var value)
            && value.TryGetDateTimeOffset(out var time)
            ? time
            : null;
    }

    public async Task<ServerHealthInfo?> GetServerHealthAsync(
        string serverUrl,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http.GetAsync(
                BuildUri(serverUrl, "api/health"),
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            return new ServerHealthInfo(
                ReadHealthString(root, "version"),
                ReadHealthString(root, "minClientVersion"));
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadHealthString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    public Task UploadMediaAsync(
        string serverUrl,
        string token,
        string mediaId,
        string recipientId,
        byte[] ciphertext,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default,
        string? spaceId = null)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        return UploadMediaFromStreamAsync(
            serverUrl,
            token,
            mediaId,
            recipientId,
            new MemoryStream(ciphertext, writable: false),
            ciphertext.LongLength,
            progress,
            cancellationToken,
            spaceId);
    }

    /// <summary>
    /// Потоковая загрузка шифротекста: не создаёт дополнительную копию файла в памяти.
    /// Переданный поток закрывается вместе с HTTP-запросом.
    /// </summary>
    public async Task UploadMediaFromStreamAsync(
        string serverUrl,
        string token,
        string mediaId,
        string recipientId,
        Stream ciphertextStream,
        long ciphertextLength,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default,
        string? spaceId = null)
    {
        var query = spaceId is null
            ? $"recipientId={Uri.EscapeDataString(recipientId)}"
            : $"spaceId={Uri.EscapeDataString(spaceId)}";

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, $"api/media/{mediaId}?{query}"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        Stream contentStream = ciphertextStream;
        if (progress is not null)
        {
            contentStream = new ProgressStream(contentStream, progress, ciphertextLength);
        }

        request.Content = new StreamContent(contentStream);
        request.Content.Headers.ContentLength = ciphertextLength;
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

        CrashLog.Step($"media:POST {request.RequestUri}");
        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            CrashLog.Step(
                $"media:response {(int)response.StatusCode} " +
                body[..Math.Min(body.Length, 300)]);
            if (response.StatusCode == HttpStatusCode.NotFound &&
                body.Contains("Not Found", StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiException(
                    response.StatusCode,
                    Loc.T("rs_143",
                        "Сервер работает старой версии. Обновите SecureChat.Server и проверьте адрес сервера."));
            }
        }
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>
    /// Докачиваемая загрузка шифротекста. Возвращает false, если сервер — старый
    /// и не поддерживает чанки: тогда вызывающий делает обычный POST.
    /// <paramref name="pauseGate"/> позволяет приостановить загрузку на границе чанка
    /// без сброса уже принятых сервером частей.
    /// </summary>
    public Task<bool> UploadMediaChunkedAsync(
        string serverUrl,
        string token,
        string mediaId,
        string recipientId,
        byte[] ciphertext,
        string sha256Hex,
        IProgress<long>? progress,
        CancellationToken cancellationToken,
        string? spaceId = null,
        Func<Task>? pauseGate = null)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        return UploadMediaChunkedFromStreamAsync(
            serverUrl,
            token,
            mediaId,
            recipientId,
            new MemoryStream(ciphertext, writable: false),
            ciphertext.LongLength,
            sha256Hex,
            progress,
            cancellationToken,
            spaceId,
            pauseGate);
    }

    /// <summary>
    /// Чанковая докачка из потока: единовременно в памяти не более одного чанка (1 МБ).
    /// </summary>
    public async Task<bool> UploadMediaChunkedFromStreamAsync(
        string serverUrl,
        string token,
        string mediaId,
        string recipientId,
        Stream ciphertextStream,
        long ciphertextLength,
        string sha256Hex,
        IProgress<long>? progress,
        CancellationToken cancellationToken,
        string? spaceId = null,
        Func<Task>? pauseGate = null)
    {
        const int chunkSize = 1024 * 1024;
        var totalChunks = (int)((ciphertextLength + chunkSize - 1) / chunkSize);

        using var initRequest = new HttpRequestMessage(
            HttpMethod.Post, BuildUri(serverUrl, $"api/media/{mediaId}/upload-init"));
        Authorize(initRequest, token);
        initRequest.Content = JsonContent.Create(new
        {
            size = ciphertextLength,
            totalChunks,
            hash = sha256Hex,
            recipientId = spaceId is null ? recipientId : null,
            spaceId
        });
        using var initResponse = await _http.SendAsync(initRequest, cancellationToken);
        if (initResponse.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
        await EnsureSuccessAsync(initResponse, cancellationToken);

        using var initJson = JsonDocument.Parse(
            await initResponse.Content.ReadAsStringAsync(cancellationToken));
        var confirmed = new HashSet<int>(
            initJson.RootElement.GetProperty("received").EnumerateArray()
                .Select(item => item.GetInt32()));
        progress?.Report(Math.Min((long)confirmed.Count * chunkSize, ciphertextLength));

        var buffer = new byte[chunkSize];
        for (var i = 0; i < totalChunks; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pauseGate is not null)
            {
                await pauseGate();
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (confirmed.Contains(i)) continue;

            var offset = (long)i * chunkSize;
            var length = (int)Math.Min(chunkSize, ciphertextLength - offset);
            if (!ciphertextStream.CanSeek)
            {
                throw new InvalidOperationException("Для чанковой загрузки поток должен поддерживать позиционирование.");
            }

            ciphertextStream.Position = offset;
            var read = await ReadExactlyAsync(ciphertextStream, buffer, length, cancellationToken);
            if (read != length)
            {
                throw new IOException("Файл загрузки изменился или был усечён.");
            }

            using var chunkRequest = new HttpRequestMessage(
                HttpMethod.Put, BuildUri(serverUrl, $"api/media/{mediaId}/chunks/{i}"));
            Authorize(chunkRequest, token);
            chunkRequest.Content = new ByteArrayContent(buffer, 0, read);
            chunkRequest.Content.Headers.ContentType =
                new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var chunkResponse = await _http.SendAsync(chunkRequest, cancellationToken);
            await EnsureSuccessAsync(chunkResponse, cancellationToken);
            progress?.Report(Math.Min(offset + read, ciphertextLength));
        }

        using var completeRequest = new HttpRequestMessage(
            HttpMethod.Post, BuildUri(serverUrl, $"api/media/{mediaId}/upload-complete"));
        Authorize(completeRequest, token);
        using var completeResponse = await _http.SendAsync(completeRequest, cancellationToken);
        await EnsureSuccessAsync(completeResponse, cancellationToken);
        progress?.Report(ciphertextLength);
        return true;
    }

    private static async Task<int> ReadExactlyAsync(
        Stream stream, byte[] buffer, int count, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, count - total), cancellationToken);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    /// <summary>Поток, сообщающий о количестве переданных байт.</summary>
    private sealed class ProgressStream : Stream
    {
        private readonly Stream _inner;
        private readonly IProgress<long> _progress;
        private readonly long _total;
        private long _sent;

        public ProgressStream(Stream inner, IProgress<long> progress, long total)
        {
            _inner = inner;
            _progress = progress;
            _total = total;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _total;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public override void Flush() => _inner.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            _sent += read;
            _progress.Report(_sent);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _inner.ReadAsync(buffer, offset, count, cancellationToken).ContinueWith(
                t =>
                {
                    _sent += t.Result;
                    _progress.Report(_sent);
                    return t.Result;
                },
                cancellationToken,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    public async Task<byte[]> DownloadMediaAsync(
        string serverUrl,
        string token,
        string mediaId,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, $"api/media/{Uri.EscapeDataString(mediaId)}"));
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        if (response.Content.Headers.ContentLength is > MediaLimits.MaxBytes)
        {
            throw new ApiException(response.StatusCode, "Вложение слишком большое.");
        }

        // Читаем поток частями, чтобы показывать прогресс и не держать
        // в памяти лишние копии файла (на Android большие видео иначе дают OOM).
        var total = response.Content.Headers.ContentLength ?? 0;
        CrashLog.Step($"media:GET total={total}");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[128 * 1024];
        long downloaded = 0;

        if (total is > 0 and <= MediaLimits.MaxBytes)
        {
            var result = new byte[(int)total];
            var offset = 0;
            while (offset < result.Length)
            {
                var count = await stream.ReadAsync(
                    buffer.AsMemory(0, Math.Min(buffer.Length, result.Length - offset)),
                    cancellationToken);
                if (count <= 0)
                {
                    break;
                }

                Buffer.BlockCopy(buffer, 0, result, offset, count);
                offset += count;
                downloaded += count;
                progress?.Report(downloaded);
            }

            if (offset < result.Length)
            {
                CrashLog.Step($"media:GET short read={offset} declared={total}");
                var shortened = new byte[offset];
                Buffer.BlockCopy(result, 0, shortened, 0, offset);
                return shortened;
            }

            // Сервер не должен присылать больше заявленного Content-Length.
            if (await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) > 0)
            {
                throw new ApiException(response.StatusCode, "Некорректный размер вложения.");
            }

            CrashLog.Step($"media:GET done={downloaded} declared={total}");
            return result;
        }

        using var output = new MemoryStream(1024 * 1024);
        while (true)
        {
            var count = await stream.ReadAsync(buffer, cancellationToken);
            if (count <= 0)
            {
                break;
            }

            downloaded += count;
            if (downloaded > MediaLimits.MaxBytes)
            {
                throw new ApiException(response.StatusCode, "Вложение слишком большое.");
            }

            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            progress?.Report(downloaded);
        }

        var bytes = output.GetBuffer();
        return downloaded == bytes.Length
            ? bytes
            : bytes.AsSpan(0, (int)downloaded).ToArray();
    }

    /// <summary>
    /// Загрузка медиа с докачкой: Range-запросы, промежуточный .part-файл и
    /// продолжение после обрыва/отмены. Файл удаляется после успешной загрузки.
    /// </summary>
    public async Task<byte[]> DownloadMediaResumableAsync(
        string serverUrl,
        string token,
        string mediaId,
        string partPath,
        IProgress<long>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(partPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (existing > MediaLimits.MaxBytes)
        {
            try { File.Delete(partPath); } catch { }
            existing = 0;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                BuildUri(serverUrl, $"api/media/{Uri.EscapeDataString(mediaId)}"));
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            if (existing > 0)
            {
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            }

            using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (existing > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                try { File.Delete(partPath); } catch { }
                existing = 0;
                continue;
            }
            await EnsureSuccessAsync(response, cancellationToken);

            var remoteLength = response.Content.Headers.ContentLength ?? 0;
            if (remoteLength > MediaLimits.MaxBytes)
            {
                throw new ApiException(response.StatusCode, "Файл слишком большой.");
            }

            var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!append) existing = 0;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var file = new FileStream(
                partPath,
                append ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.Read,
                128 * 1024,
                useAsync: true);
            var buffer = new byte[128 * 1024];
            long downloaded = existing;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken);
                if (read <= 0) break;
                downloaded += read;
                if (downloaded > MediaLimits.MaxBytes)
                {
                    throw new ApiException(response.StatusCode, "Файл слишком большой.");
                }
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                progress?.Report(downloaded);
            }

            await file.FlushAsync(cancellationToken);
            file.Close();
            if (remoteLength > 0 && downloaded < existing + remoteLength)
            {
                throw new ApiException(response.StatusCode, "Соединение прервано при загрузке файла.");
            }
            break;
        }

        var result = await File.ReadAllBytesAsync(partPath, cancellationToken);
        try { File.Delete(partPath); } catch { }
        return result;
    }

    /// <summary>Удаляет вложение на сервере (в том числе для view-once).</summary>
    public async Task DeleteMediaAsync(
        string serverUrl,
        string token,
        string mediaId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete, BuildUri(serverUrl, $"api/media/{Uri.EscapeDataString(mediaId)}"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
        {
            await EnsureSuccessAsync(response, cancellationToken);
        }
    }

    // ================================================================
    // РЕЗЕРВНАЯ КОПИЯ КЛЮЧЕЙ (МУЛЬТИУСТРОЙСТВА)
    // ================================================================

    /// <summary>Скачивает зашифрованный бэкап Identity; null — бэкапа нет.</summary>
    public async Task<byte[]?> DownloadIdentityBackupAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/users/me/identity"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>Сохраняет зашифрованный бэкап Identity на сервере.</summary>
    public async Task UploadIdentityBackupAsync(
        string serverUrl,
        string token,
        byte[] backup,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put, BuildUri(serverUrl, "api/users/me/identity"));
        Authorize(request, token);
        request.Content = new ByteArrayContent(backup);
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation("X-Identity-Fingerprint", AppServices.Get<AppSession>().Fingerprint);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    // ================================================================
    // РЕЗЕРВНАЯ КОПИЯ ИСТОРИИ
    // ================================================================

    /// <summary>Сведения о резервной копии истории на сервере.</summary>
    public async Task<HistoryBackupInfo> GetHistoryInfoAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/users/me/history/info"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<HistoryBackupInfo>(response, cancellationToken);
    }

    /// <summary>Скачивает зашифрованный архив истории; null — копии нет.</summary>
    public async Task<byte[]?> DownloadHistoryAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/users/me/history"));
        Authorize(request, token);
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>Загружает зашифрованный архив истории на сервер.</summary>
    public async Task<HistoryBackupInfo> UploadHistoryAsync(
        string serverUrl,
        string token,
        byte[] archive,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put, BuildUri(serverUrl, "api/users/me/history"));
        Authorize(request, token);
        request.Content = new ByteArrayContent(archive);
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation("X-Identity-Fingerprint", AppServices.Get<AppSession>().Fingerprint);

        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<HistoryBackupInfo>(response, cancellationToken);
    }

    public async Task DeleteHistoryAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete, BuildUri(serverUrl, "api/users/me/history"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    // ================================================================
    // СИНХРОНИЗАЦИЯ УСТРОЙСТВ
    // ================================================================

    /// <summary>События журнала синхронизации после указанного номера (по возрастанию Seq).</summary>
    public async Task<SyncEventsResponse> GetSyncEventsAsync(
        string serverUrl,
        string token,
        long afterSeq,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        var seq = afterSeq < 0 ? 0 : afterSeq;
        if (limit <= 0) limit = 200;
        var relative =
            $"api/sync/events?afterSeq={seq.ToString(CultureInfo.InvariantCulture)}" +
            $"&limit={limit.ToString(CultureInfo.InvariantCulture)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(serverUrl, relative));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<SyncEventsResponse>(response, cancellationToken);
    }

    /// <summary>Зашифрованные локальные метаданные контактов; null — ещё не загружались.</summary>
    public async Task<ContactMetaRecord?> GetContactMetaAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/users/me/contact-meta"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null;
        }
        return await ReadAsync<ContactMetaRecord>(response, cancellationToken);
    }

    /// <summary>Сохраняет зашифрованные метаданные контактов текущего аккаунта.</summary>
    public async Task<ContactMetaRecord> PutContactMetaAsync(
        string serverUrl,
        string token,
        string payload,
        string identityFingerprint,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put, BuildUri(serverUrl, "api/users/me/contact-meta"))
        {
            Content = JsonContent.Create(new ContactMetaPutRequest { Payload = payload })
        };
        Authorize(request, token);
        request.Headers.TryAddWithoutValidation("X-Identity-Fingerprint", identityFingerprint);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<ContactMetaRecord>(response, cancellationToken);
    }

    public async Task DeleteContactMetaAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete, BuildUri(serverUrl, "api/users/me/contact-meta"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Сведения об автоматическом архиве истории для синхронизации устройств.</summary>
    public async Task<DeviceSyncArchiveInfo> GetSyncArchiveInfoAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/users/me/history/sync/info"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<DeviceSyncArchiveInfo>(response, cancellationToken);
    }

    /// <summary>Скачивает зашифрованный архив синхронизации; null — архива нет (204).</summary>
    public async Task<byte[]?> DownloadSyncArchiveAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/users/me/history/sync"));
        Authorize(request, token);
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    /// <summary>Загружает зашифрованный архив синхронизации (не более 32 МБ).</summary>
    public async Task<DeviceSyncArchiveInfo> UploadSyncArchiveAsync(
        string serverUrl,
        string token,
        byte[] archive,
        string identityFingerprint,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put, BuildUri(serverUrl, "api/users/me/history/sync"));
        Authorize(request, token);
        request.Content = new ByteArrayContent(archive);
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation("X-Identity-Fingerprint", identityFingerprint);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<DeviceSyncArchiveInfo>(response, cancellationToken);
    }

    public async Task DeleteSyncArchiveAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete, BuildUri(serverUrl, "api/users/me/history/sync"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }
        await EnsureSuccessAsync(response, cancellationToken);
    }

    // ================================================================
    // УСТРОЙСТВА, СЕССИИ И QR-ПРИВЯЗКА
    // ================================================================

    public async Task LogoutAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, BuildUri(serverUrl, "api/auth/logout"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<SessionListResponse> GetSessionsAsync(
        string serverUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, BuildUri(serverUrl, "api/auth/sessions"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<SessionListResponse>(response, cancellationToken);
    }

    public async Task RevokeSessionAsync(
        string serverUrl,
        string token,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete,
            BuildUri(serverUrl, $"api/auth/sessions/{Uri.EscapeDataString(sessionId)}"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<RevokeOtherSessionsResponse> RevokeOtherSessionsAsync(
        string serverUrl,
        string token,
        DeviceInfoDto? device = null,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, BuildUri(serverUrl, "api/auth/sessions/revoke-others"))
        {
            Content = JsonContent.Create(device)
        };
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<RevokeOtherSessionsResponse>(response, cancellationToken);
    }

    public async Task<DevicePairingCreateResponse> CreateDevicePairingAsync(
        string serverUrl,
        DevicePairingCreateRequest requestBody,
        CancellationToken cancellationToken = default)
    {
        using var response = await _http.PostAsJsonAsync(
            BuildUri(serverUrl, "api/device-pairing/requests"),
            requestBody,
            cancellationToken);
        return await ReadAsync<DevicePairingCreateResponse>(response, cancellationToken);
    }

    public async Task<DevicePairingInfoDto> GetDevicePairingInfoAsync(
        string serverUrl,
        string token,
        string pairingId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, $"api/device-pairing/requests/{Uri.EscapeDataString(pairingId)}/info"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<DevicePairingInfoDto>(response, cancellationToken);
    }

    public async Task<DevicePairingApproveResponse> ApproveDevicePairingAsync(
        string serverUrl,
        string token,
        string pairingId,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            BuildUri(serverUrl, $"api/device-pairing/requests/{Uri.EscapeDataString(pairingId)}/approve"));
        Authorize(request, token);
        using var response = await _http.SendAsync(request, cancellationToken);
        return await ReadAsync<DevicePairingApproveResponse>(response, cancellationToken);
    }

    public async Task UploadDevicePairingBundleAsync(
        string serverUrl,
        string token,
        string pairingId,
        string identityFingerprint,
        DevicePairingBundleRequest bundle,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            BuildUri(serverUrl, $"api/device-pairing/requests/{Uri.EscapeDataString(pairingId)}/bundle"))
        {
            Content = JsonContent.Create(bundle)
        };
        Authorize(request, token);
        request.Headers.TryAddWithoutValidation("X-Identity-Fingerprint", identityFingerprint);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Опрос статуса привязки новым устройством; null — запрос не найден/истёк.</summary>
    public async Task<DevicePairingStatusResponse?> GetDevicePairingStatusAsync(
        string serverUrl,
        string pairingId,
        string pollSecretBase64,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BuildUri(serverUrl, $"api/device-pairing/requests/{Uri.EscapeDataString(pairingId)}"));
        request.Headers.TryAddWithoutValidation("X-Pairing-Secret", pollSecretBase64);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }
        return await ReadAsync<DevicePairingStatusResponse>(response, cancellationToken);
    }

    public async Task CancelDevicePairingAsync(
        string serverUrl,
        string pairingId,
        string pollSecretBase64,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Delete,
            BuildUri(serverUrl, $"api/device-pairing/requests/{Uri.EscapeDataString(pairingId)}"));
        request.Headers.TryAddWithoutValidation("X-Pairing-Secret", pollSecretBase64);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return;
        }
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private static void Authorize(HttpRequestMessage request, string token) =>
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        string message;
        try
        {
            var error = JsonSerializer.Deserialize<ApiError>(
                body,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            message = error?.Error ?? "Ошибка сервера.";
        }
        catch (JsonException)
        {
            message = string.IsNullOrWhiteSpace(body)
                ? $"Ошибка сервера ({(int)response.StatusCode})."
                : body.Length > 200 ? body[..200] : body;
        }

        throw new ApiException(response.StatusCode, message);
    }

    private static Uri BuildUri(string serverUrl, string relative)
    {
        var normalized = AppSession.NormalizeServerUrl(serverUrl);
        if (!Uri.TryCreate(normalized + "/", UriKind.Absolute, out var baseUri))
        {
            throw new ArgumentException("Некорректный адрес сервера.");
        }

        return new Uri(baseUri, relative);
    }

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            return JsonSerializer.Deserialize<T>(
                       body,
                       new JsonSerializerOptions(JsonSerializerDefaults.Web))
                   ?? throw new ApiException(response.StatusCode, "Пустой ответ сервера.");
        }

        string message;
        try
        {
            var error = JsonSerializer.Deserialize<ApiError>(
                body,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            message = error?.Error ?? "Ошибка сервера.";
        }
        catch (JsonException)
        {
            message = string.IsNullOrWhiteSpace(body)
                ? $"Ошибка сервера ({(int)response.StatusCode})."
                : body.Length > 200 ? body[..200] : body;
        }

        throw new ApiException(response.StatusCode, message);
    }

    public void Dispose() => _http.Dispose();
}
