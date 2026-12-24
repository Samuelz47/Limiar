using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Limiar.Server.Auth;

/// <summary>
/// Prova do Google Play Games (03 §3.8.1): troca o código de uso único pela credencial do servidor e pergunta ao Google de quem é o
/// token <b>neste</b> jogo. Código, token e segredo ficam só na memória do pedido; o log leva só o código de erro.
/// </summary>
public sealed partial class GooglePlayGamesVerifier(StoreHttp http, GoogleGamesOptions options, ILogger<GooglePlayGamesVerifier> log)
    : IStoreProofVerifier
{
    private const int MaxResponseBytes = 64 * 1024;
    private static readonly Uri TokenUrl = new("https://oauth2.googleapis.com/token");
    private readonly Uri _verifyUrl = new($"https://games.googleapis.com/games/v1/applications/{options.GamesApplicationId}/verify");

    public string Provider => "google";

    internal sealed record Proof(string AuthCode);

    public Func<CancellationToken, Task<StoreProof>>? Prepare(JsonElement proof) =>
        StrictJson.Read<Proof>(proof) is { } p && AuthCodeFormat().IsMatch(p.AuthCode) ? ct => VerifyAsync(p.AuthCode, ct) : null;

    private async Task<StoreProof> VerifyAsync(string authCode, CancellationToken ct)
    {
        try
        {
            var (verdict, token) = await ExchangeAsync(authCode, ct);
            return token is null ? new StoreProof(verdict) : await ReadPlayerAsync(token, ct);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException)
        {
            UnexpectedAnswer(log, "resposta ilegível");
            return StoreProof.Unavailable;
        }
    }

    private async Task<(ProofVerdict Verdict, string? Token)> ExchangeAsync(string authCode, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = authCode,
                ["client_id"] = options.WebClientId,
                ["client_secret"] = options.WebClientSecret,
                ["redirect_uri"] = "",
                ["grant_type"] = "authorization_code",
            }),
        };
        using var response = await http.SendAsync(request, MaxResponseBytes, ct);
        if (response is null) return (ProofVerdict.Unavailable, null);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if (response.StatusCode == HttpStatusCode.OK && Text(json, "access_token") is { Length: > 0 } token) return (ProofVerdict.Valid, token);
        var error = Text(json, "error");
        if (error == "invalid_grant") return (ProofVerdict.Invalid, null); // falso, vencido, já usado ou de outro client id
        // Qualquer outra recusa é da nossa credencial ou configuração (invalid_client, redirect_uri_mismatch…).
        UnexpectedAnswer(log, error is not null && ErrorFormat().IsMatch(error) ? error : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return (ProofVerdict.Unavailable, null);
    }

    private async Task<StoreProof> ReadPlayerAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _verifyUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, MaxResponseBytes, ct);
        if (response is null) return StoreProof.Unavailable;
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                break;
            case HttpStatusCode.Forbidden:
                Forbidden(log);
                return StoreProof.Invalid;
            case HttpStatusCode.Unauthorized or HttpStatusCode.NotFound:
                return StoreProof.Invalid;
            default:
                UnexpectedAnswer(log, "verify " + (int)response.StatusCode);
                return StoreProof.Unavailable;
        }
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return Text(json, "player_id") is { } player && PlayerIdFormat().IsMatch(player) ? new StoreProof(ProofVerdict.Valid, player) : StoreProof.Invalid;
    }

    private static string? Text(JsonDocument json, string name) =>
        json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    [GeneratedRegex(@"^[\x21-\x7E]{1,512}\z")]
    private static partial Regex AuthCodeFormat();

    [GeneratedRegex(@"^[\x21-\x7E]{1,255}\z")]
    private static partial Regex PlayerIdFormat();

    [GeneratedRegex(@"^[a-z_]{1,40}\z")]
    private static partial Regex ErrorFormat();

    [LoggerMessage(EventId = 4711, EventName = "GoogleGamesUnexpected", Level = LogLevel.Error,
        Message = "Play Games: o Google recusou a credencial do servidor ou respondeu fora do esperado ({Reason}); confira Auth:Google")]
    private static partial void UnexpectedAnswer(ILogger logger, string reason);

    [LoggerMessage(EventId = 4712, EventName = "GoogleGamesForbidden", Level = LogLevel.Error,
        Message = "Play Games: applications.verify respondeu 403; prova de outro jogo ou Auth:Google:GamesApplicationId errado")]
    private static partial void Forbidden(ILogger logger);
}
