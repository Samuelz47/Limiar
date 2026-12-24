using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Limiar.Server.Auth;

/// <summary>Emissor JWT HS256 (claims <c>sub</c>, <c>name</c>, <c>jti</c> e, no auth guest, <c>device_hash</c> e <c>signup_device_hash</c>), com <c>nbf</c> e <c>exp</c>.</summary>
public sealed class DevTokenIssuer(IOptions<JwtOptions> options, TimeProvider time) : ITokenIssuer
{
    public IssuedToken Issue(string userId, string displayName, string? deviceHash = null, string? signupDeviceHash = null)
    {
        var o = options.Value;
        var now = time.GetUtcNow();
        var expires = now.AddMinutes(o.AccessMinutes);
        List<Claim> claims =
        [
            new(JwtRegisteredClaimNames.Sub, userId),
            new(JwtRegisteredClaimNames.Name, displayName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        ];
        if (!string.IsNullOrEmpty(deviceHash)) claims.Add(new Claim(Hubs.HubClaims.DeviceHash, deviceHash));
        if (!string.IsNullOrEmpty(signupDeviceHash)) claims.Add(new Claim(Hubs.HubClaims.SignupDeviceHash, signupDeviceHash));
        var token = new JwtSecurityToken(
            o.Issuer, o.Audience, claims,
            notBefore: now.UtcDateTime, expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(o.SigningKey(), SecurityAlgorithms.HmacSha256));
        return new IssuedToken(userId, new JwtSecurityTokenHandler().WriteToken(token), expires.ToUnixTimeMilliseconds());
    }
}
