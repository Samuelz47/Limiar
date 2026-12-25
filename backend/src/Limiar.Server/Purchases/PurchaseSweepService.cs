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
    private readonly Dictionary<string, DateTimeOffset> _complete = [], _lateLogged = [];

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

    /// <summary>Uma rodada: pendentes e consumos sempre; listas das lojas de hora em hora e no boot; creditadas uma vez por dia.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var p in await store.ListPendingAsync(ct)) await QueryAsync(p, ct);
        foreach (var p in await store.ListToConsumeAsync(ct))
            if (purchases.Client(p.Store) is { } client) await purchases.ConsumeAsync(client, p.Id, p.Sku, p.Token!, ct);

        if (now - _listsAt >= TimeSpan.FromHours(1))
        {
            var boot = _listsAt == DateTimeOffset.MinValue;
            foreach (var p in await store.ListRefundingAsync(ct)) await QueryAsync(p, ct);
            foreach (var name in Stores) await ListsAsync(name, now, boot ? RefundWindow : PaidWindow, ct);
            _listsAt = now;
        }
        if (now - _creditedAt >= TimeSpan.FromDays(1))
        {
            foreach (var p in await store.ListCreditedAsync(now - RefundWindow, ct)) await QueryAsync(p, ct);
            _creditedAt = now;
        }
        await store.MarkOverdueAsync(now, ct);
        await purchases.FlushAlertsAsync(ct);
    }

    private async Task QueryAsync(PurchaseRef p, CancellationToken ct)
    {
        if ((p.Store == StorePurchase.Google ? p.Token : p.TransactionId) is { } proof) await purchases.ProcessAsync(p.Store, proof, false, ct);
    }

    private async Task ListsAsync(string name, DateTimeOffset now, TimeSpan paidWindow, CancellationToken ct)
    {
        if (purchases.Client(name) is not { } client)
        {
            // A loja que perdeu a configuração não para em silêncio (SEC-R244-09).
            if (await store.HasPurchasesAsync(name, ct)) Late(name, "sem configuração", now);
            return;
        }
        _complete.TryAdd(name, now);
        var refunds = await client.ListRefundsAsync(now - RefundWindow, ct);
        var paid = await client.ListPaidAsync(now - paidWindow, ct);
        var ok = refunds.Complete && paid.Complete;
        foreach (var proof in refunds.Proofs)
        {
            var state = await StateAsync(name, proof, ct);
            // No Google só reembolso aparece aqui; na Apple também o desfeito, então a reembolsada é consultada de novo.
            if (state is "voided" or "refunded" or "rejected" && name == StorePurchase.Google) continue;
            ok &= (await purchases.ProcessAsync(name, proof, name == StorePurchase.Google, ct)).Verdict != StoreVerdict.Unavailable;
        }
        foreach (var proof in paid.Proofs)
            if (await StateAsync(name, proof, ct) is null or "pending" or "canceled")
                ok &= (await purchases.ProcessAsync(name, proof, false, ct)).Verdict != StoreVerdict.Unavailable;
        if (ok) _complete[name] = now;
        else if (now - _complete[name] >= LateAfter) Late(name, "a loja não responde", now);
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
