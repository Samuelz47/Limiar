using System.Data;
using System.Globalization;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Persistence;

/// <summary>Dono de um escrow ou de uma operação: um usuário (carteira) ou um bot (banca do tier, 02 §6).</summary>
public readonly record struct LedgerOwner(Guid? UserId)
{
    public static LedgerOwner User(Guid userId) => new(userId);
    public static LedgerOwner Bot { get; } = new(null);
    public bool IsBot => UserId is null;
    internal string Type => IsBot ? "bot" : "user";
}

/// <summary>Desfecho de uma operação do <see cref="LedgerService"/>.</summary>
public enum LedgerStatus
{
    Ok,
    InsufficientBalance,
    AlreadySeated,
    NotSeated,
    InvalidAmount,
    /// <summary>Recusa da mesa gravada na chave por um estorno (<see cref="LedgerResult.RefusalCode"/>).</summary>
    Refused,
}

/// <summary>
/// Resultado de uma operação. <c>Balance</c>: saldo do dono depois (bot: banca). <c>Replayed</c>: a chave já existia e
/// nada mudou agora (03 §5 regra 5). Replay de outro conteúdo ou de outra conta: <c>InvalidAmount</c> com saldo 0.
/// </summary>
/// <c>Account</c>: a conta cujo saldo é <c>Balance</c>, quando é de usuário (cache de saldo do servidor).
public sealed record LedgerResult(LedgerStatus Status, long Balance, bool Replayed = false, string? RefusalCode = null, Guid? Account = null)
{
    public bool Ok => Status == LedgerStatus.Ok;
}

/// <summary>Escrow de um assento (<c>table_escrow</c>).</summary>
public sealed record LedgerEscrow(string TableId, int Seat, RoomTier Tier, LedgerOwner Owner, long Stack, long HandNumber);

/// <summary>Os dois lados da <c>INV-02-LEDGER</c> de uma mesa, lidos numa consulta só (03 §5 regra 6).</summary>
public readonly record struct LedgerTableAudit(long LedgerNet, long EscrowTotal);

/// <summary>Resultado do crash recovery (03 §5 regra 4, LED-05).</summary>
public sealed record LedgerRecoveryReport(int Refunded, long ToWallets, long ToHouse, int Skipped);

/// <summary>
/// Ledger de fichas no PostgreSQL (03 §5, D-051). Cada operação é uma transação só, com
/// <c>pg_advisory_xact_lock</c> da chave: carteira/banca, lançamento (<c>chip_ledger</c>/<c>house_ledger</c>,
/// <c>UNIQUE</c> na chave), escrow e <c>wallet_operations</c> (conteúdo, conta e desfecho da chave) mudam juntos.
/// Todas as checagens vêm antes da 1ª escrita: falha não grava nada e a mesma chave pode ser tentada de novo.
/// Ordem de travas (03 §5 regra 5): chave da operação → chave <c>revert:</c> (só nos estornos) → <c>users</c> do jogador
/// (<c>FOR SHARE</c>, só no buy-in e na recompra: 03 §3.8.6) → assento → carteira/banca. Quem já tem a conta nunca espera um assento.
/// O estorno toma a chave <b>original</b> primeiro, como a operação que ele desfaz, então espera um commit dela em voo
/// (P-137). O assento é a linha do escrow; no buy-in, que ainda não a tem, é uma trava consultiva do assento
/// (<see cref="LockSeatForBuyInAsync"/>, P-581). O fim de mão trava várias linhas, sempre do menor assento para o maior.
/// <para>
/// Timeout curto (SEC-M4L-01): cada operação com chave tem <see cref="OperationTimeout"/> no total (abrir a conexão,
/// esperar a trava da chave, as instruções e o commit; padrão 5 s, contra os 30 s do Npgsql), e cada leitura avulsa
/// o mesmo valor como <c>CommandTimeout</c>. Estourou: <see cref="OperationCanceledException"/> (ou
/// <see cref="NpgsqlException"/>) e a transação não é gravada; quem chama repete com a mesma chave ou põe o assento
/// em quarentena (o Matchmaker faz isso fora do laço dele).
/// </para>
/// </summary>
public sealed partial class LedgerService(NpgsqlDataSource dataSource, TimeSpan? operationTimeout = null, IPrivateEntryGate? privateGate = null)
{
    public const int MaxKeyLength = 100;
    public const string RevertPrefix = "revert:";

    /// <summary>Teto padrão de uma operação (SEC-M4L-01).</summary>
    public static readonly TimeSpan DefaultOperationTimeout = TimeSpan.FromSeconds(5);

    private readonly NpgsqlDataSource _ds = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <summary>Conferência de toda ficha que entra em mesa privada (03 §3.12.3). Sem ela, a entrada e a recompra privadas são recusadas.</summary>
    private readonly IPrivateEntryGate _gate = privateGate ?? ClosedPrivateEntryGate.Instance;

    /// <summary>Teto de cada operação (ver o resumo da classe).</summary>
    public TimeSpan OperationTimeout { get; } = operationTimeout is { } t && t > TimeSpan.Zero ? t : DefaultOperationTimeout;

    private int CommandTimeoutSeconds => Math.Max(1, (int)Math.Ceiling(OperationTimeout.TotalSeconds));

    /// <summary>Comando avulso (fora de transação) com o timeout curto.</summary>
    private NpgsqlCommand Read(string sql)
    {
        var cmd = _ds.CreateCommand(sql);
        cmd.CommandTimeout = CommandTimeoutSeconds;
        return cmd;
    }

    // ------------------------------------------------------------------ leituras

    public async Task<long> GetBalanceAsync(Guid userId, CancellationToken ct = default)
    {
        await using var cmd = Read("SELECT balance FROM wallets WHERE user_id = $1");
        cmd.Parameters.Add(Uuid(userId));
        return await cmd.ExecuteScalarAsync(ct) is long b ? b : 0;
    }

