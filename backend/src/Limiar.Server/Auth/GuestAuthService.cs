using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Matchmaking;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Auth;

/// <summary>Resposta de <c>/api/auth/guest</c> e <c>/api/auth/refresh</c> (03 §3.7). <c>accessExpiresAt</c> em epoch ms UTC.</summary>
public sealed record AuthTokens(string UserId, string AccessToken, long AccessExpiresAt, string RefreshToken);

public enum AuthOutcome { Ok, GuestLimit, InvalidRefresh, Banned }

public sealed record AuthResult(AuthOutcome Outcome, AuthTokens? Tokens = null);

/// <summary>
/// Regras do auth guest (03 §3.7, 04 A4, 02 §7) por cima do <see cref="IAuthStore"/>: hashes com pepper, nome gerado,
/// refresh do CSPRNG (só o SHA-256 vai ao banco) e o access JWT de 15 min com <c>device_hash</c>.
/// </summary>
public sealed class GuestAuthService(
    IAuthStore store,
    ITokenIssuer issuer,
    IOptions<GuestAuthOptions> options,
    EconomyConfig economy,
    ILogger<GuestAuthService> logger)
{
    private readonly GuestAuthOptions _o = options.Value;
    private readonly byte[] _pepper = options.Value.PepperBytes();

    public async Task<AuthResult> CreateGuestAsync(string deviceId, IPAddress? remoteIp, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceId);
        var deviceHash = PepperedHash(deviceId);
        var (ipKey, netKey) = IpKeys(remoteIp);
        var refresh = NewRefreshToken();

        var result = await store.CreateGuestAsync(new GuestSignup(
            deviceHash,
            PepperedHash(ipKey),
            netKey is null ? null : PepperedHash(netKey),
            DisplayNames.Generate(),
            economy.SignupBonus,
            _o.MaxGuestsPerIp,
            TimeSpan.FromHours(_o.GuestIpWindowHours),
            Sha256(refresh),
            TimeSpan.FromDays(_o.RefreshDays)), ct);

        if (result.Status == GuestSignupStatus.IpLimitReached) return new AuthResult(AuthOutcome.GuestLimit);
        return new AuthResult(AuthOutcome.Ok, Tokens(result.UserId, result.DisplayName, deviceHash, refresh));
    }

    public async Task<AuthResult> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        if (!TryDecodeRefresh(refreshToken, out var raw)) return new AuthResult(AuthOutcome.InvalidRefresh);
        var next = NewRefreshToken();
        var r = await store.RotateRefreshAsync(SHA256.HashData(raw), Sha256(next), TimeSpan.FromDays(_o.RefreshDays), ct);
        if (r.Status is RefreshStatus.ReuseDetected or RefreshStatus.Banned)
            // Sinal de segurança (roubo de refresh ou conta banida). Só o userId: token nunca vai para o log (04 A6).
            logger.LogWarning("auth: refresh {Status} para {UserId}; {Revoked} refresh revogados", r.Status, r.UserId, r.RevokedCount);
        else if (r.InReuseWindow)
            // D-053: repetição da rotação dentro de 60 s (resposta perdida ou pedido duplo). O sucessor intocado foi trocado.
            logger.LogInformation("auth: refresh repetido na janela de tolerância para {UserId}; sucessor trocado", r.UserId);
        return r.Status switch
        {
            RefreshStatus.Rotated => new AuthResult(AuthOutcome.Ok, Tokens(r.UserId, r.DisplayName!, r.DeviceHash!, next)),
            RefreshStatus.Banned => new AuthResult(AuthOutcome.Banned),
            _ => new AuthResult(AuthOutcome.InvalidRefresh), // desconhecido, vencido ou reuso (a família já caiu)
        };
    }

    private AuthTokens Tokens(Guid userId, string displayName, byte[] deviceHash, string refresh)
    {
        var id = userId.ToString();
        var access = issuer.Issue(id, displayName, Convert.ToHexStringLower(deviceHash));
        return new AuthTokens(id, access.AccessToken, access.AccessExpiresAtMs, refresh);
    }

    /// <summary>03 §5: SHA-256(valor ‖ pepper).</summary>
    private byte[] PepperedHash(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var buffer = new byte[bytes.Length + _pepper.Length];
        bytes.CopyTo(buffer, 0);
        _pepper.CopyTo(buffer, bytes.Length);
        return SHA256.HashData(buffer);
    }

    /// <summary>
    /// Chave do limite por IP e da rede (03 §3.7). IPv4 (e mapeado em IPv6): o próprio IP e o /24. IPv6: o /64 nos dois
    /// (um cliente recebe um /64 inteiro; contar por endereço deixaria trocar de IP a cada pedido). Sem IP: um balde
    /// único "unknown" (restritivo), o que não acontece atrás do proxy.
    /// </summary>
    internal static (string Ip, string? Network) IpKeys(IPAddress? ip)
    {
        if (ip is null) return ("unknown", null);
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var network = NetworkPrefix.Of(ip.ToString());
        return ip.AddressFamily == AddressFamily.InterNetworkV6 && network is not null
            ? (network, network)
            : ("v4:" + ip, network);
    }

    private static string NewRefreshToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static byte[] Sha256(string refreshToken) => SHA256.HashData(Base64Url.DecodeFromChars(refreshToken));

    private static bool TryDecodeRefresh(string? token, out byte[] raw)
    {
        raw = [];
        if (token is not { Length: 43 }) return false; // base64url sem padding de 32 bytes
        var buffer = new byte[32];
        if (Base64Url.DecodeFromChars(token, buffer, out var consumed, out var written) != System.Buffers.OperationStatus.Done
            || consumed != 43 || written != 32)
            return false;
        raw = buffer;
        return true;
    }
}

