using System.Net;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;

namespace Limiar.Server.Auth;

public enum StoreOutcome
{
    Ok, Malformed, InvalidRefresh, InvalidProof, ProofUsed, Unavailable, Banned, Deleting, GuestLimit, Conflict, AlreadyLinked, InvalidTicket, Seated,
}

public sealed record StoreSignIn(StoreOutcome Outcome, AuthTokens? Tokens = null, bool Created = false);

public sealed record StoreLink(StoreOutcome Outcome, LinkConflict? Conflict = null, string? Ticket = null, DateTimeOffset TicketExpiresAt = default);

/// <summary>
/// Entrar, vincular e trocar de conta pelo perfil da loja (03 §3.8.3 a §3.8.5). A prova é conferida com a loja <b>antes</b> de abrir
/// transação no banco, no máximo <see cref="MaxConcurrentProofs"/> por vez. A prova da Apple só fica usada quando houve efeito.
/// </summary>
public sealed class StoreAccountService(
    IEnumerable<IStoreProofVerifier> verifiers, GuestAuthService auth, PgAccountStore accounts, SwitchTickets tickets,
    Matchmaker matchmaker, ConnectionRegistry connections)
{
    public const int MaxConcurrentProofs = 16;

    private readonly Dictionary<string, IStoreProofVerifier> _verifiers = verifiers.ToDictionary(v => v.Provider, StringComparer.Ordinal);
    private readonly SemaphoreSlim _slots = new(MaxConcurrentProofs, MaxConcurrentProofs);

    public bool IsConfigured(string provider) => _verifiers.ContainsKey(provider);

    public async Task<StoreSignIn> SignInAsync(string provider, string deviceId, IPAddress? remoteIp, JsonElement proof, CancellationToken ct)
    {
        if (_verifiers[provider].Prepare(proof) is not { } verify) return new StoreSignIn(StoreOutcome.Malformed);
        using var checkedProof = await RunAsync(verify, ct);
        if (Refusal(checkedProof) is { } refused) return new StoreSignIn(refused);

        var signup = auth.NewSignup(deviceId, remoteIp, out var refresh);
        var r = await accounts.SignInWithStoreAsync(auth.StoreIdentity(provider, checkedProof.PlayerId!), signup, ct);
        if (r.Session is not { } session) return new StoreSignIn(Map(r.Status));
        checkedProof.Lease?.MarkUsed();
        return new StoreSignIn(StoreOutcome.Ok, auth.Tokens(session, refresh), r.Created);
    }

    public async Task<StoreLink> LinkAsync(string provider, Guid userId, string refreshToken, JsonElement proof, CancellationToken ct)
    {
        if (_verifiers[provider].Prepare(proof) is not { } verify) return new StoreLink(StoreOutcome.Malformed);
        // Só o JWT não basta (SEC-R222-01): ele vai na URL do WebSocket. Conferido antes de gastar uma chamada à loja, e de novo na transação.
        if (GuestAuthService.HashOf(refreshToken) is not { } key || !await accounts.IsLiveRefreshAsync(userId, key, ct))
            return new StoreLink(StoreOutcome.InvalidRefresh);
        using var checkedProof = await RunAsync(verify, ct);
        if (Refusal(checkedProof) is { } refused) return new StoreLink(refused);

        var store = auth.StoreIdentity(provider, checkedProof.PlayerId!);
        var r = await accounts.LinkAsync(userId, key, store, ct);
        if (r.Status == AccountStatus.Ok)
        {
            checkedProof.Lease?.MarkUsed();
            return new StoreLink(StoreOutcome.Ok);
        }
        if (r.Conflict is not { } conflict) return new StoreLink(Map(r.Status));
        var (ticket, expires) = tickets.Issue(userId, conflict.SavedUser, store);
        checkedProof.Lease?.MarkUsed();
        return new StoreLink(StoreOutcome.Conflict, conflict, ticket, expires);
    }

    public async Task<StoreSignIn> SwitchAsync(Guid userId, string ticketText, string refreshToken, CancellationToken ct)
    {
        if (GuestAuthService.HashOf(refreshToken) is not { } key || !await accounts.IsLiveRefreshAsync(userId, key, ct))
            return new StoreSignIn(StoreOutcome.InvalidRefresh);
        if (tickets.Take(ticketText, userId) is not { } ticket) return new StoreSignIn(StoreOutcome.InvalidTicket);

        var keep = true; // devolve o ticket, a menos que a troca tenha acontecido ou não possa mais acontecer
        try
        {
            var user = userId.ToString("D");
            await matchmaker.CancelAsync(user); // quem está na fila sentaria depois de sair da conta
            if (matchmaker.Registry.TryGetSeat(user, out _)) return new StoreSignIn(StoreOutcome.Seated);
            await matchmaker.ReturnOrphanEscrowAsync(user); // P-417: escrow de uma mesa que não existe mais não prende a conta

            var refresh = GuestAuthService.NewRefreshToken();
            var r = await accounts.SwitchAsync(userId, key, ticket.To, ticket.Store, GuestAuthService.Sha256(refresh), auth.RefreshLifetime, ct);
            keep = r.Status is AccountStatus.Seated or AccountStatus.InvalidRefresh;
            if (r.Session is not { } session) return new StoreSignIn(Map(r.Status));
            connections.Drop(user);
            return new StoreSignIn(StoreOutcome.Ok, auth.Tokens(session, refresh));
        }
        finally
        {
            if (keep) tickets.Return(ticketText, ticket);
        }
    }

    private async Task<StoreProof> RunAsync(Func<CancellationToken, Task<StoreProof>> verify, CancellationToken ct)
    {
        if (!await _slots.WaitAsync(0, ct)) return StoreProof.Unavailable;
        try { return await verify(ct); }
        finally { _slots.Release(); }
    }

    private static StoreOutcome? Refusal(StoreProof proof) => proof.Verdict switch
    {
        ProofVerdict.Valid => null,
        ProofVerdict.Used => StoreOutcome.ProofUsed,
        ProofVerdict.Unavailable => StoreOutcome.Unavailable,
        _ => StoreOutcome.InvalidProof,
    };

    private static StoreOutcome Map(AccountStatus status) => status switch
    {
        AccountStatus.Banned => StoreOutcome.Banned,
        AccountStatus.Deleting => StoreOutcome.Deleting,
        AccountStatus.IpLimit => StoreOutcome.GuestLimit,
        AccountStatus.AlreadyLinked => StoreOutcome.AlreadyLinked,
        AccountStatus.Seated => StoreOutcome.Seated,
        AccountStatus.Stale => StoreOutcome.InvalidTicket,
        AccountStatus.InvalidRefresh => StoreOutcome.InvalidRefresh,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}
