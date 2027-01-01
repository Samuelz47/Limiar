using System.Globalization;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Persistence;

/// <summary>
/// Desfecho da entrada do grupo. <c>Refusal</c> nulo: todos debitados, e <c>Balances</c> tem o saldo de cada conta depois. Com
/// recusa, nada foi gravado.
/// </summary>
public sealed record GroupBuyInResult(PrivateEntryRefusal? Refusal, IReadOnlyDictionary<Guid, long> Balances)
{
    internal static GroupBuyInResult Refused(PrivateEntryRefusal refusal) => new(refusal, new Dictionary<Guid, long>());
}

/// <summary>Entrada do grupo na partida privada (03 §3.12.3): todos pagam, ou ninguém.</summary>
public sealed partial class LedgerService
{
    /// <summary>Chave do buy-in de uma pessoa do grupo; o estorno dela é <c>revert:{chave}</c>, como no buy-in público.</summary>
    public static string PrivateBuyInKey(PrivateStart start, int seat)
    {
        ArgumentNullException.ThrowIfNull(start);
        return $"buyin:{start.TableId}:{seat.ToString(CultureInfo.InvariantCulture)}:{start.StartId:D}";
    }

    /// <summary>
    /// Debita <paramref name="amount"/> de cada pessoa e cria o escrow de cada assento (a posição em
    /// <see cref="PrivateStart.Players"/>) numa transação só. Recusa: nada gravado, nem o que a conferência gravou.
    /// <para>
    /// Travas: as chaves de todos, por assento, <b>antes</b> de consultar qualquer uma; <c>users</c> por id; os assentos;
    /// <c>wallets</c> por <c>user_id</c>. Uma chave já usada recusa o grupo inteiro: é o que um estorno que chegou antes deixa, e
    /// por isso o estorno por assento basta (03 §3.12.2). <b>Não repita depois de uma falha sem resposta</b>: a repetição acharia
    /// as próprias chaves e responderia recusa com o débito feito. Quem chama estorna cada assento.
    /// </para>
    /// </summary>
    public async Task<GroupBuyInResult> BuyInGroupAsync(PrivateStart start, RoomTier tier, long amount, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        ArgumentOutOfRangeException.ThrowIfZero(start.Players.Count);
        Guid[] accounts = [.. start.Players.Select(p => p.Account)];
        if (accounts.Distinct().Count() != accounts.Length) return GroupBuyInResult.Refused(PrivateEntryRefusal.Group);
        string[] keys = [.. accounts.Select((_, seat) => PrivateBuyInKey(start, seat))];
        foreach (var key in keys) CheckKey(RevertPrefix + key);

        try
        {
            return await RunAsync(keys[0], async (c, tx, ct) =>
            {
                for (var seat = 1; seat < keys.Length; seat++) await AdvisoryLockAsync(c, tx, keys[seat], ct);
                foreach (var key in keys)
                    if (await FindOpAsync(c, tx, key, ct) is not null) return GroupBuyInResult.Refused(PrivateEntryRefusal.Group);

                var active = await LockActiveAsync(c, tx, accounts, ct);
                for (var seat = 0; seat < accounts.Length; seat++) await LockSeatForBuyInAsync(c, tx, start.TableId, seat, ct);
                var balances = await LockWalletsAsync(c, tx, accounts, ct);

                await using (var seated = Cmd(c, tx, "SELECT 1 FROM table_escrow WHERE table_id = $1 OR user_id = ANY ($2) LIMIT 1",
                    Text(start.TableId), Uuids(accounts)))
                {
                    if (await seated.ExecuteScalarAsync(ct) is not null) return GroupBuyInResult.Refused(PrivateEntryRefusal.Group);
                }

                await tx.SaveAsync("entry", ct);
                var refusal = First(await _gate.CheckStartAsync(c, tx, start, ct), accounts, active, balances, amount);
                if (refusal is not null)
                {
                    await tx.RollbackAsync("entry", ct); // a conferência pode ter gravado o registro de quem entrou
                    return GroupBuyInResult.Refused(refusal);
                }

                for (var seat = 0; seat < accounts.Length; seat++)
                {
                    var owner = LedgerOwner.User(accounts[seat]);
                    var after = await MoveAsync(c, tx, owner, tier, -amount, "table_buyin", start.TableId, keys[seat], ct);
                    await ExecAsync(c, tx, """
                        INSERT INTO table_escrow (table_id, seat, owner_type, user_id, tier, stack, hand_number)
                        VALUES ($1, $2, $3, $4, $5, $6, 0)
                        """, ct, Text(start.TableId), Small(seat), Text(owner.Type), Uuid(owner.UserId), Tier(tier), Big(amount));
                    balances[accounts[seat]] = after;
                    await InsertOpAsync(c, tx, keys[seat], new OpContent("buyin", owner, tier, start.TableId, seat, amount), after, ct);
                }
                return new GroupBuyInResult(null, balances);
            }, ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return GroupBuyInResult.Refused(PrivateEntryRefusal.Group); // o banco recusou a gravação: nada ficou
        }
    }

    /// <summary>
    /// A recusa que vale (03 §3.12.3): a do grupo; senão a da primeira pessoa na ordem da sala, com o saldo por último em cada uma.
    /// </summary>
    private static PrivateEntryRefusal? First(
        PrivateEntryRefusal? gate, Guid[] accounts, HashSet<Guid> active, Dictionary<Guid, long> balances, long amount)
    {
        if (gate is { Account: null }) return gate;
        foreach (var account in accounts)
        {
            if (!active.Contains(account)) return new PrivateEntryRefusal(account, PrivateEntryCodes.EntryNotAllowed);
            if (gate?.Account == account) return gate;
            if (!balances.TryGetValue(account, out var balance) || balance < amount)
                return new PrivateEntryRefusal(account, PrivateEntryCodes.InsufficientBalance);
        }
        return gate is null ? null : PrivateEntryRefusal.Group; // a conferência recusou uma conta que não está no grupo
    }

    /// <summary>As contas ativas, todas travadas por <c>id</c> crescente (<see cref="PgSql.LockActiveAsync"/> para o grupo).</summary>
    private static async Task<HashSet<Guid>> LockActiveAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid[] accounts, CancellationToken ct)
    {
        await using var cmd = Cmd(c, tx, "SELECT id, status = 'active' FROM users WHERE id = ANY ($1) ORDER BY id FOR SHARE", Uuids(accounts));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var active = new HashSet<Guid>();
        while (await r.ReadAsync(ct))
            if (r.GetBoolean(1)) active.Add(r.GetGuid(0));
        return active;
    }

    private static async Task<Dictionary<Guid, long>> LockWalletsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid[] accounts, CancellationToken ct)
    {
        await using var cmd = Cmd(c, tx, "SELECT user_id, balance FROM wallets WHERE user_id = ANY ($1) ORDER BY user_id FOR UPDATE", Uuids(accounts));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var balances = new Dictionary<Guid, long>();
        while (await r.ReadAsync(ct)) balances[r.GetGuid(0)] = r.GetInt64(1);
        return balances;
    }

    private static NpgsqlParameter Uuids(Guid[] v) => new() { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid, Value = v };
}
