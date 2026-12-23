using System.Security.Claims;

namespace SecureChat.Server.Services;

/// <summary>Чтение нестандартных claim'ов JWT с учётом inbound-маппинга обработчиков.</summary>
public static class JwtClaims
{
    public const string SessionIdClaim = "sid";
    public const string TokenVersionClaim = "token_version";

    /// <summary>
    /// Возвращает идентификатор серверной сессии (claim "sid"). JwtSecurityTokenHandler
    /// может смапить "sid" в URI-тип, поэтому проверяем все варианты имени.
    /// </summary>
    public static string? GetSessionId(ClaimsPrincipal? principal)
    {
        if (principal is null)
        {
            return null;
        }

        foreach (var claim in principal.Claims)
        {
            if (string.IsNullOrWhiteSpace(claim.Value))
            {
                continue;
            }

            if (string.Equals(claim.Type, SessionIdClaim, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(claim.Type, ClaimTypes.Sid, StringComparison.OrdinalIgnoreCase) ||
                claim.Type.EndsWith("/sid", StringComparison.OrdinalIgnoreCase))
            {
                return claim.Value;
            }
        }

        return null;
    }
}
