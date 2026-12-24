namespace Limiar.Server.Auth;

public sealed record IssuedToken(string UserId, string AccessToken, long AccessExpiresAtMs);

/// <summary>Emite o JWT de acesso (docs/03 §3.7: 15 min). Usado pelo auth guest (M4-T3), pelo <c>/dev/token</c> e pelo <c>Limiar.MintToken</c>.</summary>
public interface ITokenIssuer
{
    /// <param name="deviceHash">Hex do aparelho da sessão (claim <c>device_hash</c>, exclusão do matchmaking); só o auth guest manda.</param>
    /// <param name="signupDeviceHash">Hex do aparelho do cadastro (claim <c>signup_device_hash</c>, 03 §3.8.5).</param>
    IssuedToken Issue(string userId, string displayName, string? deviceHash = null, string? signupDeviceHash = null);
}
