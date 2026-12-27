using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using static Limiar.Persistence.PgSql;

namespace Limiar.Persistence;

/// <summary>
/// Compra de fichas no banco (03 §3.9 e §5.2, D-208, D-211). Recebe só o que a <b>loja</b> respondeu (<see cref="StorePurchase"/>) e
/// muda o estado da compra, o ledger e a dívida numa transação só; quem fala com a loja é o servidor, antes de abrir a transação.
/// <para>
/// Ordem das travas (03 §5.2): transação da loja (ou aparelhos, na abertura) → dia de teste → <c>users</c> <c>FOR SHARE</c> →
/// carteira (na troca de conta, as duas, em ordem) → linhas de <c>purchases</c> em ordem de id, sempre relidas depois da carteira. O
/// escrow é só lido, sem trava.
/// </para>
/// </summary>
public sealed class PgPurchaseStore(NpgsqlDataSource dataSource)
{
    private const string Columns = """
        id, user_id, intent_id, store, store_transaction_id, purchase_token, sku, chips, is_test, state, reject_reason, refund_via,
        refund_count, refund_debited, debt, device_mark, store_checked_at, created_at, pending_seen_at, credited_at, consumed_at,
        refunded_at, store_refunded_at, partial_refund, price_micros, currency, purchased_at, released_at,
        presented_by, presented_at, presented_by_others, swapped_from, swapped_at, swap_count, swap_debt
        """;

    private readonly NpgsqlDataSource _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    private sealed record Row(long Id, Guid? UserId, Guid? IntentId, string Store, string? TransactionId, string? Token, string Sku, long Chips,
        bool IsTest, string State, string? RejectReason, string? RefundVia, int RefundCount, long RefundDebited, long Debt, byte[]? DeviceMark,
        DateTimeOffset CheckedAt, DateTimeOffset CreatedAt, DateTimeOffset? PendingSeenAt, DateTimeOffset? CreditedAt, DateTimeOffset? ConsumedAt,
        DateTimeOffset? RefundedAt, DateTimeOffset? StoreRefundedAt, int? PartialRefund, long? PriceMicros, string? Currency, DateTimeOffset? PurchasedAt,
        DateTimeOffset? ReleasedAt, Guid? PresentedBy, DateTimeOffset? PresentedAt, bool PresentedByOthers,
        Guid? SwappedFrom, DateTimeOffset? SwappedAt, int SwapCount, long SwapDebt)
    {
        public string Ref => $"iap:{Id}";
        public bool ViaStore => RefundVia == "store";
        public PurchaseInfo Info() => new(Id, UserId, Store, TransactionId, Sku, Chips, State, RefundVia, RefundDebited, Debt, IsTest,
            CreatedAt, CreditedAt, RefundedAt, RejectReason)
        {
            PurchasedAt = PurchasedAt, PriceMicros = PriceMicros, Currency = Currency, StoreRefundedAt = StoreRefundedAt, ReleasedAt = ReleasedAt,
            PresentedBy = PresentedBy, PresentedAt = PresentedAt, PresentedByOthers = PresentedByOthers, PartialRefund = PartialRefund,
            InDoubt = Open, SwappedFrom = SwappedFrom, SwappedAt = SwappedAt, SwapDebt = SwapDebt,
        };

        /// <summary>Recusa que pode ser erro nosso com dinheiro cobrado (03 §3.9.6). Com a marca do aparelho, a abertura foi achada: a conta saiu.</summary>
        public bool Doubtful => Store == StorePurchase.Apple && State == "rejected"
            && ((RejectReason == "no_account" && UserId is null && DeviceMark is null) || (RejectReason == "not_paid" && PriceMicros > 0));

        /// <summary>Dúvida ainda sem decisão: a loja não devolveu e o PO não liberou.</summary>
        public bool Open => Doubtful && StoreRefundedAt is null && ReleasedAt is null;

        /// <summary>Devolvida antes do crédito e sem conta conhecida: se a Apple desfizer, vira dúvida (P-661).</summary>
        public bool VoidedWithoutAccount => Store == StorePurchase.Apple && State == "voided" && UserId is null && DeviceMark is null && !IsTest;

        /// <summary>Creditada na conta que o PO escolheu: a que o app abriu guarda a abertura enquanto tem conta (P-662).</summary>
        public bool Manual => Store == StorePurchase.Apple && UserId is not null && IntentId is null && DeviceMark is null;

        /// <summary>Quando as fichas chegaram à conta de agora.</summary>
        public DateTimeOffset? DeliveredAt => SwappedAt ?? CreditedAt;
    }

    private sealed record Intent(Guid Id, Guid UserId, byte[] DeviceMark, DateTimeOffset CreatedAt);

    // ------------------------------------------------------------------ abertura