    public async Task<long> GetHouseBalanceAsync(RoomTier tier, CancellationToken ct = default)
    {
        await using var cmd = Read("SELECT balance FROM house_accounts WHERE tier = $1");
        cmd.Parameters.Add(new NpgsqlParameter<RoomTier> { TypedValue = tier });
        return await cmd.ExecuteScalarAsync(ct) is long b ? b : 0;
    }

    public async Task<LedgerEscrow?> GetEscrowAsync(string tableId, int seat, CancellationToken ct = default)
    {
        var list = await ReadEscrowAsync("WHERE table_id = $1 AND seat = $2", ct, Text(tableId), Small(seat));
        return list.Count == 0 ? null : list[0];
    }

    public async Task<LedgerEscrow?> FindEscrowByUserAsync(Guid userId, CancellationToken ct = default)
    {
        var list = await ReadEscrowAsync("WHERE user_id = $1", ct, Uuid(userId));
        return list.Count == 0 ? null : list[0];
    }

    public Task<List<LedgerEscrow>> ListEscrowAsync(CancellationToken ct = default) =>
        ReadEscrowAsync("ORDER BY table_id, seat", ct);

    /// <summary>
    /// Fichas que entraram na mesa pelo ledger: débitos de buy-in e recompra − estornos − cash-outs (inclui
    /// <c>crash_refund</c>), de carteiras (<c>chip_ledger</c>) e bancas (<c>house_ledger</c>), com <c>ref_id = tableId</c>.
    /// </summary>
    public async Task<long> GetTableNetAsync(string tableId, CancellationToken ct = default) =>
        (await AuditTableAsync(tableId, ct)).LedgerNet;

