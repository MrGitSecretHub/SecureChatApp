using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace SecureChat.App.Services;

/// <summary>
/// Pinning TLS-сертификата сервера по отпечатку SHA-1.
/// Самоподписанный LAN-сертификат и сертификат публичного туннеля не всегда
/// попадают в доверенные корни Android/Windows — вместо этого клиент явно
/// пропускает только ожидаемый сертификат. Остальные проверяются обычным образом.
/// </summary>
public static class ServerCertificatePin
{
    /// <summary>Отпечаток базового сертификата (перенесён из SecureChat).</summary>
    public const string Thumbprint = "D51699FADDAE05F1C013BB489BC87529545DADE2";

    /// <summary>
    /// Дополнительные отпечатки для РФ-сервера и зарубежного зеркала.
    /// Заполняются при развёртывании; пустой список означает, что работает
    /// только базовый сертификат.
    /// </summary>
    public static readonly string[] AdditionalThumbprints = Array.Empty<string>();

    public static bool Validate(
        object? sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return errors == SslPolicyErrors.None;
        }

        // Наши сертификаты — принимаем всегда (в том числе при несовпадении
        // имени узла или отсутствии в системных корнях).
        var hash = certificate.GetCertHashString();
        if (string.Equals(hash, Thumbprint, StringComparison.OrdinalIgnoreCase) ||
            AdditionalThumbprints.Any(item =>
                string.Equals(item, hash, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Все остальные сертификаты — обычная проверка системы.
        return errors == SslPolicyErrors.None;
    }
}
