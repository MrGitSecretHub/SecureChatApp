using System.Net.Http;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SecureChat.App.Services;

/// <summary>
/// Pinning TLS-сертификата сервера. Основная проверка — SHA-256 отпечаток
/// SubjectPublicKeyInfo (SPKI). Старый SHA-1 thumbprint оставлен как
/// переходный fallback для совместимости с уже выпущенными сертификатами.
/// Backup-пины позволяют заранее подготовить ротацию сертификата.
/// </summary>
public static class ServerCertificatePin
{
    /// <summary>Отпечаток текущего LAN-сертификата (CN=SecureChat LAN server).</summary>
    public const string Thumbprint = "D51699FADDAE05F1C013BB489BC87529545DADE2";

    /// <summary>SHA-256 отпечаток SPKI текущего сертификата (основной пин).</summary>
    public const string SpkiSha256 = "255CCF79BD8250A330A19AADE794DDAB98652DEBA83C2927AC7C9F242768BECD";

    /// <summary>Дополнительные SPKI-пины следующего сертификата на время ротации.</summary>
    private static readonly string[] BackupSpkiSha256 = Array.Empty<string>();

    public static readonly string[] AdditionalThumbprints = Array.Empty<string>();

    public static bool Validate(
        object? sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            if (errors != SslPolicyErrors.None)
            {
                CrashLog.Security("tls", $"certificate_rejected errors={errors}");
            }

            return errors == SslPolicyErrors.None;
        }

        var spkiHash = GetSpkiSha256(certificate);
        if (spkiHash is not null &&
            (string.Equals(spkiHash, SpkiSha256, StringComparison.OrdinalIgnoreCase) ||
             BackupSpkiSha256.Any(pin =>
                 string.Equals(pin, spkiHash, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        // Переходный fallback: текущий SHA-1 thumbprint для совместимости.
        var thumbprint = certificate.GetCertHashString();
        if (string.Equals(thumbprint, Thumbprint, StringComparison.OrdinalIgnoreCase) ||
            AdditionalThumbprints.Any(item =>
                string.Equals(item, thumbprint, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Все остальные сертификаты — обычная проверка системы.
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        var certSha256 = certificate is X509Certificate2 certificate2
            ? certificate2.GetCertHashString(HashAlgorithmName.SHA256)
            : certificate.GetCertHashString();
        CrashLog.Security(
            "tls",
            $"certificate_rejected errors={errors} spki={spkiHash ?? "unknown"} cert_sha256={certSha256}");
        return false;
    }


    /// <summary>
    /// Подключает ClientWebSocket с той же проверкой сертификата по SPKI/thumbprint,
    /// что и основной API-клиент. Используется для self-hosted ntfy.
    /// </summary>
    public static async Task ConnectWebSocketAsync(
        ClientWebSocket socket,
        Uri uri,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(uri);
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false
        };
        handler.SslOptions.RemoteCertificateValidationCallback = Validate;
        using var invoker = new HttpMessageInvoker(handler);
        await socket.ConnectAsync(uri, invoker, cancellationToken);
    }

    private static string? GetSpkiSha256(X509Certificate? certificate)
    {
        if (certificate is not X509Certificate2 certificate2)
        {
            return null;
        }

        try
        {
            var spki = certificate2.PublicKey.ExportSubjectPublicKeyInfo();
            return Convert.ToHexString(SHA256.HashData(spki));
        }
        catch
        {
            return null;
        }
    }
}
