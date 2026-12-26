using System.Collections.Concurrent;
using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Wallet;

namespace Limiar.Server.Purchases;

/// <summary>O que o app fica sabendo. <c>Verdict</c> diferente de <c>Found</c>: nada foi gravado.</summary>
public sealed record ConfirmResult(StoreVerdict Verdict, ChipPurchaseResult? Result = null);

/// <summary>
/// Compra de fichas (03 §3.9): consulta a loja <b>antes</b> de abrir transação, aplica o que ela disse e faz o que vem depois do COMMIT
/// (consumo no Google, alertas). App, aviso e varredura entram todos por <see cref="ProcessAsync"/>.
/// </summary>
public sealed class PurchaseService(
    PgPurchaseStore store, IEnumerable<IStorePurchaseClient> clients, EconomyConfig economy, TransferSuspect transfers, PgSecurityJobStore flags,
    TimeProvider time, ILogger<PurchaseService> log, PgWalletService? wallet = null)
{
    private static readonly TimeSpan ForgedLogEvery = TimeSpan.FromMinutes(1), HourlyLogEvery = TimeSpan.FromHours(1);
    private readonly Dictionary<string, IStorePurchaseClient> _clients = clients.ToDictionary(c => c.Store);
    private readonly SemaphoreSlim _calls = new(24, 24);
    private readonly SemaphoreSlim _alerts = new(1, 1);
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Logged)> _forged = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _hourly = new();

    public PurchaseLimits Limits { get; } = LimitsOf(economy);

    /// <summary>
    /// Só a api escreve os alertas: o monitor lê o log dela. Um comando do PO é outro processo, e o que ele deixa devido sai na próxima
    /// varredura da api.
    /// </summary>
    public bool WritesAlerts { get; init; } = true;

    public static PurchaseLimits LimitsOf(EconomyConfig economy)
    {
        ArgumentNullException.ThrowIfNull(economy);
        var s = economy.ChipStore;
        return new PurchaseLimits(s.Packs.ToDictionary(p => p.Sku, p => (long)p.Chips), s.RefundAbuse.Count, TimeSpan.FromDays(s.RefundAbuse.WindowDays),
            TimeSpan.FromDays(s.NewBuyerGuard.AccountDays), s.NewBuyerGuard.MaxPurchases, TimeSpan.FromHours(s.NewBuyerGuard.PerHours),
            TimeSpan.FromMinutes(s.NewBuyerGuard.OpenIntentMinutes), s.RefundNoQuestionsDays, s.LargeDebtAlertChips, s.SandboxReviewDailyChips);
    }

    public bool IsConfigured(string name) => _clients.ContainsKey(name);
    public IStorePurchaseClient? Client(string name) => _clients.GetValueOrDefault(name);

    /// <summary>
    /// Consulta e aplica. <paramref name="voided"/>: a transação veio da lista de anuladas do Google, que vale como reembolso mesmo que o
    /// pedido ainda diga "pago" (contestação no cartão). <paramref name="presenter"/>: a conta cujo app trouxe a transação; aviso, varredura e
    /// comando não têm uma.
    /// </summary>
    public async Task<ConfirmResult> ProcessAsync(string name, string proof, bool voided, CancellationToken ct, Guid? presenter = null)
    {
        if (Client(name) is not { } client) return new ConfirmResult(StoreVerdict.Unavailable);
        if (!client.IsProof(proof)) return new ConfirmResult(StoreVerdict.Invalid);
        if (!await _calls.WaitAsync(0, ct)) return new ConfirmResult(StoreVerdict.Unavailable);
        StoreAnswer answer;
        try
        {
            var sandbox = name == StorePurchase.Apple && (await store.GetSettingsAsync(ct)).SandboxUntil > time.GetUtcNow();
            answer = await client.QueryAsync(proof, sandbox, ct);
        }
        finally { _calls.Release(); }
        // Paga na Apple e sem o valor: lá o dinheiro não volta sozinho, e sem linha no banco só este alerta chega ao PO (SEC-R255-04).
        if (answer is { Verdict: StoreVerdict.Unavailable, Purchase: { Store: StorePurchase.Apple, IsTest: false } }) LogHourly(name, PurchaseLog.WithoutPrice);
        if (answer.Purchase is not { } p || (answer.Verdict != StoreVerdict.Found && !voided)) return new ConfirmResult(answer.Verdict);
        if (voided && p is { Store: StorePurchase.Google, TransactionId: not null, Money: StoreMoney.Paid or StoreMoney.Unsettled }) p = p with { Money = StoreMoney.Refunded };

        var start = wallet?.BeginBalanceChange() ?? 0;
        var r = await store.ApplyAsync(p, time.GetUtcNow(), Limits, ct, presenter);
        if (r is { UserId: { } user, Balance: { } balance }) wallet?.NotifyBalance(user, balance, start);
        switch (r.Outcome)
        {
            case ChipPurchaseOutcome.Credited: PurchaseLog.Credited(log, r.Id!.Value, r.Chips, r.DebtPaid); break;
            case ChipPurchaseOutcome.UnknownSku: LogHourly(name, PurchaseLog.UnknownSku); return new ConfirmResult(StoreVerdict.Unavailable, r);
            case ChipPurchaseOutcome.Unsettled: return new ConfirmResult(StoreVerdict.Unavailable, r);
            case ChipPurchaseOutcome.Refunded when r.Reason == "google_paid_after_refund": PurchaseLog.PaidAfterRefund(log, r.Id!.Value); break;
        }
        // O efeito já está gravado: o resto não falha a resposta, e a varredura o termina.
        try
        {
            if (r.NeedsConsume) await ConsumeAsync(client, r.Id!.Value, p.Sku, proof, ct);
            await FlushAlertsAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { PurchaseLog.SweepFailed(log, ex); }
        return new ConfirmResult(StoreVerdict.Found, r);
    }

    public async Task ConsumeAsync(IStorePurchaseClient client, long id, string sku, string proof, CancellationToken ct)
    {
        if (await client.ConsumeAsync(sku, proof, ct)) await store.MarkConsumedAsync(id, time.GetUtcNow(), ct);
    }

    /// <summary>
    /// Escreve os alertas que as transações deixaram devidos. Uma vez por alerta neste processo; se ele cair entre o log e a marca, repete:
    /// melhor avisar duas vezes do que nenhuma. Um que falha não segura os outros; <c>false</c> = algum falhou.
    /// </summary>
    public async Task<bool> FlushAlertsAsync(CancellationToken ct)
    {
        if (!WritesAlerts) return true;
        var ok = true;
        await _alerts.WaitAsync(ct);
        try
        {
            foreach (var a in await store.ListAlertsAsync(transferChecks: false, ct))
            {
                try
                {
                    PurchaseLog.Write(log, a);
                    await store.MarkAlertsAsync(a.Id, a.Due, ct: ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { PurchaseLog.SweepFailed(log, ex); ok = false; }
            }
        }
        finally { _alerts.Release(); }
        return ok;
    }

    /// <summary>
    /// Cálculo de repasse que os reembolsos deixaram devido (03 §3.9.8). Só a varredura o faz: numa base grande demora, e não pode ficar
    /// dentro do pedido de um jogador nem segurar os alertas.
    /// </summary>
    public async Task<bool> CheckTransfersAsync(CancellationToken ct)
    {
        var ok = true;
        foreach (var a in await store.ListAlertsAsync(transferChecks: true, ct))
        {
            try
            {
                var now = time.GetUtcNow();
                var found = await transfers.FindAsync(now, a.Id, ct);
                if (found.Count > 0) await flags.InsertNewAsync(found, now, ct);
                await store.MarkAlertsAsync(a.Id, PurchaseAlerts.TransferCheck, found.Count > 0 ? PurchaseAlerts.TransferSuspect : PurchaseAlerts.None, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { PurchaseLog.SweepFailed(log, ex); ok = false; }
        }
        return ok;
    }

    /// <summary>Recibo ou aviso que não é da loja: contado em memória e registrado no máximo uma vez por minuto (SEC-R220-02).</summary>
    public void CountForged(string name, string what)
    {
        var now = time.GetUtcNow();
        var key = name + "/" + what;
        var state = _forged.AddOrUpdate(key, _ => (1, DateTimeOffset.MinValue), (_, s) => (s.Count + 1, s.Logged));
        if (now - state.Logged < ForgedLogEvery || !_forged.TryUpdate(key, (0, now), state)) return;
        PurchaseLog.Forged(log, state.Count, what, name);
    }

    /// <summary>Alerta sem linha no banco: no máximo um por hora, por loja e motivo.</summary>
    private void LogHourly(string name, Action<ILogger, string> write)
    {
        var now = time.GetUtcNow();
        var key = name + "/" + write.Method.Name;
        if (_hourly.TryGetValue(key, out var last) ? now - last >= HourlyLogEvery && _hourly.TryUpdate(key, now, last) : _hourly.TryAdd(key, now)) write(log, name);
    }
}