    /// <summary><c>INV-02-LEDGER</c>: ledger da mesa e Σ escrow da mesa numa consulta só (<c>ix_ledger_ref</c>, SEC-T8-08 d).</summary>
    public async Task<LedgerTableAudit> AuditTableAsync(string tableId, CancellationToken ct = default)
    {
        await using var cmd = Read("""
            SELECT
              (SELECT COALESCE(-SUM(delta), 0) FROM chip_ledger
                 WHERE ref_id = $1 AND reason IN ('table_buyin', 'table_cashout', 'crash_refund'))::bigint
            + (SELECT COALESCE(-SUM(delta), 0) FROM house_ledger WHERE ref_id = $1)::bigint,
              (SELECT COALESCE(SUM(stack), 0) FROM table_escrow WHERE table_id = $1)::bigint
            """);
        cmd.Parameters.Add(Text(tableId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new LedgerTableAudit(r.GetInt64(0), r.GetInt64(1));
    }

    /// <summary>
    /// O id de mesa já aparece no banco (SEC-M4L-02)? Escrow, <c>wallet_operations</c> ou lançamento com
    /// <c>ref_id = tableId</c>. O id só é único dentro do processo; reaproveitá-lo depois de um reinício repetiria as chaves
    /// de cash-out e de bot (que levam o id) e transformaria uma operação nova em replay sem efeito.
    /// </summary>
    public async Task<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableId);
        await using var cmd = Read("""
            SELECT EXISTS (SELECT 1 FROM table_escrow WHERE table_id = $1)
                OR EXISTS (SELECT 1 FROM wallet_operations WHERE table_id = $1)
                OR EXISTS (SELECT 1 FROM chip_ledger WHERE ref_id = $1)
                OR EXISTS (SELECT 1 FROM house_ledger WHERE ref_id = $1)
            """);
        cmd.Parameters.Add(Text(tableId));
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // ------------------------------------------------------------------ operações com chave

    /// <summary>Buy-in (03 §4 passo 3, §5 regra 1): debita a carteira (ou a banca) e cria o escrow com <c>stack = amount</c>.</summary>
    public Task<LedgerResult> BuyInAsync(
        string tableId, int seat, RoomTier tier, LedgerOwner owner, long amount, string key, CancellationToken ct = default)
    {
        CheckKey(key);
        var op = new OpContent("buyin", owner, tier, tableId, seat, amount);
        return RunAsync(key, async (c, tx, ct) =>
        {
            if (await FindOpAsync(c, tx, key, ct) is { } done) return Replay(done, op, null);
            // Conta suspensa, saindo ou excluída não tem débito novo (03 §3.8.6): como uma conta que não existe.
            if (owner.UserId is { } payer && !await PgSql.LockActiveAsync(c, tx, payer, ct)) return Fail(LedgerStatus.InsufficientBalance, 0);
            await LockSeatForBuyInAsync(c, tx, tableId, seat, ct); // antes da conta (P-581)
            var balance = await LockAccountAsync(c, tx, owner, tier, ct);
            if (amount <= 0) return Fail(LedgerStatus.InvalidAmount, balance ?? 0);

            // Com o assento e a conta travados, nenhum outro buy-in grava este assento nem outro escrow deste usuário: o que esta
            // leitura não vê não aparece até o INSERT, que por isso nunca espera a linha de outra transação.
            await using (var seated = Cmd(c, tx,
                "SELECT 1 FROM table_escrow WHERE (table_id = $1 AND seat = $2) OR (user_id IS NOT NULL AND user_id = $3) LIMIT 1",
                Text(tableId), Small(seat), Uuid(owner.UserId)))
            {
                if (await seated.ExecuteScalarAsync(ct) is not null) return Fail(LedgerStatus.AlreadySeated, balance ?? 0);
            }
            if (!owner.IsBot && (balance is null || balance < amount))
                return new LedgerResult(LedgerStatus.InsufficientBalance, balance ?? 0, Account: owner.UserId);

            var after = await MoveAsync(c, tx, owner, tier, -amount, owner.IsBot ? "bot_buyin" : "table_buyin", tableId, key, ct);
            await ExecAsync(c, tx, """
                INSERT INTO table_escrow (table_id, seat, owner_type, user_id, tier, stack, hand_number)
                VALUES ($1, $2, $3, $4, $5, $6, 0)
                """, ct, Text(tableId), Small(seat), Text(owner.Type), Uuid(owner.UserId), Tier(tier), Big(amount));
            await InsertOpAsync(c, tx, key, op, after, ct);
            return new LedgerResult(LedgerStatus.Ok, after, Account: owner.UserId);
        }, ct);
    }

    /// <summary>
    /// Recompra (01 §8, 02 §6): debita o dono do escrow e soma ao stack. <paramref name="privateTable"/>: passa pela conferência da
    /// mesa privada (03 §3.12.3) com tudo travado; a recusa dela volta em <see cref="LedgerResult.RefusalCode"/> e não fica na chave.
    /// </summary>
    public Task<LedgerResult> TopUpAsync(
        string tableId, int seat, long amount, string key, CancellationToken ct = default, bool privateTable = false)
    {
        CheckKey(key);
        return RunAsync(key, async (c, tx, ct) =>
        {
            // users antes do escrow (03 §5.1): o dono sai de uma leitura sem trava e é conferido de novo depois dela.
            var seated = (await ReadEscrowAsync(c, tx, "WHERE table_id = $1 AND seat = $2", ct, Text(tableId), Small(seat))).FirstOrDefault();
            var active = seated?.Owner.UserId is not { } payer || await PgSql.LockActiveAsync(c, tx, payer, ct);
            var e = await LockEscrowAsync(c, tx, tableId, seat, ct);
            if (await FindOpAsync(c, tx, key, ct) is { } done) return Replay(done, TopUpContent(tableId, seat, amount), e);
            if (e is null || e.Owner != seated?.Owner) return Fail(LedgerStatus.NotSeated, 0);
            if (!active)
                return privateTable
                    ? new LedgerResult(LedgerStatus.Refused, 0, RefusalCode: PrivateEntryCodes.EntryNotAllowed)
                    : Fail(LedgerStatus.InsufficientBalance, 0);
            var balance = await LockAccountAsync(c, tx, e.Owner, e.Tier, ct) ?? 0;
            if (amount <= 0) return Fail(LedgerStatus.InvalidAmount, balance);
            if (privateTable && (e.Owner.UserId is not { } player
                    ? new PrivateEntryRefusal(null, PrivateEntryCodes.EntryNotAllowed) // bot não recompra na mesa privada (03 §3.12.6)
                    : await _gate.CheckRebuyAsync(c, tx, tableId, player, amount, ct)) is { } refusal)
            {
                var code = refusal.Code == PrivateEntryCodes.StartFailed ? PrivateEntryCodes.EntryNotAllowed : refusal.Code;
                return new LedgerResult(LedgerStatus.Refused, balance, RefusalCode: code, Account: e.Owner.UserId);
            }
            if (!e.Owner.IsBot && balance < amount) return new LedgerResult(LedgerStatus.InsufficientBalance, balance, Account: e.Owner.UserId);

            var after = await MoveAsync(c, tx, e.Owner, e.Tier, -amount, e.Owner.IsBot ? "bot_rebuy" : "table_buyin", tableId, key, ct);
            await ExecAsync(c, tx, "UPDATE table_escrow SET stack = stack + $3, updated_at = now() WHERE table_id = $1 AND seat = $2",
                ct, Text(tableId), Small(seat), Big(amount));
            await InsertOpAsync(c, tx, key, new OpContent("topup", e.Owner, e.Tier, tableId, seat, amount), after, ct);
            return new LedgerResult(LedgerStatus.Ok, after, Account: e.Owner.UserId);
        }, ct);
    }

    /// <summary>Desfecho gravado da recompra com esta chave, sem efeito; <c>null</c> se a chave nunca foi usada.</summary>
    public async Task<LedgerResult?> FindTopUpAsync(string tableId, int seat, long amount, string key, CancellationToken ct = default)
    {
        CheckKey(key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OperationTimeout);
        ct = timeout.Token;
        await using var c = await _ds.OpenConnectionAsync(ct);
        if (await FindOpAsync(c, null, key, ct) is not { } done) return null;
        var e = (await ReadEscrowAsync(c, null, "WHERE table_id = $1 AND seat = $2", ct, Text(tableId), Small(seat))).FirstOrDefault();
        return Replay(done, TopUpContent(tableId, seat, amount), e);
    }

    /// <summary>
    /// Desfaz uma recompra que a mesa recusou: tira do escrow, devolve ao dono e grava <paramref name="refusalCode"/> na
    /// chave original, tudo na mesma transação (03 §5 regra 5, C2). A chave do estorno é <c>revert:{key}</c>.
    /// </summary>
    public Task<LedgerResult> RevertTopUpAsync(
        string tableId, int seat, long amount, string key, string refusalCode, CancellationToken ct = default)
    {
        CheckKey(RevertPrefix + key);
        CheckRefusal(refusalCode);
        var revertKey = RevertPrefix + key;
        return RunAsync(key, async (c, tx, ct) =>
        {
            await AdvisoryLockAsync(c, tx, revertKey, ct); // a chave original já está travada pelo RunAsync
            var e = await LockEscrowAsync(c, tx, tableId, seat, ct);
            var content = new OpContent("revert", e?.Owner ?? default, e?.Tier ?? default, tableId, seat, amount);
            if (await FindOpAsync(c, tx, revertKey, ct) is { } done) return Replay(done, content, e, checkAccount: false);

            // Só se desfaz um débito feito com este mesmo conteúdo, desta conta, e ainda não estornado.
            if (await FindOpAsync(c, tx, key, ct) is not { } debit
                || !Matches(debit, TopUpContent(tableId, seat, amount), e) || debit.Outcome is not null)
                return Fail(LedgerStatus.InvalidAmount, 0);
            if (e is null) return Fail(LedgerStatus.NotSeated, 0);
            if (e.Stack < amount) return Fail(LedgerStatus.InvalidAmount, 0);

            var after = await MoveAsync(c, tx, e.Owner, e.Tier, amount, e.Owner.IsBot ? "bot_cashout" : "table_cashout", tableId, revertKey, ct);
            await ExecAsync(c, tx, "UPDATE table_escrow SET stack = stack - $3, updated_at = now() WHERE table_id = $1 AND seat = $2",
                ct, Text(tableId), Small(seat), Big(amount));
            await ExecAsync(c, tx,
                "UPDATE wallet_operations SET outcome = $2, balance_after = $3, updated_at = now() WHERE idempotency_key = $1",
                ct, Text(key), Text(refusalCode), Big(after));
            await InsertOpAsync(c, tx, revertKey, content with { Owner = e.Owner, Tier = e.Tier }, after, ct);
            return new LedgerResult(LedgerStatus.Ok, after, Account: e.Owner.UserId);
        }, ct);
    }

    /// <summary>
    /// Cash-out (03 §5 regra 3): apaga o escrow e credita <paramref name="amount"/> (≤ stack) ao dono. Valor 0 apaga sem
    /// lançamento (o ledger não aceita delta 0), mas a chave fica gravada.
    /// </summary>
    public Task<LedgerResult> CashOutAsync(string tableId, int seat, long amount, string key, CancellationToken ct = default)
    {
        CheckKey(key);
        return RunAsync(key, async (c, tx, ct) =>
        {
            var e = await LockEscrowAsync(c, tx, tableId, seat, ct);
            var content = new OpContent("cashout", e?.Owner ?? default, e?.Tier ?? default, tableId, seat, amount);
            if (await FindOpAsync(c, tx, key, ct) is { } done) return Replay(done, content, e, checkAccount: false);
            if (e is null) return Fail(LedgerStatus.NotSeated, 0);
            // A mesa só tira fichas do stack (fold/forfeit): cash-out acima do escrow criaria fichas (regra de ouro 6).
            var balance = await LockAccountAsync(c, tx, e.Owner, e.Tier, ct) ?? 0;
            if (amount < 0 || amount > e.Stack) return Fail(LedgerStatus.InvalidAmount, balance);

            return await PayOutAsync(c, tx, e, amount, balance, key, content, ct);
        }, ct);
    }

    /// <summary>
    /// Desfaz um buy-in que não pôs ninguém na mesa (P-137, SEC-FX-02): cash-out do escrow que ele criou, com a chave
    /// <c>revert:{key}</c>. Toma antes a trava da chave original, então um buy-in com o commit em voo termina primeiro e o
    /// estorno vê o escrow dele.
    /// <para>
    /// Se o buy-in não gravou nada, grava <paramref name="refusalCode"/> na chave original (<c>outcome</c>, saldo intacto) e
    /// volta <c>NotSeated</c>: um buy-in que ainda chegue com ela devolve essa recusa, sem débito nem escrow. Só paga o escrow
    /// do dono deste buy-in, inteiro (stack diferente do buy-in: <c>InvalidAmount</c>, sem efeito); chave usada com outro conteúdo ou já recusada: <c>NotSeated</c>, sem efeito.
    /// </para>
    /// </summary>
    public Task<LedgerResult> RevertBuyInAsync(
        string tableId, int seat, RoomTier tier, LedgerOwner owner, long amount, string key, string refusalCode, CancellationToken ct = default)
    {
        var revertKey = RevertPrefix + key;
        CheckKey(revertKey);
        CheckRefusal(refusalCode);
        var buyIn = new OpContent("buyin", owner, tier, tableId, seat, amount);
        return RunAsync(key, async (c, tx, ct) =>
        {
            await AdvisoryLockAsync(c, tx, revertKey, ct); // a chave original já está travada pelo RunAsync
            var content = new OpContent("cashout", owner, tier, tableId, seat, amount);
            if (await FindOpAsync(c, tx, revertKey, ct) is { } done) return Replay(done, content, null);
            if (await FindOpAsync(c, tx, key, ct) is not { } debit)
            {
                // Sem conta não há o que recusar: o buy-in dela nunca debita. Valor inválido também não.
                if (amount > 0 && await ReadBalanceAsync(c, tx, owner, tier, ct) is { } current)
                    await InsertOpAsync(c, tx, key, buyIn, current, ct, refusalCode);
                return Fail(LedgerStatus.NotSeated, 0);
            }
            if (!Matches(debit, buyIn, null) || debit.Outcome is not null) return Fail(LedgerStatus.NotSeated, 0);

            var e = await LockEscrowAsync(c, tx, tableId, seat, ct);
            if (e is null || e.Owner != owner) return Fail(LedgerStatus.NotSeated, 0); // já pago por outra chave
            var balance = await LockAccountAsync(c, tx, e.Owner, e.Tier, ct) ?? 0;
            // Ninguém jogou com este escrow, então ele ainda é o buy-in inteiro. Diferente disso é bug: não paga pela metade.
            if (amount != e.Stack) return Fail(LedgerStatus.InvalidAmount, balance);
            return await PayOutAsync(c, tx, e, amount, balance, revertKey, content, ct);
        }, ct);
    }

    /// <summary>Paga o escrow já travado: crédito ao dono (0 não lança), apaga o escrow e grava a chave.</summary>
    private static async Task<LedgerResult> PayOutAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, LedgerEscrow e, long amount, long balance, string key, OpContent content, CancellationToken ct)
    {
        var after = amount == 0
            ? balance
            : await MoveAsync(c, tx, e.Owner, e.Tier, amount, e.Owner.IsBot ? "bot_cashout" : "table_cashout", e.TableId, key, ct);
        await ExecAsync(c, tx, "DELETE FROM table_escrow WHERE table_id = $1 AND seat = $2", ct, Text(e.TableId), Small(e.Seat));
        await InsertOpAsync(c, tx, key, content with { Owner = e.Owner, Tier = e.Tier }, after, ct);
        return new LedgerResult(LedgerStatus.Ok, after, Account: e.Owner.UserId);
    }

