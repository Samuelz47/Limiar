using Limiar.Persistence;

namespace Limiar.Server.Purchases;

/// <summary>Ritmo da varredura (<c>Purchases:Sweep</c>). Desligar só em teste.</summary>
public sealed class PurchaseSweepOptions
{
    public const string Section = "Purchases:Sweep";
    public bool Enabled { get; set; } = true;
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Varredura (03 §3.9.7): relê a janela inteira a cada rodada e pula o que já está aplicado, sem cursor gravado. É a segunda via dos
/// avisos da loja, o que retoma um consumo que falhou e quem escreve o alerta que um processo caído deixou devido.
/// </summary>
public sealed class PurchaseSweepService(PurchaseService purchases, PgPurchaseStore store, PurchaseSweepOptions options, TimeProvider time, ILogger<PurchaseSweepService> log) : BackgroundService
{
    private static readonly string[] Stores = [StorePurchase.Google, StorePurchase.Apple];
    private static readonly TimeSpan RefundWindow = TimeSpan.FromDays(30), PaidWindow = TimeSpan.FromDays(3), LateAfter = TimeSpan.FromHours(24);
    private DateTimeOffset _listsAt = DateTimeOffset.MinValue, _creditedAt = DateTimeOffset.MinValue;
    private readonly Dictionary<string, DateTimeOffset> _complete = [], _lateFrom = [], _lateLogged = [];
    private List<PurchaseRef> _recheck = []; // creditadas cuja reconsulta falhou: de hora em hora, até passar
    private bool _stepFailed; // prazos, repasse ou alertas falharam desde a última hora: não é de uma loja só, conta para as duas

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        try
        {
            await Task.Delay(options.InitialDelay, time, stoppingToken);
            using var timer = new PeriodicTimer(options.Interval, time);
            do
            {
                try { await RunOnceAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { PurchaseLog.SweepFailed(log, ex); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>
    /// Uma rodada: pendentes e consumos sempre; listas das lojas de hora em hora e no boot; creditadas uma vez por dia. Cada item e cada
    /// passo falham sozinhos (SEC-R246-01): os outros seguem, e a loja do que falhou fica com a varredura incompleta.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var bad = new HashSet<string>();
        await EachAsync(bad, () => store.ListPendingAsync(ct), async p => await QueryAsync(p, now, ct), ct);
        await EachAsync(bad, () => store.ListToConsumeAsync(ct), async p =>
        {
            if (purchases.Client(p.Store) is { } client) await purchases.ConsumeAsync(client, p.Id, p.Sku, p.Token!, ct);
            return true; // consumo que não sai tem o próprio alerta (4808)
        }, ct);

        if (now - _listsAt >= TimeSpan.FromHours(1))
        {
            _listsAt = now;
            await EachAsync(bad, () => store.ListRefundingAsync(ct), async p => await QueryAsync(p, now, ct), ct);
            var again = _recheck;
            _recheck = await EachAsync(bad, () => Task.FromResult(again), async p => await QueryAsync(p, now, ct), ct) ?? again;
            if (now - _creditedAt >= TimeSpan.FromDays(1))
            {
                var failed = await EachAsync(bad, () => store.ListCreditedAsync(now - RefundWindow, ct), async p => await QueryAsync(p, now, ct), ct);
                if (failed is not null) (_recheck, _creditedAt) = (failed, now); // sem a lista, tenta de novo na próxima hora
            }
            if (_stepFailed) bad.UnionWith(Stores);
            _stepFailed = false;
            foreach (var name in Stores) await ListsAsync(name, now, bad, ct);
        }
        _stepFailed |= !await StepAsync(async () => { await store.MarkOverdueAsync(now, ct); return true; }, ct);
        _stepFailed |= !await StepAsync(() => purchases.CheckTransfersAsync(ct), ct);
        _stepFailed |= !await StepAsync(() => purchases.FlushAlertsAsync(ct), ct);
    }

    /// <summary><c>false</c>: falhou, e já está no log.</summary>
    private async Task<bool> StepAsync(Func<Task<bool>> step, CancellationToken ct)
    {
        try { return await step(); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            PurchaseLog.SweepFailed(log, ex);
            return false;
        }
    }

    /// <summary>Passa por todos; devolve os que falharam e marca a loja deles. <c>null</c>: nem a lista veio.</summary>
    private async Task<List<PurchaseRef>?> EachAsync(HashSet<string> bad, Func<Task<List<PurchaseRef>>> list, Func<PurchaseRef, Task<bool>> item, CancellationToken ct)
    {
        List<PurchaseRef> all = [], failed = [];
        if (!await StepAsync(async () => { all = await list(); return true; }, ct))
        {
            bad.UnionWith(Stores);
            return null;
        }
        foreach (var p in all)
            if (!await StepAsync(() => item(p), ct))
            {
                failed.Add(p);
                bad.Add(p.Store);
            }
        return failed;
    }

    private async Task<bool> QueryAsync(PurchaseRef p, DateTimeOffset now, CancellationToken ct)
    {
        if ((p.Store == StorePurchase.Google ? p.Token : p.TransactionId) is not { } proof) return true;
        if (purchases.Client(p.Store) is null) return true; // loja sem chaves: o 4809 já avisa
        var r = await purchases.ProcessAsync(p.Store, proof, false, ct);
        if (r.Verdict == StoreVerdict.Invalid) await store.CancelLostPendingAsync(p.Id, now, ct);
        return Answered(r);
    }

    /// <summary>Pedido que o Google ainda está fechando foi respondido; só não há o que fazer agora.</summary>
    private static bool Answered(ConfirmResult r) => r.Verdict != StoreVerdict.Unavailable || r.Result?.Outcome == ChipPurchaseOutcome.Unsettled;

    private async Task ListsAsync(string name, DateTimeOffset now, HashSet<string> bad, CancellationToken ct)
    {
        if (purchases.Client(name) is not { } client)
        {
            // A loja que perdeu a configuração não para em silêncio (SEC-R244-09).
            await StepAsync(async () =>
            {
                if (await store.HasPurchasesAsync(name, ct)) Late(name, "sem configuração", now);
                return true;
            }, ct);
            return;
        }
        _lateFrom.TryAdd(name, now);
        // Até a 1ª varredura completa vale a janela inteira; depois, 3 dias mais o tempo sem completar (SEC-R246-05).
        var paidWindow = _complete.TryGetValue(name, out var last) && PaidWindow + (now - last) < RefundWindow ? PaidWindow + (now - last) : RefundWindow;
        var ok = !bad.Contains(name);
        ok &= await StepAsync(async () =>
        {
            var refunds = await client.ListRefundsAsync(now - RefundWindow, ct);
            var all = refunds.Complete;
            foreach (var proof in refunds.Proofs)
                all &= await StepAsync(async () =>
                {
                    var state = await StateAsync(name, proof, ct);
                    // No Google só reembolso aparece aqui; na Apple também o desfeito, então a reembolsada é consultada de novo.
                    return state is "voided" or "refunded" or "rejected" && name == StorePurchase.Google
                        || Answered(await purchases.ProcessAsync(name, proof, name == StorePurchase.Google, ct));
                }, ct);
            return all;
        }, ct);
        ok &= await StepAsync(async () =>
        {
            var paid = await client.ListPaidAsync(now - paidWindow, ct);
            var all = paid.Complete;
            foreach (var proof in paid.Proofs)
                all &= await StepAsync(async () => await StateAsync(name, proof, ct) is not (null or "pending" or "canceled")
                    || Answered(await purchases.ProcessAsync(name, proof, false, ct)), ct);
            return all;
        }, ct);
        if (ok) _complete[name] = _lateFrom[name] = now;
        else if (now - _lateFrom[name] >= LateAfter) Late(name, "a loja não responde ou uma compra falha sempre; veja 4813 e 4814", now);
    }

    private Task<string?> StateAsync(string name, string proof, CancellationToken ct) =>
        name == StorePurchase.Google ? store.GetStateAsync(name, null, proof, ct) : store.GetStateAsync(name, proof, null, ct);

    private void Late(string name, string reason, DateTimeOffset now)
    {
        if (_lateLogged.TryGetValue(name, out var last) && now - last < LateAfter) return;
        _lateLogged[name] = now;
        PurchaseLog.SweepLate(log, name, reason);
    }
}
