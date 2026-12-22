using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using SecureChat.Server.Data;

namespace SecureChat.Server.Services;

public sealed class JwtTokenService
{
    private readonly JwtSettings _settings;

    public JwtTokenService(JwtSettings settings) => _settings = settings;

    /// <summary>
    /// Создаёт JWT пользователя. Если передан sessionId, добавляет claim "sid"
    /// с идентификатором серверной сессии (UserSessions.Id).
    /// </summary>
    public string CreateToken(UserRecord user, string? sessionId = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Username),
            new("username", user.Username),
            new(JwtClaims.TokenVersionClaim, user.TokenVersion.ToString(
                System.Globalization.CultureInfo.InvariantCulture))
        };
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            claims.Add(new Claim(JwtClaims.SessionIdClaim, sessionId.Trim()));
        }

        return CreateTokenCore(claims);
    }

    private string CreateTokenCore(IEnumerable<Claim> claims)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(_settings.KeyBytes),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddDays(30),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