    // ------------------------------------------------------------------ escrow por mão e recuperação

    /// <summary>
    /// Fim de mão (03 §5 regra 2): grava o stack de cada assento com escrow numa instrução só, só onde
    /// <c>hand_number &lt; handNumber</c>. Devolve quantos mudaram.
    /// </summary>
    public Task<int> PersistHandAsync(
        string tableId, long handNumber, IReadOnlyList<(int Seat, long Stack)> stacks, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        return PersistHandAsync(tableId, handNumber, [.. stacks.Select(s => (s.Seat, s.Stack, (long?)null))], ct);
    }

    /// <summary>
    /// Fim de mão com linhas delta (P-146, SEC-R112-01): <c>BaseHand</c> <c>null</c> grava o stack (absoluto, onde
    /// <c>hand_number &lt; handNumber</c>); preenchido, soma <c>Stack</c> ao stack gravado só onde
    /// <c>hand_number = BaseHand</c> (assento retido: o débito incerto que o escrow pode ter continua lá e comuta com o
    /// estorno <c>stack − débito</c>). Tudo numa instrução: ou a mão inteira grava, ou nada (o <c>CHECK (stack &gt;= 0)</c>
    /// recusa um delta que deixaria o escrow negativo). Cada assento casa com no máximo uma linha.
    /// <para>
    /// As linhas são travadas do menor assento para o maior (P-581), seja qual for a ordem de <paramref name="stacks"/> ou o plano:
    /// o <c>UPDATE</c> só alcança um assento depois que <c>locked</c> o devolve, e ela trava em ordem.
    /// </para>
    /// </summary>
    public async Task<int> PersistHandAsync(
        string tableId, long handNumber, IReadOnlyList<(int Seat, long Stack, long? BaseHand)> stacks, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stacks);
        if (stacks.Count == 0) return 0;
        foreach (var s in stacks)
            if (s.BaseHand is null) ArgumentOutOfRangeException.ThrowIfNegative(s.Stack);
        await using var cmd = Read("""
            WITH locked AS MATERIALIZED (
              SELECT seat FROM table_escrow WHERE table_id = $1 AND seat = ANY ($3::smallint[]) ORDER BY seat FOR UPDATE)
            UPDATE table_escrow e
               SET stack = CASE WHEN v.base_hand IS NULL THEN v.stack ELSE e.stack + v.stack END,
                   hand_number = $2, updated_at = now()
            FROM unnest($3::smallint[], $4::bigint[], $5::bigint[]) AS v(seat, stack, base_hand)
              JOIN locked ON locked.seat = v.seat
            WHERE e.table_id = $1 AND e.seat = v.seat
              AND CASE WHEN v.base_hand IS NULL THEN e.hand_number < $2
                       ELSE e.hand_number = v.base_hand AND v.base_hand < $2 END
            """);
        cmd.Parameters.Add(Text(tableId));
        cmd.Parameters.Add(Big(handNumber));
        cmd.Parameters.Add(new NpgsqlParameter<short[]> { TypedValue = [.. stacks.Select(s => checked((short)s.Seat))] });
        cmd.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = [.. stacks.Select(s => s.Stack)] });
        cmd.Parameters.Add(new NpgsqlParameter<long?[]> { TypedValue = [.. stacks.Select(s => s.BaseHand)], NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Bigint });
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Devolve o escrow que um processo morto deixou (P-402, 03 §5 regra 4): paga o <c>stack</c> <b>lido sob a trava</b> e apaga
    /// o escrow (SEC-R187-01, P-418), então uma mudança depois da leitura de quem chama não perde nem cria fichas. Só o escrow de
    /// <paramref name="owner"/>; outro dono ou nenhum escrow: <c>NotSeated</c>, sem efeito. Grava como cash-out comum. Repetir a
    /// chave devolve o desfecho gravado, qualquer que seja o valor pago.
    /// </summary>
    public Task<LedgerResult> RefundOrphanEscrowAsync(string tableId, int seat, LedgerOwner owner, string key, CancellationToken ct = default)
    {
        CheckKey(key);
        return RunAsync(key, async (c, tx, ct) =>
        {
            var e = await LockEscrowAsync(c, tx, tableId, seat, ct);
            if (await FindOpAsync(c, tx, key, ct) is { } done)
                return Replay(done, new OpContent("cashout", owner, default, tableId, seat, done.Amount), null);
            if (e is null || e.Owner != owner) return Fail(LedgerStatus.NotSeated, 0);
            var balance = await LockAccountAsync(c, tx, e.Owner, e.Tier, ct) ?? 0;
            return await PayOutAsync(c, tx, e, e.Stack, balance, key, new OpContent("cashout", e.Owner, e.Tier, tableId, seat, e.Stack), ct);
        }, ct);
    }

    /// <summary>
    /// Espera as escritas no escrow que um processo morto deixou em andamento no banco (P-437, SEC-R192-01): o <c>LOCK</c> só é
    /// concedido quando toda transação que já escreveu, ou está escrevendo, em <c>table_escrow</c> terminou. Sem isso, um fim de mão
    /// ainda executando teria um assento pago pelo stack antigo e outro pelo novo. A transação é só dela e termina logo: a trava não
    /// pode continuar durante as devoluções, que escrevem na mesma tabela por outras conexões.
    /// <para>
    /// <c>false</c>: uma escrita não terminou em <see cref="OperationTimeout"/>; nada mudou no banco. O <c>lock_timeout</c> vale só
    /// nesta transação (<c>set_config</c> local = <c>SET LOCAL</c>). Só no boot, com o servidor sem mesas, e <b>antes</b> de
    /// qualquer listagem do escrow.
    /// </para>
    /// </summary>
    public async Task<bool> WaitForEscrowWritersAsync(CancellationToken ct = default)
    {
        // O prazo é do banco; este teto maior só cobre o banco que não responde nem ao lock_timeout.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OperationTimeout * 2);
        try
        {
            await using var c = await _ds.OpenConnectionAsync(timeout.Token);
            await using var tx = await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, timeout.Token);
            var ms = Math.Max(1, (long)OperationTimeout.TotalMilliseconds); // 0 desligaria o prazo
            await ExecAsync(c, tx, "SELECT set_config('lock_timeout', $1, true)", timeout.Token,
                Text(ms.ToString(CultureInfo.InvariantCulture)));
            await ExecAsync(c, tx, "LOCK TABLE table_escrow IN SHARE ROW EXCLUSIVE MODE", timeout.Token);
            await tx.RollbackAsync(timeout.Token); // nada a gravar: só solta a trava
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// Vezes que o crash recovery tenta cada escrow que muda entre a leitura e a trava (P-418). Uma releitura basta para o
    /// commit em voo na queda; o limite existe para uma linha que não para de mudar não prender o boot.
    /// </summary>
    public const int RecoveryAttemptsPerEscrow = 5;

    /// <summary>
    /// Crash recovery (03 §5 regra 4, LED-05): cada escrow restante volta ao dono pelo <c>stack</c> persistido, lido sob a trava
    /// (<c>crash_refund</c>), um por transação, com a chave <c>crash:{tableId}:{seat}:{handNumber}:{userId|bot}</c>.
    /// Rodar de novo não credita duas vezes. Só pode rodar com o servidor sem mesas (no boot), depois de
    /// <see cref="WaitForEscrowWritersAsync"/>.
    /// <para>
    /// O escrow que mudou de mão (ou de dono) entre a listagem e a trava, porque o commit de um fim de mão estava em voo na queda,
    /// é tentado de novo com o que a trava leu (P-418), até <see cref="RecoveryAttemptsPerEscrow"/> vezes. <c>Skipped</c> conta o
    /// que já não existia e o que esgotou as tentativas (este continua no banco).
    /// </para>
    /// <para>
    /// <paramref name="onTableDone"/> (P-256) é esperado logo depois da última tentativa de cada mesa e antes da primeira da mesa
    /// seguinte: é onde o boot confere o ledger da mesa. Uma devolução que falha lança dali mesmo, sem chamá-lo para a mesa dela.
    /// </para>
    /// </summary>
    public async Task<LedgerRecoveryReport> RecoverEscrowAsync(Func<string, Task>? onTableDone = null, CancellationToken ct = default)
    {
        int refunded = 0, skipped = 0;
        long toWallets = 0, toHouse = 0;
        var rows = await ListEscrowAsync(ct); // por mesa e assento: os assentos de uma mesa vêm juntos
        for (var i = 0; i < rows.Count; i++)
        {
            LedgerEscrow? row = rows[i];
            LedgerEscrow? paid = null;
            for (var attempt = 1; paid is null && row is not null && attempt <= RecoveryAttemptsPerEscrow; attempt++)
                (paid, row) = await RecoverRowAsync(row, ct);
            if (paid is null) skipped++;
            else
            {
                refunded++;
                if (paid.Owner.IsBot) toHouse += paid.Stack; else toWallets += paid.Stack;
            }
            var table = rows[i].TableId;
            if (onTableDone is not null && (i == rows.Count - 1 || rows[i + 1].TableId != table))
                await onTableDone(table);
        }
        return new LedgerRecoveryReport(refunded, toWallets, toHouse, skipped);
    }

    /// <summary>
    /// Uma tentativa de devolver <paramref name="row"/>: o que foi pago ou, se o escrow mudou, como ele está agora (para tentar de
    /// novo com a chave certa). Os dois nulos: não há o que tentar.
    /// </summary>
    private Task<(LedgerEscrow? Paid, LedgerEscrow? Changed)> RecoverRowAsync(LedgerEscrow row, CancellationToken outer)
    {
        var key = $"crash:{row.TableId}:{row.Seat}:{row.HandNumber}:{(row.Owner.IsBot ? "bot" : row.Owner.UserId!.Value.ToString("D"))}";
        return RunAsync<(LedgerEscrow?, LedgerEscrow?)>(key, async (c, tx, ct) =>
        {
            var e = await LockEscrowAsync(c, tx, row.TableId, row.Seat, ct); // espera o commit em voo que mexe na linha
            if (e is null) return (null, null); // já recuperado
            if (e.Owner != row.Owner || e.HandNumber != row.HandNumber) return (null, e);
            if (await FindOpAsync(c, tx, key, ct) is not null) return (null, null); // não acontece: chave e DELETE na mesma transação
            var balance = await LockAccountAsync(c, tx, e.Owner, e.Tier, ct) ?? 0;
            var after = e.Stack == 0 ? balance : await MoveAsync(c, tx, e.Owner, e.Tier, e.Stack, "crash_refund", e.TableId, key, ct);
            await ExecAsync(c, tx, "DELETE FROM table_escrow WHERE table_id = $1 AND seat = $2", ct, Text(e.TableId), Small(e.Seat));
            await InsertOpAsync(c, tx, key, new OpContent("crash", e.Owner, e.Tier, e.TableId, e.Seat, e.Stack), after, ct);
            return (e, null);
        }, outer);
    }

    // ------------------------------------------------------------------ internos

    private sealed record OpRow(
        string Kind, string OwnerType, Guid? UserId, RoomTier Tier, string TableId, int Seat, long Amount, long BalanceAfter, string? Outcome);

    /// <summary>Conteúdo a que a chave fica presa. <c>Owner</c>/<c>Tier</c> só contam no buy-in (nos outros vêm do escrow).</summary>
    private sealed record OpContent(string Kind, LedgerOwner Owner, RoomTier Tier, string TableId, int Seat, long Amount);

    private static OpContent TopUpContent(string tableId, int seat, long amount) => new("topup", default, default, tableId, seat, amount);

    /// <summary>
    /// A chave gravada bate com o pedido? Mesmo tipo, mesa, assento e valor (buy-in: também dono e tier). Recompra
    /// (<paramref name="checkAccount"/>): o dono atual do escrow, se houver, tem de ser a conta gravada (SEC-T8-08 a).
    /// </summary>
    private static bool Matches(OpRow done, OpContent want, LedgerEscrow? escrow, bool checkAccount = true)
    {
        if (done.Kind != want.Kind || done.TableId != want.TableId || done.Seat != want.Seat || done.Amount != want.Amount)
            return false;
        if (want.Kind == "buyin")
            return done.UserId == want.Owner.UserId && done.OwnerType == want.Owner.Type && done.Tier == want.Tier;
        return !checkAccount || escrow is null || (done.UserId == escrow.Owner.UserId && done.OwnerType == escrow.Owner.Type);
    }

    private static LedgerResult Replay(OpRow done, OpContent want, LedgerEscrow? escrow, bool checkAccount = true)
    {
        if (!Matches(done, want, escrow, checkAccount))
            return new LedgerResult(LedgerStatus.InvalidAmount, 0, Replayed: true); // sem saldo: pode ser de outra conta (SEC-T8-08 b)
        return done.Outcome is null
            ? new LedgerResult(LedgerStatus.Ok, done.BalanceAfter, Replayed: true)
            : new LedgerResult(LedgerStatus.Refused, done.BalanceAfter, Replayed: true, done.Outcome);
    }

    private static LedgerResult Fail(LedgerStatus status, long balance) => new(status, balance);

    private static void CheckKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > MaxKeyLength)
            throw new ArgumentException($"idempotency_key com mais de {MaxKeyLength} caracteres.", nameof(key));
    }

    private static void CheckRefusal(string refusalCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refusalCode);
        if (refusalCode.Length > 32) throw new ArgumentException("Código de recusa com mais de 32 caracteres.", nameof(refusalCode));
    }

    /// <summary>
    /// Transação com a chave travada (<c>pg_advisory_xact_lock</c>): duas chamadas com a mesma chave ao mesmo tempo
    /// viram 1 efeito + 1 replay. Deadlock/serialização: tenta de novo (até 3 vezes). Assento ou usuário ocupado por
    /// outra transação ao mesmo tempo (UNIQUE do escrow) vira <c>AlreadySeated</c>; chave já lançada no ledger por outra
    /// operação (UNIQUE do lançamento) vira <c>InvalidAmount</c> marcado como replay, sem efeito.
    /// </summary>
    private async Task<T> RunAsync<T>(
        string key, Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task<T>> body, CancellationToken outer)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Timeout curto da operação inteira (SEC-M4L-01): conexão, trava da chave, instruções e commit.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(outer);
            timeout.CancelAfter(OperationTimeout);
            var ct = timeout.Token;
            await using var c = await _ds.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            try
            {
                await AdvisoryLockAsync(c, tx, key, ct);
                var result = await body(c, tx, ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch (PostgresException ex) when (attempt < 3 && ex.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
            {
                await tx.RollbackAsync(CancellationToken.None);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                                                && ex.ConstraintName is "table_escrow_pkey" or "ux_escrow_user"
                                                && typeof(T) == typeof(LedgerResult))
            {
                await tx.RollbackAsync(CancellationToken.None);
                return (T)(object)Fail(LedgerStatus.AlreadySeated, 0);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation
                                                && ex.ConstraintName is "chip_ledger_idempotency_key_key" or "house_ledger_idempotency_key_key"
                                                && typeof(T) == typeof(LedgerResult))
            {
                // A chave já foi lançada por outra operação fora da carteira de mesa (ex.: cadastro, loja): conflito, sem efeito.
                await tx.RollbackAsync(CancellationToken.None);
                return (T)(object)new LedgerResult(LedgerStatus.InvalidAmount, 0, Replayed: true);
            }
        }
    }

    private static async Task AdvisoryLockAsync(NpgsqlConnection c, NpgsqlTransaction tx, string key, CancellationToken ct) =>
        await ExecAsync(c, tx, "SELECT pg_advisory_xact_lock(hashtextextended($1, 0))", ct, Text(key));

    private static async Task<OpRow?> FindOpAsync(NpgsqlConnection c, NpgsqlTransaction? tx, string key, CancellationToken ct)
    {
        await using var cmd = Cmd(c, tx, """
            SELECT kind, owner_type, user_id, tier, table_id, seat, amount, balance_after, outcome
            FROM wallet_operations WHERE idempotency_key = $1
            """, Text(key));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new OpRow(
            r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetFieldValue<RoomTier>(3),
            r.GetString(4), r.GetInt16(5), r.GetInt64(6), r.GetInt64(7), r.IsDBNull(8) ? null : r.GetString(8));
    }

    private static async Task InsertOpAsync(NpgsqlConnection c, NpgsqlTransaction tx, string key, OpContent op, long after, CancellationToken ct,
        string? outcome = null) =>
        await ExecAsync(c, tx, """
            INSERT INTO wallet_operations (idempotency_key, kind, owner_type, user_id, tier, table_id, seat, amount, balance_after, outcome)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
            """, ct, Text(key), Text(op.Kind), Text(op.Owner.Type), Uuid(op.Owner.UserId), Tier(op.Tier),
            Text(op.TableId), Small(op.Seat), Big(op.Amount), Big(after),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)outcome ?? DBNull.Value });

    /// <summary>
    /// Trava do assento no buy-in (P-581), que ainda não tem a linha do escrow para travar: dois buy-ins no mesmo assento passam
    /// um de cada vez, e o segundo espera <b>sem</b> a conta na mão. Só o buy-in a toma, uma por transação; as outras operações
    /// travam a linha. Colisão do hash só serializa dois assentos à toa.
    /// </summary>
    private static async Task LockSeatForBuyInAsync(NpgsqlConnection c, NpgsqlTransaction tx, string tableId, int seat, CancellationToken ct) =>
        await ExecAsync(c, tx, "SELECT pg_advisory_xact_lock($1, hashtext($2))", ct,
            new NpgsqlParameter<int> { TypedValue = PgSql.SeatLockSpace }, Text($"{tableId}:{seat.ToString(CultureInfo.InvariantCulture)}"));

    private static async Task<LedgerEscrow?> LockEscrowAsync(NpgsqlConnection c, NpgsqlTransaction tx, string tableId, int seat, CancellationToken ct) =>
        (await ReadEscrowAsync(c, tx, "WHERE table_id = $1 AND seat = $2 FOR UPDATE", ct, Text(tableId), Small(seat))).FirstOrDefault();

    /// <summary>
    /// Trava a carteira (usuário) ou a banca do tier (bot; cria a linha com 0 se não existir) e devolve o saldo.
    /// Usuário sem carteira: <c>null</c> (sem conta, não pode ser debitado).
    /// </summary>
    private static async Task<long?> LockAccountAsync(NpgsqlConnection c, NpgsqlTransaction tx, LedgerOwner owner, RoomTier tier, CancellationToken ct)
    {
        if (owner.IsBot)
        {
            await ExecAsync(c, tx, "INSERT INTO house_accounts (tier, balance) VALUES ($1, 0) ON CONFLICT (tier) DO NOTHING", ct, Tier(tier));
            await using var h = Cmd(c, tx, "SELECT balance FROM house_accounts WHERE tier = $1 FOR UPDATE", Tier(tier));
            return (long)(await h.ExecuteScalarAsync(ct))!;
        }
        await using var w = Cmd(c, tx, "SELECT balance FROM wallets WHERE user_id = $1 FOR UPDATE", Uuid(owner.UserId));
        return await w.ExecuteScalarAsync(ct) is long b ? b : null;
    }

    /// <summary>Saldo sem trava, só para registrar; usuário sem carteira: <c>null</c>; banca ainda sem linha: 0.</summary>
    private static async Task<long?> ReadBalanceAsync(NpgsqlConnection c, NpgsqlTransaction tx, LedgerOwner owner, RoomTier tier, CancellationToken ct)
    {
        await using var cmd = owner.IsBot
            ? Cmd(c, tx, "SELECT balance FROM house_accounts WHERE tier = $1", Tier(tier))
            : Cmd(c, tx, "SELECT balance FROM wallets WHERE user_id = $1", Uuid(owner.UserId));
        return await cmd.ExecuteScalarAsync(ct) is long b ? b : owner.IsBot ? 0 : null;
    }

    /// <summary>Move <paramref name="delta"/> na carteira (com <c>chip_ledger</c>) ou na banca (com <c>house_ledger</c>). Crédito de usuário abate a dívida.</summary>
    private static async Task<long> MoveAsync(
        NpgsqlConnection c, NpgsqlTransaction tx, LedgerOwner owner, RoomTier tier, long delta, string reason, string refId,
        string key, CancellationToken ct)
    {
        if (owner.IsBot)
        {
            await using var h = Cmd(c, tx, "UPDATE house_accounts SET balance = balance + $2 WHERE tier = $1 RETURNING balance", Tier(tier), Big(delta));
            var after = (long)(await h.ExecuteScalarAsync(ct))!;
            await ExecAsync(c, tx, """
                INSERT INTO house_ledger (tier, delta, balance_after, reason, ref_id, idempotency_key)
                VALUES ($1, $2, $3, $4, $5, $6)
                """, ct, Tier(tier), Big(delta), Big(after), Text(reason), Text(refId), Text(key));
            return after;
        }
        else
        {
            await using var w = Cmd(c, tx,
                "UPDATE wallets SET balance = balance + $2, updated_at = now() WHERE user_id = $1 RETURNING balance",
                Uuid(owner.UserId), Big(delta));
            var after = await w.ExecuteScalarAsync(ct) is long b
                ? b
                : throw new InvalidOperationException($"Carteira inexistente para {owner.UserId}.");
            // SEC-M4L-07 (b): o motivo vai como parâmetro tipado (enum ledger_reason), nunca interpolado no SQL.
            await ExecAsync(c, tx, """
                INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
                VALUES ($1, $2, $3, $4, $5, $6)
                """, ct, Uuid(owner.UserId), Big(delta), Big(after), Reason(UserReason(reason)), Text(refId), Text(key));
            return delta > 0 ? await PgSql.SettleDebtAsync(c, tx, owner.UserId!.Value, key, ct) : after; // 03 §3.9.8
        }
    }

    private async Task<List<LedgerEscrow>> ReadEscrowAsync(string where, CancellationToken ct, params NpgsqlParameter[] args)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OperationTimeout);
        ct = timeout.Token;
        await using var c = await _ds.OpenConnectionAsync(ct);
        return await ReadEscrowAsync(c, null, where, ct, args);
    }

    private static async Task<List<LedgerEscrow>> ReadEscrowAsync(
        NpgsqlConnection c, NpgsqlTransaction? tx, string where, CancellationToken ct, params NpgsqlParameter[] args)
    {
        await using var cmd = Cmd(c, tx, $"SELECT table_id, seat, tier, user_id, stack, hand_number FROM table_escrow {where}", args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<LedgerEscrow>();
        while (await r.ReadAsync(ct))
            list.Add(new LedgerEscrow(r.GetString(0), r.GetInt16(1), r.GetFieldValue<RoomTier>(2),
                new LedgerOwner(r.IsDBNull(3) ? null : r.GetGuid(3)), r.GetInt64(4), r.GetInt64(5)));
        return list;
    }

    private static NpgsqlCommand Cmd(NpgsqlConnection c, NpgsqlTransaction? tx, string sql, params NpgsqlParameter[] args)
    {
        var cmd = new NpgsqlCommand(sql, c, tx);
        cmd.Parameters.AddRange(args);
        return cmd;
    }

    private static async Task ExecAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, CancellationToken ct, params NpgsqlParameter[] args)
    {
        await using var cmd = Cmd(c, tx, sql, args);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlParameter Text(string v) => new() { NpgsqlDbType = NpgsqlDbType.Varchar, Value = v };
    private static NpgsqlParameter Small(int v) => new() { NpgsqlDbType = NpgsqlDbType.Smallint, Value = checked((short)v) };
    private static NpgsqlParameter Big(long v) => new() { NpgsqlDbType = NpgsqlDbType.Bigint, Value = v };
    private static NpgsqlParameter Uuid(Guid? v) => new() { NpgsqlDbType = NpgsqlDbType.Uuid, Value = v is { } g ? g : DBNull.Value };
    private static NpgsqlParameter Tier(RoomTier v) => new NpgsqlParameter<RoomTier> { TypedValue = v };
    private static NpgsqlParameter Reason(LedgerReason v) => new NpgsqlParameter<LedgerReason> { TypedValue = v };

    /// <summary>Motivo do lançamento de mesa de um usuário no <c>chip_ledger</c>; outro valor é erro de quem chama.</summary>
    internal static LedgerReason UserReason(string reason) => reason switch
    {
        "table_buyin" => LedgerReason.TableBuyin,
        "table_cashout" => LedgerReason.TableCashout,
        "crash_refund" => LedgerReason.CrashRefund,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Motivo de lançamento de mesa desconhecido."),
    };
}