/// <summary>Nome gerado (03 §5: <c>Adjetivo_Animal_123</c>, ≤ 20 caracteres). PT-BR, sem acento (a fonte de pixel), todos os animais no masculino para o adjetivo concordar.</summary>
public static class DisplayNames
{
    private static readonly string[] Adjectives =
    [
        "Veloz", "Feliz", "Audaz", "Gentil", "Sutil", "Leve", "Forte", "Nobre", "Firme", "Alegre",
        "Valente", "Sagaz", "Tenaz", "Capaz", "Breve", "Livre", "Doce", "Agil", "Calmo", "Serio",
    ];

    private static readonly string[] Animals =
    [
        "Lobo", "Corvo", "Lince", "Tatu", "Urso", "Cervo", "Tigre", "Panda", "Quati", "Jabuti",
        "Tucano", "Mico", "Grilo", "Gato", "Touro", "Galo", "Sapo", "Morcego", "Pombo", "Polvo",
    ];

    public const int MaxLength = 20;

    public static string Generate() =>
        Format(RandomNumberGenerator.GetInt32(Adjectives.Length), RandomNumberGenerator.GetInt32(Animals.Length), NewNumber());

    /// <summary>
    /// O nome saiu deste gerador (M4-T35)? Confere pelas listas: só acrescente palavras a elas. Tirar uma faria a mesa trocar
    /// o nome das contas que já a usam (<c>SeatNames</c>).
    /// </summary>
    public static bool IsGenerated(string? name) =>
        name?.Split('_') is [var adjective, var animal, [>= '1' and <= '9', >= '0' and <= '9', >= '0' and <= '9']]
        && Adjectives.Contains(adjective) && Animals.Contains(animal);

    /// <summary>Mesmo adjetivo e animal, número sorteado de novo (nome já em uso na mesa).</summary>
    internal static string WithNewNumber(string generated) => $"{generated[..generated.LastIndexOf('_')]}_{NewNumber()}";

    /// <summary>Nome deste formato derivado de um hash (≥ 6 bytes): determinístico.</summary>
    internal static string FromHash(ReadOnlySpan<byte> hash) => Format(
        BitConverter.ToUInt16(hash) % Adjectives.Length,
        BitConverter.ToUInt16(hash[2..]) % Animals.Length,
        100 + BitConverter.ToUInt16(hash[4..]) % 900);

    private static string Format(int adjective, int animal, int number) => $"{Adjectives[adjective]}_{Animals[animal]}_{number}";

    private static int NewNumber() => RandomNumberGenerator.GetInt32(100, 1000);

    internal static IEnumerable<string> AllAdjectives => Adjectives;
    internal static IEnumerable<string> AllAnimals => Animals;
}
