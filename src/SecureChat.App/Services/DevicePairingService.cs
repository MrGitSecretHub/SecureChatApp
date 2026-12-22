using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;

namespace SecureChat.App.Services;

/// <summary>Локальное состояние запроса привязки на новом устройстве (секрет не покидает устройство).</summary>
public sealed class DevicePairingSession
{
    public required string ServerUrl { get; init; }
    public required string PairingId { get; init; }
    public required string EphemeralPrivateKey { get; init; }
    public required string PollSecretBase64 { get; init; }
    public required string QrText { get; init; }
    public long ExpiresAtUnixMs { get; init; }
}

public enum DevicePairingPollStatus
{
    Pending,
    Ready,
    Expired
}

public sealed record DevicePairingPollResult(
    DevicePairingPollStatus Status,
    DevicePairingBundle? Bundle,
    string? SasCode = null);

public sealed record DevicePairingApprovalResult(string SasCode);

/// <summary>
/// QR-привязка нового устройства: новое устройство показывает QR с одноразовым
/// ECDH-ключом, доверенное устройство шифрует ключи идентичности и токен сессии.
/// Сервер хранит только шифротекст.
/// </summary>
public sealed class DevicePairingService
{
    private readonly ApiClient _api;
    private readonly AppSession _session;
    private readonly SessionStore _sessionStore;

    public DevicePairingService(ApiClient api, AppSession session, SessionStore sessionStore)
    {
        _api = api;
        _session = session;
        _sessionStore = sessionStore;
    }

    public async Task<DevicePairingSession> CreateNewDeviceSessionAsync(
        string serverUrl,
        CancellationToken cancellationToken = default)
    {
        var normalized = AppSession.NormalizeServerUrl(serverUrl);
        if (!AppSession.IsValidServerUrl(normalized))
        {
            throw new ArgumentException("Некорректный адрес сервера.");
        }

        var ephemeral = DevicePairingCrypto.CreateEphemeralKey();
        var pollSecret = RandomNumberGenerator.GetBytes(32);
        var pollSecretBase64 = Convert.ToBase64String(pollSecret);
        var pollSecretHash = Convert.ToBase64String(SHA256.HashData(pollSecret));

        var created = await _api.CreateDevicePairingAsync(
            normalized,
            new DevicePairingCreateRequest
            {
                EphemeralPublicKey = ephemeral.PublicKey,
                PollSecretHash = pollSecretHash,
                Device = DeviceIdentity.GetInfo()
            },
            cancellationToken);

        var payload = new DevicePairingQrPayload
        {
            ServerUrl = normalized,
            PairingId = created.PairingId,
            EphemeralPublicKey = ephemeral.PublicKey
        };

        return new DevicePairingSession
        {
            ServerUrl = normalized,
            PairingId = created.PairingId,
            EphemeralPrivateKey = ephemeral.PrivateKey,
            PollSecretBase64 = pollSecretBase64,
            QrText = payload.Encode(),
            ExpiresAtUnixMs = created.ExpiresAtUnixMs
        };
    }

    public async Task<DevicePairingPollResult> PollAsync(
        DevicePairingSession pairing,
        CancellationToken cancellationToken = default)
    {
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= pairing.ExpiresAtUnixMs)
        {
            return new DevicePairingPollResult(DevicePairingPollStatus.Expired, null);
        }

        var status = await _api.GetDevicePairingStatusAsync(
            pairing.ServerUrl,
            pairing.PairingId,
            pairing.PollSecretBase64,
            cancellationToken);

        if (status is null)
        {
            return new DevicePairingPollResult(DevicePairingPollStatus.Expired, null);
        }

        if (!string.Equals(status.Status, "ready", StringComparison.OrdinalIgnoreCase) ||
            status.Bundle is null)
        {
            return new DevicePairingPollResult(DevicePairingPollStatus.Pending, null);
        }

        string json;
        try
        {
            json = DevicePairingCrypto.Decrypt(
                pairing.EphemeralPrivateKey, status.Bundle, pairing.PairingId);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            throw new InvalidOperationException(
                "Не удалось расшифровать данные привязки. Запрос может быть повреждён.");
        }

