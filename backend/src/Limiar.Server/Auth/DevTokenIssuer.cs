using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Auth;

/// <summary>Emissor JWT HS256 (claims <c>sub</c>, <c>name</c>, <c>jti</c>). Usado pelo endpoint de dev até o auth guest (M4).</summary>
public sealed class DevTokenIssuer(IOptions<JwtOptions> options, TimeProvider time) : ITokenIssuer
{
    public IssuedToken Issue(string userId, string displayName)
    {
        var o = options.Value;
        var now = time.GetUtcNow();
        var expires = now.AddMinutes(o.AccessMinutes);
        var token = new JwtSecurityToken(
            o.Issuer, o.Audience,
            [
                new Claim(JwtRegisteredClaimNames.Sub, userId),
                new Claim(JwtRegisteredClaimNames.Name, displayName),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            ],
            notBefore: now.UtcDateTime, expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(o.SigningKey(), SecurityAlgorithms.HmacSha256));
        return new IssuedToken(userId, new JwtSecurityTokenHandler().WriteToken(token), expires.ToUnixTimeMilliseconds());
    }
}
