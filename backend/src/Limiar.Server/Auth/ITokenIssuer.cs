namespace Limiar.Server.Auth;

public sealed record IssuedToken(string UserId, string AccessToken, long AccessExpiresAtMs);

/// <summary>Emite o JWT de acesso (docs/03 §3.7: 15 min). Em M4 será usado pelo auth guest real.</summary>
public interface ITokenIssuer
{
    IssuedToken Issue(string userId, string displayName);
}