    /// <summary>
    /// Abre uma compra (03 §3.9.3, travas 2 e 4 a 8) ou devolve a que a mesma conta abriu há pouco no mesmo aparelho e ainda não foi
    /// paga. A idade e o assento em memória são de quem chama.
    /// </summary>
    public Task<OpenResult> OpenAsync(Guid userId, byte[] sessionDevice, byte[] signupDevice, string store, string sku,
        DateTimeOffset now, PurchaseLimits limits, CancellationToken ct = default) => RunAsync(async (c, tx) =>
    {
        var session = PgAuthStore.DeviceMark(sessionDevice);
        byte[][] marks = [session, PgAuthStore.DeviceMark(signupDevice)];
        foreach (var key in marks.Select(m => "iapdev:" + Convert.ToHexStringLower(m)).Distinct().Order(StringComparer.Ordinal))
            await LockKeyAsync(c, tx, key, ct);
        if (!(await ReadSettingsAsync(c, tx, ct)).Sales) return new OpenResult(OpenStatus.Disabled);
        if (!await LockActiveAsync(c, tx, userId, ct) || await LockWalletAsync(c, tx, userId, ct) is null) return new OpenResult(OpenStatus.NoAccount);
        if (await HasEscrowAsync(c, tx, userId, ct)) return new OpenResult(OpenStatus.Seated);

        var gates = await ReadGatesAsync(c, tx, userId, marks, null, now, limits, ct);
        if (gates.Debt > 0) return new OpenResult(OpenStatus.Debt, Debt: gates.Debt);
        if (gates.Suspended) return new OpenResult(OpenStatus.Suspended);

        // Cancelar e tentar de novo não gasta a trava do comprador novo.
        await using (var cmd = Command(c, tx, """
            SELECT id, created_at FROM purchase_intents i
             WHERE user_id = @u AND store = @s AND sku = @k AND device_mark = @d AND created_at > @min AND created_at <= @now
               AND NOT EXISTS (SELECT 1 FROM purchases p WHERE p.intent_id = i.id)
             ORDER BY created_at DESC LIMIT 1
            """, P("u", userId), P("s", store), P("k", sku), P("d", session), P("min", now - limits.OpenIntent / 2), P("now", now)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct))
                return new OpenResult(OpenStatus.Opened, r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1) + limits.OpenIntent);

        if (gates.Limited) return new OpenResult(OpenStatus.Limit, NextAvailableAt: gates.NextAvailableAt);
        var id = await ScalarAsync<Guid>(c, tx, """
            INSERT INTO purchase_intents (user_id, store, sku, device_mark, created_at) VALUES (@u, @s, @k, @d, @now) RETURNING id
            """, ct, P("u", userId), P("s", store), P("k", sku), P("d", session), P("now", now));
        return new OpenResult(OpenStatus.Opened, id, now + limits.OpenIntent);
    }, r => r.Status == OpenStatus.Opened, ct);

    /// <summary>Prévia das travas para a tela (<c>GET /api/purchases/offers</c>), sem travar nada.</summary>
    public async Task<(bool Sales, bool Seated, PurchaseGates Gates, IReadOnlyList<(string Sku, long Chips)> Pending)> PreviewAsync(
        Guid userId, byte[] sessionDevice, byte[] signupDevice, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        var sales = (await ReadSettingsAsync(c, null, ct)).Sales;
        var seated = await HasEscrowAsync(c, null, userId, ct);
        var gates = await ReadGatesAsync(c, null, userId, [PgAuthStore.DeviceMark(sessionDevice), PgAuthStore.DeviceMark(signupDevice)], null, now, limits, ct);
        var pending = new List<(string, long)>();
        await using var cmd = Command(c, null, "SELECT sku, chips FROM purchases WHERE user_id = @u AND state = 'pending' ORDER BY id", P("u", userId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) pending.Add((r.GetString(0), r.GetInt64(1)));
        return (sales, seated, gates, pending);
    }

    /// <summary>Dívida de fichas da conta (<c>chipDebt</c> de <c>GET /api/wallet</c>).</summary>
    public async Task<long> GetDebtAsync(Guid userId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return await DebtAsync(c, null, userId, null, ct);
    }

    /// <summary>
    /// Travas 6 a 8. <paramref name="exclude"/>: a compra que está sendo creditada, que não conta contra si mesma. Compra de teste não
    /// entra. Uma consulta só para a trava 8: o crédito de outra conta do aparelho não espera pela nossa carteira.
    /// </summary>
    private static async Task<PurchaseGates> ReadGatesAsync(NpgsqlConnection c, NpgsqlTransaction? tx, Guid userId, byte[][] marks, long? exclude,
        DateTimeOffset now, PurchaseLimits limits, CancellationToken ct)
    {
        var debt = await DebtAsync(c, tx, userId, exclude, ct);
        var suspended = await IsSuspendedAsync(c, tx, userId, marks, limits, ct);
        await using var cmd = Command(c, tx, """
            SELECT
              (SELECT min(credited_at) FROM purchases WHERE user_id = @u AND NOT is_test AND id <> @x),
              ARRAY(SELECT t FROM (
                SELECT credited_at + @per AS t FROM purchases
                 WHERE (user_id = @u OR device_mark = ANY (@m)) AND NOT is_test AND id <> @x AND credited_at > @now - @per
                UNION ALL
                SELECT created_at + @open FROM purchase_intents i
                 WHERE (user_id = @u OR device_mark = ANY (@m)) AND created_at > @now - @open
                   AND NOT EXISTS (SELECT 1 FROM purchases p WHERE p.intent_id = i.id)) s ORDER BY t),
              (SELECT count(*) FROM purchases
                WHERE (user_id = @u OR device_mark = ANY (@m)) AND NOT is_test AND id <> @x AND state = 'pending')
            """, P("u", userId), P("m", marks), P("x", exclude ?? 0), P("now", now), P("per", limits.GuardPer), P("open", limits.OpenIntent));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        var first = r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0);
        var releases = r.GetFieldValue<DateTimeOffset[]>(1);
        var total = releases.Length + (int)r.GetInt64(2);
        if (total < limits.GuardPurchases || first + limits.GuardAccountAge <= now) return new PurchaseGates(debt, suspended, false, null);
        var needed = total - limits.GuardPurchases; // quantas têm de sair, menos uma, para caber mais uma
        return new PurchaseGates(debt, suspended, true, needed < releases.Length ? releases[needed] : null);
    }

    /// <summary>Dívida de reembolso e a que uma troca de conta deixou.</summary>
    private static Task<long> DebtAsync(NpgsqlConnection c, NpgsqlTransaction? tx, Guid userId, long? exclude, CancellationToken ct) =>
        ScalarAsync<long>(c, tx, """
            SELECT ((SELECT COALESCE(sum(debt), 0) FROM purchases WHERE user_id = @u AND debt > 0 AND id <> @x)
                  + (SELECT COALESCE(sum(swap_debt), 0) FROM purchases WHERE swapped_from = @u AND swap_debt > 0 AND id <> @x))::bigint
            """, ct, P("u", userId), P("x", exclude ?? 0));

    /// <summary>N reembolsos que contam dentro da janela, em qualquer época: só a revisão do PO libera (02 §8.7).</summary>
    private static Task<bool> IsSuspendedAsync(NpgsqlConnection c, NpgsqlTransaction? tx, Guid? userId, byte[][] marks, PurchaseLimits limits, CancellationToken ct) =>
        ScalarAsync<bool>(c, tx, """
            SELECT EXISTS (SELECT 1 FROM (
              SELECT refunded_at, lag(refunded_at, @n) OVER (ORDER BY refunded_at, id) AS first
                FROM purchases WHERE refund_strike AND (user_id = @u OR device_mark = ANY (@m))) s
              WHERE refunded_at - first <= @w)
            """, ct, P("n", limits.AbuseRefunds - 1), Nullable("u", userId), P("m", marks), P("w", limits.AbuseWindow));

    private static async Task<int> RecentRefundsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid? userId, byte[][] marks, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct) =>
        (int)await ScalarAsync<long>(c, tx, """
            SELECT count(*) FROM purchases WHERE NOT is_test AND refunded_at > @now - @w AND state IN ('refunding', 'refunded')
               AND (user_id = @u OR device_mark = ANY (@m))
            """, ct, P("now", now), P("w", limits.AbuseWindow), Nullable("u", userId), P("m", marks));

    // ------------------------------------------------------------------ aplicar o que a loja disse

    /// <summary>
    /// Leva a compra ao estado que a loja descreveu (tabela de 03 §3.9.6). Idempotente: app, aviso e varredura podem trazer a mesma
    /// transação ao mesmo tempo. <paramref name="presenter"/>: a conta cujo app a trouxe; fica gravada se a compra está em dúvida (03 §3.9.9).
    /// </summary>
    public Task<ChipPurchaseResult> ApplyAsync(StorePurchase p, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct = default, Guid? presenter = null)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(limits);
        if (p.Store == StorePurchase.Google ? p.Token is null : p.TransactionId is null)
            throw new ArgumentException("Falta o token (Google) ou o número (Apple).", nameof(p));
        // UNIQUE violado = outra escrita passou na frente: a tentativa seguinte relê e decide (repetição, ou intent_used).
        return RunAsync(async (c, tx) =>
        {
            await LockKeyAsync(c, tx, LockName(p.Store, p.TransactionId, p.Token is null ? null : TokenHash(p.Token)), ct);
            // Travada antes de carteira e compra, como toda conta (03 §5.2): a exclusão dela não passa entre a leitura e a gravação.
            var seen = p.Store == StorePurchase.Apple && presenter is { } a && await LockReceivingAsync(c, tx, a, ct) ? presenter : null;
            var r = await ApplyOnceAsync(c, tx, p, now, limits, ct);
            if (seen is { } account && r is { Outcome: ChipPurchaseOutcome.Rejected or ChipPurchaseOutcome.Refunded, Id: { } id }) await PresentAsync(c, tx, id, account, now, ct);
            return r;
        }, _ => true, ct);
    }

    /// <summary>
    /// Grava quem apresentou a compra em dúvida, ou a anulada que pode virar uma (o app a finaliza e não a reenvia, SEC-R300-02): só o aparelho que comprou tem o número da transação, então é o melhor sinal de quem pagou
    /// (SEC-R262-01). Vale a primeira conta; de outra, fica só que houve.
    /// </summary>
    private static async Task PresentAsync(NpgsqlConnection c, NpgsqlTransaction tx, long id, Guid account, DateTimeOffset now, CancellationToken ct)
    {
        if (await ReadLockedAsync(c, tx, id, ct) is not { } row || !(row.Open || row.VoidedWithoutAccount)) return;
        if (row.PresentedAt is null) await SetAsync(c, tx, row, "presented_by = @u, presented_at = @now", ct, P("u", account), P("now", now));
        else if (row.PresentedBy != account && !row.PresentedByOthers) await SetAsync(c, tx, row, "presented_by_others = true", ct);
    }

    private static async Task<ChipPurchaseResult> ApplyOnceAsync(NpgsqlConnection c, NpgsqlTransaction tx, StorePurchase p, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct)
    {
        var tokenHash = p.Token is null ? null : TokenHash(p.Token);
        var row = await FindAsync(c, tx, p.Store, p.TransactionId, tokenHash, ct);
        long chips = 0;
        // A tabela só vale para compra nova: a gravada usa as fichas da linha (SEC-R244-13).
        // Devolvida e nunca gravada não tem o que corrigir na tabela (SEC-R246-06).
        if (row is null && !limits.Packs.TryGetValue(p.Sku, out chips))
            return new ChipPurchaseResult(p.Money is StoreMoney.Refunded or StoreMoney.Canceled ? ChipPurchaseOutcome.Refunded : ChipPurchaseOutcome.UnknownSku);
        if (row is null && p.Money == StoreMoney.Canceled) return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded);
        if (row is null && p.Money == StoreMoney.Unsettled) return new ChipPurchaseResult(ChipPurchaseOutcome.Unsettled);

        var intentId = row is null ? p.IntentId : row.IntentId;
        var intent = intentId is { } i ? await ReadIntentAsync(c, tx, i, p.Store, ct) : null;
        var user = row is null ? intent?.UserId : row.UserId;
        var credits = p.Money == StoreMoney.Paid && (row is null || row.State is "pending" or "canceled" || (row.State == "voided" && p.Store == StorePurchase.Apple));

        if (credits && p.IsTest) await LockKeyAsync(c, tx, $"iaptest:{now.UtcDateTime:yyyy-MM-dd}", ct);
        var mayReceive = !credits || (user is { } u && await LockReceivingAsync(c, tx, u, ct));
        long? balance = user is { } owner ? await LockWalletAsync(c, tx, owner, ct) : null;
        if (balance is null) user = null; // excluída no meio
        if (row is not null)
        {
            row = await LockWithDebtsAsync(c, tx, row.Id, user, ct) ?? throw new InvalidOperationException("Compra apagada no meio da operação.");
            user = row.UserId;
            if (p.CheckedAt < row.CheckedAt) return Current(row, balance); // resposta mais velha que a última aplicada
        }
        else
        {
            if (p.Money == StoreMoney.Pending && user is null) return new ChipPurchaseResult(ChipPurchaseOutcome.Pending);
            if (user is null && p.TransactionId is null) return new ChipPurchaseResult(ChipPurchaseOutcome.Rejected, Reason: "not_paid"); // sem número e sem conta não há o que guardar
            row = await InsertAsync(c, tx, p, user, intent, chips, tokenHash, now, ct);
        }
        row = await RefreshAsync(c, tx, row, p, tokenHash, now, ct);

        if (credits)
        {
            var reason = await RefusalAsync(c, tx, p, row, mayReceive && user is not null, intent, now, limits, ct);
            return reason is null
                ? await CreditAsync(c, tx, row, p, user!.Value, balance!.Value, intent, now, limits, ct)
                : await RejectAsync(c, tx, row, reason, ct);
        }
        return await TransitionAsync(c, tx, row, p, user, balance, now, limits, ct);
    }

    private static async Task<ChipPurchaseResult> TransitionAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, StorePurchase p, Guid? user, long? balance,
        DateTimeOffset now, PurchaseLimits limits, CancellationToken ct)
    {
        var refunded = p.Money == StoreMoney.Refunded || (p.Money == StoreMoney.Canceled && row.CreditedAt is not null);
        // Na dúvida, a parte devolvida acompanha a loja, sem alerta: quem precisa saber é o PO, antes de creditar (SEC-R262-02).
        Task SetDoubtPartAsync() => row.Doubtful && p.Money == StoreMoney.Paid && p.PartialRefund != row.PartialRefund
            ? SetAsync(c, tx, row, "partial_refund = @pct", ct, new NpgsqlParameter("pct", NpgsqlDbType.Integer) { Value = (object?)p.PartialRefund ?? DBNull.Value })
            : Task.CompletedTask;
        switch (row.State)
        {
            case "pending" or "canceled" when p.Money == StoreMoney.Canceled:
                await SetAsync(c, tx, row, "state = 'canceled'", ct);
                return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, user);
            case "pending" or "canceled" when refunded:
                await SetAsync(c, tx, row, "state = 'voided', refunded_at = @now, store_refunded_at = @now", ct, P("now", now));
                return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, user);
            case "canceled" when p.Money == StoreMoney.Pending:
                await SetAsync(c, tx, row, "state = 'pending'", ct);
                return new ChipPurchaseResult(ChipPurchaseOutcome.Pending, row.Id, user);
            case "credited" when refunded:
                return await WithdrawAsync(c, tx, row, user, balance, "refunded", now, limits, ct);
            case "credited" when p.PartialRefund is not null && row.PartialRefund is null && user is not null:
                await SetAsync(c, tx, row, $"partial_refund = @pct, {Due(PurchaseAlerts.PartialRefund)}", ct, P("pct", p.PartialRefund.Value));
                return Current(row, balance);
            case "refunding" when refunded:
                await SetAsync(c, tx, row, "state = 'refunded', refund_via = 'store', store_refunded_at = @now", ct, P("now", now));
                return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, user);
            case "refunded" when !row.ViaStore && refunded && row.StoreRefundedAt is null:
                await SetAsync(c, tx, row, $"store_refunded_at = @now, {Due(PurchaseAlerts.RefundedTwice)}", ct, P("now", now));
                return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, user);
            case "refunded" when row.ViaStore && p.Money == StoreMoney.Paid && p.Store == StorePurchase.Apple:
                return await GiveBackAsync(c, tx, row, user, balance, ct);
            case "refunded" or "voided" when p.Money == StoreMoney.Paid && p.Store == StorePurchase.Google && row.RefundVia != "external":
                return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, user, Reason: "google_paid_after_refund");
            // Recusada: nenhuma ficha a mover. Só fica dito se o dinheiro voltou, que é o que encerra a dúvida do finish (SEC-R255-01).
            case "rejected" when p.Store == StorePurchase.Apple && refunded != row.StoreRefundedAt is not null:
                await SetAsync(c, tx, row, "store_refunded_at = " + (refunded ? "@now" : "NULL"), ct, P("now", now));
                await SetDoubtPartAsync();
                return Current(row, balance);
            case "rejected":
                await SetDoubtPartAsync();
                return Current(row, balance);
            default:
                return Current(row, balance);
        }
    }

    private static ChipPurchaseResult Current(Row row, long? balance) => row.State switch
    {
        "credited" => new ChipPurchaseResult(ChipPurchaseOutcome.AlreadyCredited, row.Id, row.UserId, row.Chips, Balance: balance,
            NeedsConsume: row.Store == StorePurchase.Google && row.ConsumedAt is null && row.Token is not null),
        "pending" => new ChipPurchaseResult(ChipPurchaseOutcome.Pending, row.Id, row.UserId),
        "rejected" => new ChipPurchaseResult(ChipPurchaseOutcome.Rejected, row.Id, row.UserId, Reason: row.RejectReason),
        _ => new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, row.UserId),
    };

    // ------------------------------------------------------------------ crédito

    /// <summary>Por que uma compra paga não é creditada (03 §3.9.6); <c>null</c> = credita.</summary>
    private static async Task<string?> RefusalAsync(NpgsqlConnection c, NpgsqlTransaction tx, StorePurchase p, Row row, bool mayReceive, Intent? intent,
        DateTimeOffset now, PurchaseLimits limits, CancellationToken ct)
    {
        if (p.IsTest && !((await ReadSettingsAsync(c, tx, ct)).SandboxUntil > now)) return "test";
        if (p.Quantity != 1) return "quantity";
        if (p.Free || (p.Store == StorePurchase.Google && p.TransactionId is null)) return "not_paid";
        if (!mayReceive) return "no_account";
        // D-211: no Google, uma abertura credita uma compra só. O índice único parcial é a última barreira.
        if (p.Store == StorePurchase.Google && intent is not null && await ScalarAsync<bool>(c, tx,
                "SELECT EXISTS (SELECT 1 FROM purchases WHERE intent_id = @i AND id <> @x AND store = 'google' AND credited_at IS NOT NULL)",
                ct, P("i", intent.Id), P("x", row.Id)))
            return "intent_used";
        if (p.IsTest)
        {
            var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            var used = await ScalarAsync<long>(c, tx, "SELECT COALESCE(sum(chips), 0)::bigint FROM purchases WHERE is_test AND credited_at >= @a AND credited_at < @b",
                ct, P("a", day), P("b", day.AddDays(1)));
            if (used + row.Chips > limits.SandboxDaily) return "test_cap";
        }
        return null;
    }

    private static async Task<ChipPurchaseResult> RejectAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, string reason, CancellationToken ct)
    {
        if (row.State == "voided")
        {
            if (row.IsTest) return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, row.UserId, Reason: reason);
            // A Apple desfez o reembolso, mas não há a quem creditar: vira recusa, e a sem conta fica em dúvida para o PO (P-661). Avisa uma vez.
            await SetAsync(c, tx, row, "state = 'rejected', reject_reason = @r, refunded_at = NULL, store_refunded_at = NULL, " + DueOnce(PurchaseAlerts.NotCredited), ct, P("r", reason));
            return new ChipPurchaseResult(ChipPurchaseOutcome.Rejected, row.Id, row.UserId, Reason: reason);
        }
        await SetAsync(c, tx, row, "state = 'rejected', reject_reason = @r" + (row.IsTest ? "" : ", " + Due(PurchaseAlerts.NotCredited)), ct, P("r", reason));
        return new ChipPurchaseResult(ChipPurchaseOutcome.Rejected, row.Id, row.UserId, Reason: reason);
    }

    /// <summary>
    /// A recusa é mesmo definitiva, e não um erro nosso com dinheiro cobrado (03 §3.9.6, D-216)? Lê a linha já confirmada no banco.
    /// <paramref name="asker"/>: a conta que pede. Sem abertura conhecida, só é sobra de uma conta anterior se o pagamento veio antes dela;
    /// senão, o dinheiro pode ser dela e a abertura pode ter se perdido do nosso lado. Dinheiro que a loja já devolveu, ou o PO que liberou, encerra a dúvida.
    /// </summary>
    public async Task<bool> IsRefusalFinalAsync(long id, Guid asker, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return await ScalarAsync<bool>(c, null, """
            SELECT EXISTS (SELECT 1 FROM purchases p WHERE id = @id AND state = 'rejected' AND store_transaction_id IS NOT NULL AND (store_refunded_at IS NOT NULL OR released_at IS NOT NULL OR CASE reject_reason
              WHEN 'quantity' THEN true
              WHEN 'test' THEN true
              WHEN 'test_cap' THEN true
              WHEN 'not_paid' THEN price_micros = 0
              WHEN 'no_account' THEN user_id IS NOT NULL OR device_mark IS NOT NULL -- a abertura foi achada: a conta está saindo ou saiu
                OR purchased_at < (SELECT created_at FROM users WHERE id = @u)
              ELSE false END))
            """, ct, P("id", id), P("u", asker));
    }

    private static async Task<ChipPurchaseResult> CreditAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, StorePurchase p, Guid user, long balance,
        Intent? intent, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct)
    {
        var bypassed = p.IsTest || intent is null ? null : await BypassedGatesAsync(c, tx, row, p, user, intent, now, limits, ct);
        await SetAsync(c, tx, row, "state = 'credited', credited_at = @now, refunded_at = NULL, store_refunded_at = NULL"
            + (bypassed is null ? "" : ", " + Due(PurchaseAlerts.GuardBypass)), ct, P("now", now));
        await MoveAsync(c, tx, user, row.Chips, balance + row.Chips, LedgerReason.ChipPurchase, row, row.Ref, ct);
        var after = await SettleDebtAsync(c, tx, user, row.Ref, ct);
        if (bypassed is not null)
            await FlagAsync(c, tx, user, "purchase_guard_bypass", new { subject = row.Ref, purchase = row.Id, gates = bypassed }, now, ct);
        if (p.PartialRefund is { } pct) await SetAsync(c, tx, row, $"partial_refund = @pct, {Due(PurchaseAlerts.PartialRefund)}", ct, P("pct", pct));
        return new ChipPurchaseResult(ChipPurchaseOutcome.Credited, row.Id, user, row.Chips, balance + row.Chips - after, after,
            NeedsConsume: p.Store == StorePurchase.Google && !p.Consumed);
    }

    /// <summary>
    /// SEC-R244-01: o pago é entregue, mas quem fugiu das travas é acusado. Só conta se a abertura foi reaproveitada (Apple) ou paga
    /// depois de vencer; a pendência vista a tempo vale como hora do pagamento.
    /// </summary>
    private static async Task<string[]?> BypassedGatesAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, StorePurchase p, Guid user, Intent intent,
        DateTimeOffset now, PurchaseLimits limits, CancellationToken ct)
    {
        var paidAt = row.PendingSeenAt ?? p.PaidAt ?? now;
        var reused = p.Store == StorePurchase.Apple && await ScalarAsync<bool>(c, tx,
            "SELECT EXISTS (SELECT 1 FROM purchases WHERE intent_id = @i AND id <> @x)", ct, P("i", intent.Id), P("x", row.Id));
        if (!reused && paidAt <= intent.CreatedAt + limits.OpenIntent) return null;
        var signup = await ScalarAsync<byte[]>(c, tx, "SELECT device_hash FROM users WHERE id = @u", ct, P("u", user));
        var gates = await ReadGatesAsync(c, tx, user, [intent.DeviceMark, PgAuthStore.DeviceMark(signup)], row.Id, now, limits, ct);
        if (!gates.Closed) return null;
        return [.. new[] { gates.Debt > 0 ? "debt" : null, gates.Suspended ? "suspended" : null, gates.Limited ? "new_buyer" : null }.OfType<string>()];
    }

    // ------------------------------------------------------------------ retirada e volta (03 §3.9.8)

    private static async Task<ChipPurchaseResult> WithdrawAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, Guid? user, long? balance, string state,
        DateTimeOffset now, PurchaseLimits limits, CancellationToken ct)
    {
        long debited = 0, debt = 0, debtBefore = 0;
        if (user is { } u)
        {
            debtBefore = await DebtAsync(c, tx, u, row.Id, ct);
            debited = Math.Min(row.Chips, balance!.Value);
            debt = row.Chips - debited;
        }
        byte[][] marks = row.DeviceMark is null ? [] : [row.DeviceMark];
        var strike = !row.IsTest && (user is null || debt > 0);
        var suspendedBefore = strike && await IsSuspendedAsync(c, tx, user, marks, limits, ct);
        var due = PurchaseAlerts.None;
        if (!row.IsTest && user is not null) due |= PurchaseAlerts.TransferCheck;
        if (!row.IsTest && debt > 0 && debtBefore < limits.LargeDebt && debtBefore + debt >= limits.LargeDebt) due |= PurchaseAlerts.LargeDebt;
        await SetAsync(c, tx, row, $"""
            state = @st, refund_via = {(state == "refunded" ? "'store'" : "NULL")}, refund_count = refund_count + 1, refund_debited = @d, debt = @debt,
            refund_strike = @strike, refunded_at = @now,
            {(state == "refunded" ? "store_refunded_at = @now" : "refund_requested_at = @now")},
            alerts_due = (alerts_due | @due) & ~{(int)PurchaseAlerts.RefundStuck}, alerts_sent = alerts_sent & ~(@due | {(int)PurchaseAlerts.RefundStuck})
            """, ct, P("st", state), P("d", debited), P("debt", debt), P("strike", strike), P("now", now), P("due", (int)due));
        var after = balance;
        if (debited > 0)
        {
            after = balance!.Value - debited;
            await MoveAsync(c, tx, user!.Value, -debited, after.Value, LedgerReason.PurchaseRefund, row, $"iapref:{row.Id}:{row.RefundCount + 1}", ct);
        }
        if (strike && !suspendedBefore && await IsSuspendedAsync(c, tx, user, marks, limits, ct))
            await FlagAsync(c, tx, user, "refund_abuse", new { subject = user is { } a ? $"user:{a:N}" : row.Ref, purchase = row.Id, refunds = limits.AbuseRefunds }, now, ct);
        return new ChipPurchaseResult(ChipPurchaseOutcome.Refunded, row.Id, user, row.Chips, Balance: user is null ? null : after);
    }

    /// <summary>Reembolso desfeito: perdoa a dívida que resta e devolve só o que foi debitado. Sem conta, só o estado.</summary>
    private static async Task<ChipPurchaseResult> GiveBackAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, Guid? user, long? balance, CancellationToken ct)
    {
        await SetAsync(c, tx, row, """
            state = 'credited', refund_via = NULL, refund_debited = 0, debt = 0, refund_strike = false, refunded_at = NULL, store_refunded_at = NULL,
            refund_requested_at = NULL
            """, ct);
        if (user is not { } u) return new ChipPurchaseResult(ChipPurchaseOutcome.AlreadyCredited, row.Id);
        var after = balance!.Value;
        if (row.RefundDebited > 0)
        {
            var key = $"iaprev:{row.Id}:{row.RefundCount}";
            await MoveAsync(c, tx, u, row.RefundDebited, after + row.RefundDebited, LedgerReason.PurchaseRefundReversed, row, key, ct);
            after = await SettleDebtAsync(c, tx, u, key, ct);
        }
        return new ChipPurchaseResult(ChipPurchaseOutcome.AlreadyCredited, row.Id, u, row.Chips, Balance: after);
    }

    // ------------------------------------------------------------------ comandos do PO (03 §3.9.9)

    public async Task<IReadOnlyList<PurchaseInfo>> FindAsync(string store, string transactionId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return (await ReadAsync(c, null, "store = @s AND store_transaction_id = @t", ct, P("s", store), P("t", transactionId))).ConvertAll(r => r.Info());
    }

    /// <summary>A compra como a loja a conhece, para o comando consultar antes de concluir ou desfazer.</summary>
    public async Task<PurchaseRef?> GetRefAsync(long id, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return (await ReadAsync(c, null, "id = @id", ct, P("id", id))).Select(ToRef).FirstOrDefault();
    }

    /// <summary>
    /// Inicia um reembolso feito por nós (02 §8.6.1): confere a regra com a carteira travada, retira as fichas e marca
    /// <c>refunding</c>. <paramref name="requestedAt"/>: quando o jogador pediu.
    /// </summary>
    public Task<RefundResult> StartRefundAsync(long id, DateTimeOffset requestedAt, PurchaseOperator by, bool confirm, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct = default) =>
        CommandAsync(id, by, "reembolso iniciar", confirm, now, async (c, tx, row, balance) =>
        {
            if (row.State != "credited") return new RefundResult(RefundStatus.WrongState, row.Info());
            if (row.UserId is not { } user || balance is null) return new RefundResult(RefundStatus.NoAccount, row.Info());
            // Até 23:59:59 do 7º dia depois do dia da entrega, em Brasília (IAP-30).
            var within = await ScalarAsync<bool>(c, tx, """
                SELECT @r < (((@c AT TIME ZONE 'America/Sao_Paulo')::date + @d + 1)::timestamp AT TIME ZONE 'America/Sao_Paulo')
                """, ct, P("r", requestedAt), P("c", row.DeliveredAt!.Value), P("d", limits.NoQuestionsDays));
            var seated = await HasEscrowAsync(c, tx, user, ct);
            var lowest = await LowestCountedAsync(c, tx, user, row, balance.Value, ct);
            if (!within && seated) return new RefundResult(RefundStatus.Seated, row.Info(), lowest);
            if (!within && (lowest < row.Chips || balance.Value < row.Chips)) return new RefundResult(RefundStatus.Spent, row.Info(), Math.Min(lowest, balance.Value));
            var recent = await RecentRefundsAsync(c, tx, user, row.DeviceMark is null ? [] : [row.DeviceMark], now, limits, ct);
            var r = await WithdrawAsync(c, tx, row, user, balance, "refunding", now, limits, ct);
            return new RefundResult(RefundStatus.Ok, Lowest: lowest, WithinNoQuestions: within, RecentRefunds: recent, Balance: r.Balance);
        }, ct);

    /// <summary>O dinheiro voltou por fora da loja (Pix): estado final.</summary>
    public Task<RefundResult> ConcludeExternalAsync(long id, PurchaseOperator by, bool confirm, DateTimeOffset now, CancellationToken ct = default) =>
        CommandAsync(id, by, "reembolso concluir fora", confirm, now, async (c, tx, row, _) =>
        {
            if (row.State != "refunding") return new RefundResult(RefundStatus.WrongState, row.Info());
            await SetAsync(c, tx, row, "state = 'refunded', refund_via = 'external'", ct);
            return new RefundResult(RefundStatus.Ok);
        }, ct);

    /// <summary>
    /// Desfaz um reembolso nosso. Quem chama já consultou a loja e aplicou a resposta: se ela devolveu o dinheiro, a linha diz.
    /// </summary>
    public Task<RefundResult> UndoRefundAsync(long id, PurchaseOperator by, bool confirm, DateTimeOffset now, CancellationToken ct = default) =>
        CommandAsync(id, by, "reembolso desfazer", confirm, now, async (c, tx, row, balance) =>
        {
            if (row.StoreRefundedAt is not null) return new RefundResult(RefundStatus.StoreRefunded, row.Info());
            if (row.State != "refunding" && row is not { State: "refunded", RefundVia: "external" }) return new RefundResult(RefundStatus.WrongState, row.Info());
            var r = await GiveBackAsync(c, tx, row, row.UserId, balance, ct);
            return new RefundResult(RefundStatus.Ok, Balance: r.Balance);
        }, ct);

    /// <summary>
    /// Credita uma recusa em dúvida na conta que o PO indicou (03 §3.9.9). Quem chama já consultou a Apple e aplicou a resposta: dinheiro
    /// devolvido está na linha. A partir daqui é uma compra creditada como as outras.
    /// </summary>
    public Task<RefundResult> CreditDoubtfulAsync(long id, Guid account, PurchaseOperator by, bool confirm, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct = default) =>
        CommandAsync(id, by, "creditar", confirm, now, async (c, tx, row, balance) =>
        {
            if (RefusesDoubt(row) is { } refusal) return new RefundResult(refusal, row.Info());
            if (row.IsTest) return new RefundResult(RefundStatus.TestPurchase, row.Info());
            if (row.StoreRefundedAt is not null) return new RefundResult(RefundStatus.StoreRefunded, row.Info());
            if (row.UserId is null ? row.DeviceMark is not null : row.UserId != account) return new RefundResult(RefundStatus.OtherAccount, row.Info());
            if (balance is not { } before) return new RefundResult(RefundStatus.AccountClosed, row.Info());
            var warnings = await ReceiverWarningsAsync(c, tx, row, account, limits, ct);
            if (!await ScalarAsync<bool>(c, tx, "SELECT limiar_credit_doubtful_purchase(@id, @u, @now)", ct, P("id", id), P("u", account), P("now", now)))
                return new RefundResult(RefundStatus.FinalRefusal, row.Info());
            await MoveAsync(c, tx, account, row.Chips, before + row.Chips, LedgerReason.ChipPurchase, row, row.Ref, ct);
            var after = await SettleDebtAsync(c, tx, account, row.Ref, ct);
            // "Paga e não creditada" (4802) que ainda não saiu perdeu o sentido: a consulta deste comando pode tê-la descoberto (SEC-R300-03).
            await SetAsync(c, tx, row, $"alerts_sent = alerts_sent | (alerts_due & {(int)PurchaseAlerts.NotCredited})", ct);
            // Já gravada, a consulta seguinte não a veria como novidade: o 4810 sai com o crédito.
            if (row.PartialRefund is not null) await SetAsync(c, tx, row, Due(PurchaseAlerts.PartialRefund), ct);
            return warnings with { Balance = after, DebtPaid = before + row.Chips - after };
        }, ct, account);

    /// <summary>
    /// Tira de <paramref name="from"/> um crédito que o PO fez na conta errada e o dá a <paramref name="account"/> (03 §3.9.9, P-662). O que
    /// falta na carteira errada vira dívida dela, como no reembolso, então a compra rende um crédito líquido só. Quem chama já consultou a
    /// Apple. Com <paramref name="from"/> na compra, a troca repetida ou simultânea encontra outra conta e recusa.
    /// </summary>
    public Task<RefundResult> SwapManualCreditAsync(long id, Guid from, Guid account, PurchaseOperator by, bool confirm, DateTimeOffset now, PurchaseLimits limits, CancellationToken ct = default) =>
        CommandAsync(id, by, "creditar", confirm, now, async (c, tx, row, balance) =>
        {
            RefundResult Refuse(RefundStatus why) => new(why, row.Info());
            if (row.IsTest) return Refuse(RefundStatus.TestPurchase);
            if (row.State != "credited") return Refuse(row.StoreRefundedAt is null ? RefundStatus.WrongState : RefundStatus.StoreRefunded);
            if (row.UserId is null) return Refuse(RefundStatus.NoAccount);
            if (!row.Manual) return Refuse(RefundStatus.NotManual);
            if (row.UserId != from || from == account) return Refuse(RefundStatus.OtherAccount);
            if (row.SwapDebt > 0) return Refuse(RefundStatus.SwapPending);
            if (balance is not { } before) return Refuse(RefundStatus.AccountClosed);
            var wrong = await LockWalletAsync(c, tx, from, ct) ?? throw new InvalidOperationException("Compra com conta e sem carteira."); // já travada acima
            var warnings = await ReceiverWarningsAsync(c, tx, row, account, limits, ct);
            var debited = Math.Min(row.Chips, wrong);
            var debt = row.Chips - debited; // regra PROVISÓRIA, à espera do PO (03 §3.9.9): perdoar seria 0 aqui
            if (!await ScalarAsync<bool>(c, tx, "SELECT limiar_swap_manual_credit(@id, @from, @to, @debt, @now)", ct,
                    P("id", id), P("from", from), P("to", account), P("debt", debt), P("now", now)))
                return Refuse(RefundStatus.NotManual);
            var key = $"iapswap:{id}:{row.SwapCount + 1}";
            if (debited > 0) await MoveAsync(c, tx, from, -debited, wrong - debited, LedgerReason.PurchaseRefund, row, key + ":out", ct);
            await MoveAsync(c, tx, account, row.Chips, before + row.Chips, LedgerReason.ChipPurchase, row, key + ":in", ct);
            var after = await SettleDebtAsync(c, tx, account, key + ":in", ct);
            return warnings with
            {
                Balance = after, DebtPaid = before + row.Chips - after,
                Swap = new AccountSwap(from, debited, debt, await HasEscrowAsync(c, tx, from, ct)),
            };
        }, ct, account, from);

    /// <summary>Só avisos para quem decide: nada disto recusa o crédito.</summary>
    private static async Task<RefundResult> ReceiverWarningsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, Guid account, PurchaseLimits limits, CancellationToken ct) =>
        new(RefundStatus.Ok)
        {
            DebtBefore = await DebtAsync(c, tx, account, row.Id, ct),
            PurchasesSuspended = await IsSuspendedAsync(c, tx, account, await DeviceMarksAsync(c, tx, account, ct), limits, ct),
            AccountBanned = await ScalarAsync<bool>(c, tx, "SELECT status = 'banned' FROM users WHERE id = @u", ct, P("u", account)),
            PaidBeforeAccount = row.PurchasedAt is { } paid
                && await ScalarAsync<bool>(c, tx, "SELECT created_at > @p FROM users WHERE id = @u", ct, P("p", paid), P("u", account)),
        };

    /// <summary>A compra é um crédito manual que está nesta conta?</summary>
    public async Task<bool> IsManualCreditOfAsync(long id, Guid account, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return (await ReadAsync(c, null, "id = @id AND user_id = @u", ct, P("id", id), P("u", account))) is [{ Manual: true }];
    }

    /// <summary>Encerra a dúvida sem ficha: o app passa a poder finalizar, e a Apple volta a vender o pacote (03 §3.9.9).</summary>
    public Task<RefundResult> ReleaseDoubtfulAsync(long id, PurchaseOperator by, bool confirm, DateTimeOffset now, CancellationToken ct = default) =>
        CommandAsync(id, by, "liberar", confirm, now, async (c, tx, row, _) =>
        {
            if (RefusesDoubt(row) is { } refusal) return new RefundResult(refusal, row.Info());
            if (row.ReleasedAt is not null || row.StoreRefundedAt is not null) return new RefundResult(RefundStatus.AlreadyReleased, row.Info());
            await SetAsync(c, tx, row, "released_at = @now", ct, P("now", now));
            return new RefundResult(RefundStatus.Ok);
        }, ct);

    private static RefundStatus? RefusesDoubt(Row row) =>
        row.Store != StorePurchase.Apple ? RefundStatus.GoogleReturnsIt
        : row.State == "voided" ? row.IsTest ? RefundStatus.TestPurchase : RefundStatus.StoreRefunded // se a loja dissesse "paga", já não seria anulada
        : row.State != "rejected" ? RefundStatus.WrongState
        : row.Doubtful ? null
        : row.RejectReason == "no_account" ? RefundStatus.OtherAccount : RefundStatus.FinalRefusal;

    /// <summary>Marcas de todos os aparelhos que se sabe serem da conta <c>@u</c>.</summary>
    private const string DevicesSql = """
        SELECT device_mark AS m FROM purchase_intents WHERE user_id = @u
              UNION SELECT device_mark FROM purchases WHERE user_id = @u AND device_mark IS NOT NULL
              UNION SELECT sha256(convert_to('limiar:mark:device:', 'UTF8') || device_hash) FROM users WHERE id = @u AND device_hash IS NOT NULL
        """;

    private static async Task<byte[][]> DeviceMarksAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid user, CancellationToken ct) =>
        await ScalarAsync<byte[][]>(c, tx, $"SELECT ARRAY({DevicesSql})", ct, P("u", user));

    /// <summary>Revisão do PO: libera a suspensão da conta e dos aparelhos dela.</summary>
    public Task<int> ClearStrikesAsync(Guid userId, PurchaseOperator by, bool confirm, DateTimeOffset now, CancellationToken ct = default) => RunAsync(async (c, tx) =>
    {
        await using var cmd = Command(c, tx, $"""
            WITH aparelhos AS (
              {DevicesSql}
            ), travadas AS MATERIALIZED (
              SELECT id FROM purchases WHERE refund_strike AND (user_id = @u OR device_mark IN (SELECT m FROM aparelhos)) ORDER BY id FOR UPDATE)
            UPDATE purchases p SET refund_strike = false FROM travadas t WHERE p.id = t.id
            """, P("u", userId));
        var cleared = await cmd.ExecuteNonQueryAsync(ct);
        if (cleared > 0)
        {
            // A decisão fecha as flags refund_abuse da conta, como o roteiro da fila faz com as outras.
            await using var review = Command(c, tx, """
                INSERT INTO security_flags (user_id, kind, details, created_at)
                SELECT f.user_id, 'flag_review', jsonb_build_object('subject', 'review:' || f.id, 'flag_id', f.id::text, 'decisao', 'liberar_compra',
                         'revisor', @who, 'motivo', @why), @now
                  FROM security_flags f WHERE f.kind = 'refund_abuse' AND f.user_id = @u
                   AND NOT EXISTS (SELECT 1 FROM security_flags r WHERE r.kind = 'flag_review' AND r.details->>'flag_id' = f.id::text)
                """, P("u", userId), P("who", by.Name), P("why", by.Reason), P("now", now));
            await review.ExecuteNonQueryAsync(ct);
            await AdminAsync(c, tx, userId, by, "revisar", null, new { conta = userId, liberadas = cleared }, now, ct);
        }
        return cleared;
    }, _ => confirm, ct);

    public Task<bool> SetSalesAsync(bool enabled, PurchaseOperator by, bool confirm, DateTimeOffset now, CancellationToken ct = default) => RunAsync(async (c, tx) =>
    {
        await ExecAsync(c, tx, "UPDATE purchase_settings SET sales_enabled = @e, updated_at = greatest(updated_at, @now)", ct, P("e", enabled), P("now", now));
        await AdminAsync(c, tx, null, by, enabled ? "venda ligar" : "venda desligar", null, null, now, ct);
        return true;
    }, _ => confirm, ct);

    public Task<bool> SetSandboxAsync(DateTimeOffset? until, PurchaseOperator by, bool confirm, DateTimeOffset now, CancellationToken ct = default) => RunAsync(async (c, tx) =>
    {
        await ExecAsync(c, tx, "UPDATE purchase_settings SET sandbox_until = @t, updated_at = @now", ct, Nullable("t", until), P("now", now));
        await AdminAsync(c, tx, null, by, until is null ? "sandbox desligar" : "sandbox ligar", null, null, now, ct);
        return true;
    }, _ => confirm, ct);

    public async Task<(bool Sales, DateTimeOffset? SandboxUntil)> GetSettingsAsync(CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return await ReadSettingsAsync(c, null, ct);
    }

    /// <summary><paramref name="receiver"/>: a conta que vai receber a compra, travada antes da carteira como em todo crédito; sem poder receber, o saldo vem nulo.
    /// <paramref name="giver"/>: a que perde a compra numa troca; a carteira dela é travada junto.</summary>
    private Task<RefundResult> CommandAsync(long id, PurchaseOperator by, string command, bool confirm, DateTimeOffset now,
        Func<NpgsqlConnection, NpgsqlTransaction, Row, long?, Task<RefundResult>> body, CancellationToken ct, Guid? receiver = null, Guid? giver = null) => RunAsync(async (c, tx) =>
    {
        var seen = (await ReadAsync(c, tx, "id = @id", ct, P("id", id))).FirstOrDefault();
        if (seen is null) return new RefundResult(RefundStatus.NotFound);
        await LockKeyAsync(c, tx, LockName(seen.Store, seen.TransactionId, seen.Token is null ? null : TokenHash(seen.Token)), ct);
        // Relida com a chave: uma troca de conta que passou na frente muda a carteira a travar (P-662).
        seen = (await ReadAsync(c, tx, "id = @id", ct, P("id", id))).FirstOrDefault();
        if (seen is null) return new RefundResult(RefundStatus.NotFound);
        var mayReceive = receiver is not { } to || await LockReceivingAsync(c, tx, to, ct);
        var owner = receiver ?? seen.UserId;
        if (mayReceive && receiver is { } a && giver is { } b) // as duas carteiras, sempre na mesma ordem
            await ExecAsync(c, tx, "SELECT 1 FROM wallets WHERE user_id = ANY (@w) ORDER BY user_id FOR UPDATE", ct, P("w", new[] { a, b }));
        var balance = mayReceive && owner is { } u ? await LockWalletAsync(c, tx, u, ct) : null;
        var row = (await LockWithDebtsAsync(c, tx, id, owner, ct, giver))!;
        var r = await body(c, tx, row, receiver is null && row.UserId is null ? null : balance);
        if (r.Status != RefundStatus.Ok) return r;
        row = (await ReadLockedAsync(c, tx, id, ct))!;
        await AdminAsync(c, tx, row.UserId, by, command, row,
            r.Swap is { } s ? new { trocada_de = s.From, retiradas = s.Debited, divida = s.Debt } : seen.RejectReason is { } refused ? new { recusa = refused } : null, now, ct);
        return r with { Purchase = row.Info() };
    }, r => confirm && r.Status == RefundStatus.Ok, ct);

    private sealed record LedgerRow(long Delta, long Balance, string Reason, string Key, string? Table);

    /// <summary>
    /// Menor valor contado desde o crédito (02 §8.6.1): saldo depois de cada lançamento mais o que está em mesa. A ordem é a do <c>id</c>:
    /// <c>created_at</c> é o começo da transação, não a vez dela na carteira (SEC-R246-04).
    /// </summary>
    private static async Task<long> LowestCountedAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid user, Row row, long balance, CancellationToken ct)
    {
        var rows = new List<LedgerRow>();
        await using (var cmd = Command(c, tx, "SELECT delta, balance_after, reason::text, idempotency_key, ref_id FROM chip_ledger WHERE user_id = @u ORDER BY id", P("u", user)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) rows.Add(new LedgerRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
        // Sair da mesa sem fichas não lança no ledger; só a operação sabe. As da mesma conta não se sobrepõem, então a hora as ordena.
        var empty = new Dictionary<string, Queue<long>>();
        await using (var cmd = Command(c, tx, """
            SELECT table_id, balance_after FROM wallet_operations
             WHERE user_id = @u AND amount = 0 AND kind IN ('cashout', 'crash') AND outcome IS NULL ORDER BY created_at
            """, P("u", user)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                if (!empty.TryGetValue(r.GetString(0), out var exits)) empty[r.GetString(0)] = exits = new Queue<long>();
                exits.Enqueue(r.GetInt64(1));
            }

        var left = EmptyExits(rows, empty);
        var swapped = $"iapswap:{row.Id}:";
        long lowest = long.MaxValue, inPlay = 0;
        var counting = false;
        for (var i = 0; i < rows.Count; i++)
        {
            var e = rows[i];
            inPlay = e.Reason switch
            {
                "table_buyin" => inPlay - e.Delta,
                "table_cashout" when IsRebuyRevert(e) => inPlay - e.Delta, // segue em mesa
                "table_cashout" or "crash_refund" => 0,
                _ => inPlay,
            };
            // Com troca de conta, valem as fichas que chegaram por último a esta (P-662).
            if (e.Key == row.Ref || (e.Key.StartsWith(swapped, StringComparison.Ordinal) && e.Key.EndsWith(":in", StringComparison.Ordinal))) (counting, lowest) = (true, long.MaxValue);
            if (counting) lowest = Math.Min(lowest, e.Balance + inPlay);
            if (!left.Contains(i)) continue;
            inPlay = 0;
            if (counting) lowest = Math.Min(lowest, e.Balance);
        }
        return counting ? lowest : balance;
    }

    private static bool IsRebuyRevert(LedgerRow e) => e.Key.StartsWith("revert:rebuy:", StringComparison.Ordinal);

    /// <summary>
    /// Lançamentos logo depois dos quais a conta saiu da mesa sem nada. Uma conta ocupa um assento por vez, então a sessão que não termina
    /// em crédito termina aí: no lançamento dela com o mesmo saldo que a saída gravou ou, sem ele, no último débito.
    /// </summary>
    private static HashSet<int> EmptyExits(List<LedgerRow> rows, Dictionary<string, Queue<long>> empty)
    {
        var exits = new HashSet<int>();
        int? debit = null; // último débito da sessão aberta
        void Close(int end, bool ended)
        {
            if (debit is not { } from) return;
            debit = null;
            long? balance = rows[from].Table is { } t && empty.TryGetValue(t, out var q) && q.TryDequeue(out var b) ? b : null;
            if (balance is null && !ended) return; // ainda sentado
            var at = rows.FindIndex(from, end - from, e => e.Balance == balance);
            exits.Add(at < 0 ? from : at);
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var e = rows[i];
            if (e.Reason == "table_buyin")
            {
                if (!e.Key.StartsWith("rebuy:", StringComparison.Ordinal)) Close(i, true);
                debit = i;
            }
            else if (e.Reason == "crash_refund" || (e.Reason == "table_cashout" && !IsRebuyRevert(e))) debit = null;
        }
        Close(rows.Count, false);
        return exits;
    }

    // ------------------------------------------------------------------ varredura e alertas

    public Task<List<PurchaseRef>> ListPendingAsync(CancellationToken ct = default) =>
        RefsAsync("store = 'google' AND state = 'pending' AND purchase_token IS NOT NULL", ct);

    public Task<List<PurchaseRef>> ListRefundingAsync(CancellationToken ct = default) => RefsAsync("state = 'refunding'", ct);

    public Task<List<PurchaseRef>> ListToConsumeAsync(CancellationToken ct = default) =>
        RefsAsync("store = 'google' AND state = 'credited' AND consumed_at IS NULL AND purchase_token IS NOT NULL", ct);

    /// <summary>Creditadas desde <paramref name="since"/>, para a reconsulta diária e o <c>compra conferir</c>.</summary>
    public Task<List<PurchaseRef>> ListCreditedAsync(DateTimeOffset since, CancellationToken ct = default) =>
        RefsAsync("credited_at > @since AND state = 'credited' AND NOT is_test AND (store = 'apple' OR purchase_token IS NOT NULL)", ct, P("since", since));

    /// <summary>A transação ainda pede atenção? O que a varredura já aplicou é pulado sem ir à loja.</summary>
    public async Task<string?> GetStateAsync(string store, string? transactionId, string? token, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return (await FindAsync(c, null, store, transactionId, token is null ? null : TokenHash(token), ct)) is { } r
            ? r.State + (r.State == "refunded" && r.StoreRefundedAt is null ? ":external" : "") : null;
    }

    public async Task<bool> HasPurchasesAsync(string store, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return await ScalarAsync<bool>(c, null, "SELECT EXISTS (SELECT 1 FROM purchases WHERE store = @s)", ct, P("s", store));
    }

    public Task MarkConsumedAsync(long id, DateTimeOffset now, CancellationToken ct = default) => RunAsync(async (c, tx) =>
        await ExecAsync(c, tx, "UPDATE purchases SET consumed_at = @now WHERE id = @id AND consumed_at IS NULL", ct, P("now", now), P("id", id)), _ => true, ct);

    /// <summary>Marca o que passou do prazo: <c>refunding</c> há mais de 48 h e paga sem consumo há mais de 24 h.</summary>
    public Task<int> MarkOverdueAsync(DateTimeOffset now, CancellationToken ct = default) => RunAsync(async (c, tx) => await ExecAsync(c, tx, $"""
        WITH atrasadas AS MATERIALIZED (
          SELECT id, CASE WHEN state = 'refunding' THEN {(int)PurchaseAlerts.RefundStuck} ELSE {(int)PurchaseAlerts.NotConsumed} END AS bit FROM purchases
           WHERE (state = 'refunding' AND refund_requested_at <= @now - interval '48 hours' AND alerts_due & {(int)PurchaseAlerts.RefundStuck} = 0)
              OR (store = 'google' AND state = 'credited' AND consumed_at IS NULL AND credited_at <= @now - interval '24 hours'
                  AND alerts_due & {(int)PurchaseAlerts.NotConsumed} = 0)
           ORDER BY id FOR UPDATE)
        UPDATE purchases p SET alerts_due = p.alerts_due | a.bit FROM atrasadas a WHERE p.id = a.id
        """, ct, P("now", now)), _ => true, ct);

    /// <summary>
    /// Pendente que a loja deixou de conhecer: depois de uma semana vira <c>canceled</c> e solta a trava da primeira semana (02 §8.4). Se for
    /// paga mais tarde, o aviso ou o app ainda a creditam.
    /// </summary>
    public Task<int> CancelLostPendingAsync(long id, DateTimeOffset now, CancellationToken ct = default) => RunAsync(async (c, tx) =>
        await ExecAsync(c, tx, "UPDATE purchases SET state = 'canceled' WHERE id = @id AND state = 'pending' AND pending_seen_at <= @now - interval '7 days'",
            ct, P("id", id), P("now", now)), _ => true, ct);

    /// <summary>
    /// Alertas gravados com a transação e ainda não escritos no log ou, com <paramref name="transferChecks"/>, os cálculos de repasse devidos.
    /// </summary>
    public async Task<List<PurchaseAlert>> ListAlertsAsync(bool transferChecks, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        await using var cmd = Command(c, null, "SELECT id, alerts_due & ~alerts_sent & @mask, reject_reason FROM purchases WHERE alerts_due <> alerts_sent AND alerts_due & ~alerts_sent & @mask <> 0 ORDER BY id LIMIT 500",
            P("mask", transferChecks ? (int)PurchaseAlerts.TransferCheck : ~(int)PurchaseAlerts.TransferCheck));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<PurchaseAlert>();
        while (await r.ReadAsync(ct)) list.Add(new PurchaseAlert(r.GetInt64(0), (PurchaseAlerts)r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2)));
        return list;
    }

    /// <summary>Fecha alertas já escritos e, se o cálculo do repasse achou alguém, deixa o alerta dele devido.</summary>
    public Task MarkAlertsAsync(long id, PurchaseAlerts sent, PurchaseAlerts due = PurchaseAlerts.None, CancellationToken ct = default) => RunAsync(async (c, tx) =>
        await ExecAsync(c, tx, "UPDATE purchases SET alerts_due = alerts_due | @d, alerts_sent = (alerts_sent | @s) & ~@d WHERE id = @id",
            ct, P("d", (int)due), P("s", (int)sent), P("id", id)), _ => true, ct);

    /// <summary>
    /// Compras de cada conta na janela, para o <c>purchase_transfer_suspect</c> (02 §8.7): a mais antiga e a soma das fichas. Com
    /// <paramref name="purchaseId"/>, só a conta dessa compra, desde ela.
    /// </summary>
    public async Task<List<(Guid UserId, DateTimeOffset Since, long Bought)>> ListBuyersAsync(DateTimeOffset since, long? purchaseId, CancellationToken ct = default)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        await using var cmd = Command(c, null, purchaseId is null
            ? "SELECT user_id, min(COALESCE(swapped_at, credited_at)), sum(chips)::bigint FROM purchases WHERE user_id IS NOT NULL AND NOT is_test AND (credited_at > @s OR swapped_at > @s) GROUP BY 1"
            : """
              SELECT p.user_id, COALESCE(x.swapped_at, x.credited_at), sum(p.chips)::bigint
                FROM purchases x JOIN purchases p ON p.user_id = x.user_id AND NOT p.is_test AND COALESCE(p.swapped_at, p.credited_at) >= COALESCE(x.swapped_at, x.credited_at)
               WHERE x.id = @id AND x.credited_at IS NOT NULL GROUP BY 1, 2
              """, P("s", since), P("id", purchaseId ?? 0));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<(Guid, DateTimeOffset, long)>();
        while (await r.ReadAsync(ct)) list.Add((r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetInt64(2)));
        return list;
    }

    // ------------------------------------------------------------------ internos

    /// <summary>
    /// Uma transação, repetida até 3 vezes em deadlock, serialização ou <c>UNIQUE</c> violado. <paramref name="commit"/> diz se o
    /// resultado grava; senão, desfaz (recusa ou ensaio).
    /// </summary>
    private async Task<T> RunAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body, Func<T, bool> commit, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var c = await _db.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            try
            {
                var result = await body(c, tx);
                if (commit(result)) await tx.CommitAsync(ct); else await tx.RollbackAsync(ct);
                return result;
            }
            catch (PostgresException ex) when (attempt < 3 && ex.SqlState is PostgresErrorCodes.DeadlockDetected
                or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.UniqueViolation)
            {
                await tx.RollbackAsync(CancellationToken.None);
            }
        }
    }

    public static byte[] TokenHash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>Uma chave por loja (03 §5.2): a mesma para app, aviso, lista e comando.</summary>
    private static string LockName(string store, string? transactionId, byte[]? tokenHash) =>
        store == StorePurchase.Google && tokenHash is not null ? $"iaptx:google:{Convert.ToHexStringLower(tokenHash)}" : $"iaptx:{store}:{transactionId}";

    private static Task<int> LockKeyAsync(NpgsqlConnection c, NpgsqlTransaction tx, string key, CancellationToken ct) =>
        ExecAsync(c, tx, "SELECT pg_advisory_xact_lock(hashtextextended(@k, 0))", ct, P("k", key));

    private static async Task<long?> LockWalletAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid user, CancellationToken ct)
    {
        await using var cmd = Command(c, tx, "SELECT balance FROM wallets WHERE user_id = @u FOR UPDATE", P("u", user));
        return await cmd.ExecuteScalarAsync(ct) is long b ? b : null;
    }

    /// <summary>Conta suspensa recebe o que já pagou (02 §8.2); a que está saindo, não: recusar faz o dinheiro voltar.</summary>
    private static async Task<bool> LockReceivingAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid user, CancellationToken ct)
    {
        await using var cmd = Command(c, tx, "SELECT status IN ('active', 'banned') FROM users WHERE id = @u FOR SHARE", P("u", user));
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    private static Task<bool> HasEscrowAsync(NpgsqlConnection c, NpgsqlTransaction? tx, Guid user, CancellationToken ct) =>
        ScalarAsync<bool>(c, tx, "SELECT EXISTS (SELECT 1 FROM table_escrow WHERE user_id = @u)", ct, P("u", user));

    private static async Task<(bool Sales, DateTimeOffset? SandboxUntil)> ReadSettingsAsync(NpgsqlConnection c, NpgsqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = Command(c, tx, "SELECT sales_enabled, sandbox_until FROM purchase_settings");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1)) : (false, null);
    }

    private static async Task<Intent?> ReadIntentAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, string store, CancellationToken ct)
    {
        await using var cmd = Command(c, tx, "SELECT user_id, device_mark, created_at FROM purchase_intents WHERE id = @i AND store = @s", P("i", id), P("s", store));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new Intent(id, r.GetGuid(0), r.GetFieldValue<byte[]>(1), r.GetFieldValue<DateTimeOffset>(2)) : null;
    }

    /// <summary>Por token <b>ou</b> número: depois da exclusão o hash do token é nulo.</summary>
    private static async Task<Row?> FindAsync(NpgsqlConnection c, NpgsqlTransaction? tx, string store, string? transactionId, byte[]? tokenHash, CancellationToken ct) =>
        (await ReadAsync(c, tx, "store = @s AND (token_hash = @h OR store_transaction_id = @t)", ct,
            P("s", store), Bytes("h", tokenHash), NullText("t", transactionId))).FirstOrDefault();

    private static async Task<Row?> ReadLockedAsync(NpgsqlConnection c, NpgsqlTransaction tx, long id, CancellationToken ct) =>
        (await ReadAsync(c, tx, "id = @id FOR UPDATE", ct, P("id", id))).FirstOrDefault();

    /// <summary>
    /// A compra e as dívidas da conta, travadas juntas em ordem de id: o abate no fim da operação vai travar as dívidas, e pegá-las depois
    /// da compra (mais nova) fecharia ciclo com quem trava várias em ordem (<c>revisar</c>, prazos).
    /// </summary>
    private static async Task<Row?> LockWithDebtsAsync(NpgsqlConnection c, NpgsqlTransaction tx, long id, Guid? user, CancellationToken ct, Guid? other = null)
    {
        await ExecAsync(c, tx, """
            SELECT 1 FROM purchases WHERE id = @id OR (user_id = ANY (@u) AND debt > 0) OR (swapped_from = ANY (@u) AND swap_debt > 0) ORDER BY id FOR UPDATE
            """, ct, P("id", id), P("u", new[] { user, other }.OfType<Guid>().ToArray()));
        return await ReadLockedAsync(c, tx, id, ct);
    }

    private async Task<List<PurchaseRef>> RefsAsync(string where, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var c = await _db.OpenConnectionAsync(ct);
        return (await ReadAsync(c, null, where + " ORDER BY id", ct, ps)).ConvertAll(ToRef);
    }

    private static PurchaseRef ToRef(Row r) => new(r.Id, r.Store, r.TransactionId, r.Token, r.Sku);

    private static async Task<List<Row>> ReadAsync(NpgsqlConnection c, NpgsqlTransaction? tx, string where, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = Command(c, tx, $"SELECT {Columns} FROM purchases WHERE {where}", ps);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        T? Val<T>(int i) where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);
        T? Ref<T>(int i) where T : class => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);
        var list = new List<Row>();
        while (await r.ReadAsync(ct))
            list.Add(new Row(r.GetInt64(0), Val<Guid>(1), Val<Guid>(2), r.GetString(3), Ref<string>(4), Ref<string>(5), r.GetString(6), r.GetInt64(7),
                r.GetBoolean(8), r.GetString(9), Ref<string>(10), Ref<string>(11), r.GetInt32(12), r.GetInt64(13), r.GetInt64(14), Ref<byte[]>(15),
                r.GetFieldValue<DateTimeOffset>(16), r.GetFieldValue<DateTimeOffset>(17), Val<DateTimeOffset>(18), Val<DateTimeOffset>(19),
                Val<DateTimeOffset>(20), Val<DateTimeOffset>(21), Val<DateTimeOffset>(22), Val<int>(23), Val<long>(24), Ref<string>(25),
                Val<DateTimeOffset>(26), Val<DateTimeOffset>(27), Val<Guid>(28), Val<DateTimeOffset>(29), r.GetBoolean(30),
                Val<Guid>(31), Val<DateTimeOffset>(32), r.GetInt32(33), r.GetInt64(34)));
        return list;
    }

    /// <summary>A linha nasce <c>pending</c> e passa pela mesma transição de uma pendente. Sem conta, nada além do registro fiscal.</summary>
    private static async Task<Row> InsertAsync(NpgsqlConnection c, NpgsqlTransaction tx, StorePurchase p, Guid? user, Intent? intent, long chips, byte[]? tokenHash,
        DateTimeOffset now, CancellationToken ct)
    {
        var id = await ScalarAsync<long>(c, tx, """
            INSERT INTO purchases (user_id, intent_id, store, store_transaction_id, purchase_token, token_hash, sku, chips, is_test, state, device_mark, store_checked_at, created_at)
            VALUES (@u, @i, @s, @t, @tok, @h, @k, @c, @test, 'pending', @d, @chk, @now) RETURNING id
            """, ct, Nullable("u", user), Nullable("i", user is null ? null : intent?.Id), P("s", p.Store), NullText("t", p.TransactionId),
            NullText("tok", user is null ? null : p.Token), Bytes("h", user is null ? null : tokenHash), P("k", p.Sku), P("c", chips), P("test", p.IsTest),
            Bytes("d", user is null ? null : intent?.DeviceMark), P("chk", p.CheckedAt), P("now", now));
        return (await ReadLockedAsync(c, tx, id, ct))!;
    }

    /// <summary>O que a consulta traz de novo. A linha sem conta não volta a ganhar token nem país (03 §3.9.10).</summary>
    private static async Task<Row> RefreshAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, StorePurchase p, byte[]? tokenHash, DateTimeOffset now, CancellationToken ct)
    {
        var known = row.UserId is not null;
        await SetAsync(c, tx, row, """
            store_checked_at = @chk, store_transaction_id = COALESCE(store_transaction_id, @t), purchase_token = COALESCE(purchase_token, @tok),
            token_hash = COALESCE(token_hash, @h), price_micros = COALESCE(@price, price_micros), currency = COALESCE(@cur, currency),
            country = COALESCE(@country, country), purchased_at = COALESCE(purchased_at, @paid),
            pending_seen_at = CASE WHEN @pend THEN COALESCE(pending_seen_at, @now) ELSE pending_seen_at END,
            consumed_at = CASE WHEN @used THEN COALESCE(consumed_at, @now) ELSE consumed_at END
            """, ct, P("chk", p.CheckedAt), NullText("t", p.TransactionId), NullText("tok", known ? p.Token : null), Bytes("h", known ? tokenHash : null),
            Nullable("price", p.PriceMicros), NullText("cur", p.Currency), NullText("country", known ? p.Country : null), Nullable("paid", p.PaidAt),
            P("pend", p.Money == StoreMoney.Pending), P("used", p.Consumed), P("now", now));
        return row with { TransactionId = row.TransactionId ?? p.TransactionId, ConsumedAt = row.ConsumedAt ?? (p.Consumed ? now : null) };
    }

    private static Task<int> SetAsync(NpgsqlConnection c, NpgsqlTransaction tx, Row row, string set, CancellationToken ct, params NpgsqlParameter[] ps) =>
        ExecAsync(c, tx, $"UPDATE purchases SET {set} WHERE id = @id", ct, [.. ps, P("id", row.Id)]);

    private static string Due(PurchaseAlerts a) => $"alerts_due = alerts_due | {(int)a}, alerts_sent = alerts_sent & ~{(int)a}";
    private static string DueOnce(PurchaseAlerts a) => $"alerts_due = alerts_due | {(int)a}";

    /// <summary>Um lançamento de compra. <c>ref_id</c> é o id interno, nunca a mesa nem o número da loja.</summary>
    private static async Task MoveAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid user, long delta, long after, LedgerReason reason, Row row, string key, CancellationToken ct)
    {
        await ExecAsync(c, tx, "UPDATE wallets SET balance = @b, updated_at = now() WHERE user_id = @u", ct, P("b", after), P("u", user));
        await ExecAsync(c, tx, """
            INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key) VALUES (@u, @d, @b, @r, @ref, @k)
            """, ct, P("u", user), P("d", delta), P("b", after), P("r", reason), P("ref", row.Ref), P("k", key));
    }

    private static Task<int> FlagAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid? user, string kind, object details, DateTimeOffset now, CancellationToken ct) =>
        ExecAsync(c, tx, "INSERT INTO security_flags (user_id, kind, details, created_at) VALUES (@u, @k, @d, @now)", ct,
            Nullable("u", user), P("k", kind), new NpgsqlParameter("d", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(details, JsonSerializerOptions.Web) }, P("now", now));

    /// <summary>O comando do PO, na mesma transação. É também a fonte da lista que sai da VPS (03 §5.2).</summary>
    private static Task<int> AdminAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid? user, PurchaseOperator by, string command, Row? row, object? extra, DateTimeOffset now, CancellationToken ct) =>
        FlagAsync(c, tx, user, "purchase_admin", new
        {
            subject = row?.Ref ?? "compra", comando = command, compra = row?.Id, loja = row?.Store, transacao = row?.TransactionId,
            operador = by.Name, motivo = by.Reason, extra,
        }, now, ct);

    private static NpgsqlParameter Nullable<T>(string name, T? value) where T : struct =>
        new(name, value is null ? DBNull.Value : value) { NpgsqlDbType = typeof(T) == typeof(Guid) ? NpgsqlDbType.Uuid : typeof(T) == typeof(long) ? NpgsqlDbType.Bigint : NpgsqlDbType.TimestampTz };
    private static NpgsqlParameter NullText(string name, string? value) => new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };
    private static NpgsqlParameter Bytes(string name, byte[]? value) => new(name, NpgsqlDbType.Bytea) { Value = (object?)value ?? DBNull.Value };
}