        var bundle = ChatJson.Deserialize<DevicePairingBundle>(json);
        var sas = DevicePairingCrypto.DeriveSas(
            pairing.EphemeralPrivateKey, status.Bundle.EphemeralPublicKey, pairing.PairingId);
        return new DevicePairingPollResult(DevicePairingPollStatus.Ready, bundle, sas);
    }

    public async Task CancelAsync(DevicePairingSession pairing)
    {
        try
        {
            await _api.CancelDevicePairingAsync(
                pairing.ServerUrl,
                pairing.PairingId,
                pairing.PollSecretBase64);
        }
        catch
        {
            // Запрос истечёт сам.
        }
    }

    /// <summary>Проверка отсканированного QR на доверенном (уже вошедшем) устройстве.</summary>
    public async Task<DevicePairingInfoDto> LoadScanInfoAsync(
        DevicePairingQrPayload payload,
        CancellationToken cancellationToken = default)
    {
        EnsureCanApprove(payload);
        var info = await _api.GetDevicePairingInfoAsync(
            _session.ServerUrl, RequireToken(), payload.PairingId, cancellationToken);
        if (!string.Equals(
                info.EphemeralPublicKey,
                payload.EphemeralPublicKey,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Публичный ключ в QR не совпадает с запросом на сервере.");
        }
        return info;
    }

    public async Task<DevicePairingApprovalResult> ApproveAsync(
        DevicePairingQrPayload payload,
        CancellationToken cancellationToken = default)
    {
        EnsureCanApprove(payload);
        var identity = _session.Identity
            ?? throw new InvalidOperationException("Ключи устройства не загружены.");
        var user = _session.User
            ?? throw new InvalidOperationException("Нет активного профиля.");

        var approval = await _api.ApproveDevicePairingAsync(
            _session.ServerUrl, RequireToken(), payload.PairingId, cancellationToken);

        var bundle = new DevicePairingBundle
        {
            Version = 1,
            Username = user.Username,
            UserId = user.Id,
            SessionId = approval.SessionId,
            Token = approval.Token,
            Identity = identity,
            IssuedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        var approvedEphemeral = DevicePairingCrypto.CreateEphemeralKey();
        var encrypted = DevicePairingCrypto.Encrypt(
            approvedEphemeral.PrivateKey,
            payload.EphemeralPublicKey,
            payload.PairingId,
            ChatJson.Serialize(bundle));

        await _api.UploadDevicePairingBundleAsync(
            _session.ServerUrl,
            RequireToken(),
            payload.PairingId,
            identity.Fingerprint,
            new DevicePairingBundleRequest
            {
                EphemeralPublicKey = encrypted.EphemeralPublicKey,
                Nonce = encrypted.Nonce,
                Tag = encrypted.Tag,
                Ciphertext = encrypted.Ciphertext
            },
            cancellationToken);

        var sas = DevicePairingCrypto.DeriveSas(
            approvedEphemeral.PrivateKey,
            payload.EphemeralPublicKey,
            payload.PairingId);
        return new DevicePairingApprovalResult(sas);
    }

    /// <summary>Код сверки на новом устройстве после расшифровки конверта.</summary>
    public static string DeriveSasForNewDevice(
        DevicePairingSession pairing,
        DevicePairingEncryptedBundle bundle)
    {
        return DevicePairingCrypto.DeriveSas(
            pairing.EphemeralPrivateKey, bundle.EphemeralPublicKey, pairing.PairingId);
    }

    public async Task CompleteNewDeviceAsync(
        DevicePairingSession pairing,
        DevicePairingBundle bundle,
        CancellationToken cancellationToken = default)
    {
        bundle.Identity.Validate();
        if (string.IsNullOrWhiteSpace(bundle.Username) ||
            string.IsNullOrWhiteSpace(bundle.UserId) ||
            string.IsNullOrWhiteSpace(bundle.SessionId) ||
            string.IsNullOrWhiteSpace(bundle.Token))
        {
            throw new InvalidOperationException("Данные привязки неполные.");
        }

        ValidateTokenClaims(bundle);
        var profile = await _api.GetMeAsync(pairing.ServerUrl, bundle.Token, cancellationToken);
        if (!string.Equals(profile.Id, bundle.UserId, StringComparison.Ordinal) ||
            !string.Equals(profile.Username, bundle.Username, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                profile.Fingerprint,
                bundle.Identity.Fingerprint,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                profile.SigningPublicKey,
                bundle.Identity.SigningPublicKey,
                StringComparison.Ordinal) ||
            !string.Equals(
                profile.EncryptionPublicKey,
                bundle.Identity.EncryptionPublicKey,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Профиль на сервере не совпадает с переданными ключами. Привязка отклонена.");
        }

        await _sessionStore.SaveIdentityAsync(bundle.Username, bundle.Identity);
        await _sessionStore.SaveProfileAsync(profile);
        await _sessionStore.SaveSessionAsync(new SavedSession
        {
            Token = bundle.Token,
            ServerUrl = pairing.ServerUrl,
            Username = profile.Username,
            UserId = profile.Id,
            SessionId = bundle.SessionId
        });
        _session.SignIn(
            new AuthResponse
            {
                Token = bundle.Token,
                User = profile,
                SessionId = bundle.SessionId
            },
            bundle.Identity,
            pairing.ServerUrl);
    }

    private static void ValidateTokenClaims(DevicePairingBundle bundle)
    {
        var parts = bundle.Token.Split('.');
        if (parts.Length < 2)
        {
            throw new InvalidOperationException("Некорректный токен привязки.");
        }

        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = (payload.Length % 4) switch
        {
            2 => payload + "==",
            3 => payload + "=",
            _ => payload
        };
        using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
        var root = document.RootElement;
        var sub = root.TryGetProperty("sub", out var subElement) ? subElement.GetString() : null;
        var sid = root.TryGetProperty("sid", out var sidElement) ? sidElement.GetString() : null;
        if (!string.Equals(sub, bundle.UserId, StringComparison.Ordinal) ||
            !string.Equals(sid, bundle.SessionId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Токен привязки не соответствует сессии.");
        }
        if (root.TryGetProperty("exp", out var expElement) &&
            expElement.TryGetInt64(out var exp) &&
            exp <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            throw new InvalidOperationException("Срок действия привязки истёк.");
        }
    }

    private void EnsureCanApprove(DevicePairingQrPayload payload)
    {
        if (!_session.IsAuthenticated || _session.Identity is null || _session.User is null)
        {
            throw new InvalidOperationException("Нужно войти в аккаунт на доверенном устройстве.");
        }

        var own = AppSession.NormalizeServerUrl(_session.ServerUrl);
        var remote = AppSession.NormalizeServerUrl(payload.ServerUrl);
        if (!string.Equals(own, remote, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "QR-код относится к другому серверу. Привязка возможна только к вашему серверу.");
        }
    }

    private string RequireToken() =>
        _session.Token
        ?? throw new InvalidOperationException("Сессия не активна. Войдите заново.");
}
