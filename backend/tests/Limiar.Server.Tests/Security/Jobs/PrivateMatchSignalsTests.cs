using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Pots;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Ads;
using Limiar.Server.Persistence;
using Limiar.Server.Purchases;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Security.Jobs;

/// <summary>
/// S1-T7b com PostgreSQL real: soma por mão privada, lote de 100 mãos, replay, mesa sumindo antes de HandEnded,
/// os 4 sinais próprios, alerta 4815 uma vez por dia, retenção de 30 d vs 180 d com <c>MoreSocial</c> e varredura de compra/reembolso
/// (PRV-23, PRV-24 e PRV-25).
/// </summary>
[Collection("pg")]
public sealed class PrivateMatchSignalsTests(PgContainerFixture pg)
{
    private static readonly StrengthWeights Weights = new(0.4, 0.6);

    private static PrivateSignalOptions TestThresholds() => new()
    {
        Pair24hChips = 1000, Pair7dChips = 3000,
        AllInCount24h = 3, AllInChips24h = 500,
        Split24hChips = 1500, Chain24hChips = 800,
        BotBridge24hChips = 600, BotGain24hChips = 2000, BotGain7dChips = 5000,
        PurchaseLossChips = 1000, PurchaseLossShare = 0.5,
        BankDailyLossAlert = 1000,
    };

    /// <summary>Resumo sintético de mão com resultado exato por assento (negativo: perdeu; positivo: ganhou).</summary>
    private static string HandJson(Guid handId, (int Seat, Guid? User, long Net, bool AllIn)[] seats)
    {
        var events = new List<object>();
        var posted = new List<object>();
        var winners = new List<object>();
        foreach (var (seat, _, net, allIn) in seats)
        {
            if (net < 0)
            {
                if (allIn)
                {
                    posted.Add(new { seat, amount = 10L, allIn = false, stack = -net - 10L });
                    events.Add(new { type = "BetPlaced", version = 2L, data = new { seat, chipsAdded = -net - 10L, stack = 0L } });
                }
                else
                {
                    posted.Add(new { seat, amount = -net, allIn = false, stack = 100L });
                }
            }
            else if (net > 0)
            {
                winners.Add(new { seat, amount = net });
            }
        }
        events.Insert(0, new { type = "AntesPosted", version = 1L, data = new { posted } });
        if (winners.Count > 0)
            events.Add(new { type = "PotsAwarded", version = 3L, data = new { pots = new[] { new { winners } } } });

        return JsonSerializer.Serialize(new
        {
            handId,
            handNumber = 1L,
            seats = seats.Select(s => new { seat = s.Seat, userId = s.User?.ToString("D"), bot = s.User is null }),
            events,
        });
    }

    [Fact(DisplayName = "PRV-23 soma por par e banca, resto, virada UTC, 100 mãos no lote, replay 3x, mesa removida e mão pública")]
    public async Task PRV_23_DailyFlowsBatchReplayAndSink()
    {
        // Exemplo exato de 03 §3.12.8: A −200, B −100, C +180, bots +120 → A→C 120, A→banca 80, B→C 60, B→banca 40.
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var sample = HandNets.Read(Guid.NewGuid(), HandJson(Guid.NewGuid(), [(0, a, -200, false), (1, b, -100, false), (2, c, 180, false), (3, null, 120, false)]))!;
        var flows = HandFlows.Of(sample);
        Assert.Equal(120, flows.Pairs[(a, c)]);
        Assert.Equal(60, flows.Pairs[(b, c)]);
        Assert.Equal(-80, flows.VsBots[a]);
        Assert.Equal(-40, flows.VsBots[b]);

        // Resto da divisão: A −100 dividido entre assento 1 (+1), assento 2 (+1) e banca (+1) → 34, 33, 33 (empate: menor assento, banca por último).
        var rem = HandNets.Read(Guid.NewGuid(), HandJson(Guid.NewGuid(), [(0, a, -100, false), (1, b, 100, false), (2, c, 100, false), (3, null, 100, false)]))!;
        var remFlows = HandFlows.Of(rem);
        Assert.Equal(34, remFlows.Pairs[(a, b)]);
        Assert.Equal(33, remFlows.Pairs[(a, c)]);
        Assert.Equal(-33, remFlows.VsBots[a]);

        // Banco real: virada UTC (23:59:59Z e 00:00:01Z), 100 mãos do mesmo par num lote só (SEC-S1-183), replay 3x, pública fora.
        await using var db = await pg.CreateAsync();
        var ua = Guid.Parse(await db.NewUserAsync(2000));
        var ub = Guid.Parse(await db.NewUserAsync(2000));
        var (low, high) = string.CompareOrdinal(ua.ToString("D"), ub.ToString("D")) < 0 ? (ua, ub) : (ub, ua);
        var worker = new PersistenceWorker(db.DataSource);

        var tBefore = new DateTimeOffset(2027, 1, 1, 23, 59, 59, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var tAfter = new DateTimeOffset(2027, 1, 2, 0, 0, 1, TimeSpan.Zero).ToUnixTimeMilliseconds();

        // Enfileira 100 mãos do mesmo par antes de iniciar o worker (mesmo lote → sem erro 21000!) + 1 na virada + 1 pública + 2 replays.
        var dupId = Guid.NewGuid();
        var dupJson = HandJson(dupId, [(0, ua, -10, false), (1, ub, 10, false)]);
        for (var i = 0; i < 100; i++)
        {
            var id = i == 0 ? dupId : Guid.NewGuid();
            var json = i == 0 ? dupJson : HandJson(id, [(0, ua, -10, false), (1, ub, 10, false)]);
            Assert.True(worker.TryEnqueue(new HandRecord(id, "tp1", "rookie", i + 1, 10, tBefore - 5000, tBefore, json, IsPrivate: true)));
        }
        // Regravar a mesma mão 3× (1 no lote + 2 depois) não soma de novo.
        Assert.True(worker.TryEnqueue(new HandRecord(dupId, "tp1", "rookie", 1, 10, tBefore - 5000, tBefore, dupJson, IsPrivate: true)));
        Assert.True(worker.TryEnqueue(new HandRecord(dupId, "tp1", "rookie", 1, 10, tBefore - 5000, tBefore, dupJson, IsPrivate: true)));
        // Mão às 00:00:01Z entra no dia 2027-01-02.
        var nextId = Guid.NewGuid();
        Assert.True(worker.TryEnqueue(new HandRecord(nextId, "tp1", "rookie", 101, 10, tAfter - 1000, tAfter,
            HandJson(nextId, [(0, ua, -50, false), (1, ub, 50, false)]), IsPrivate: true)));
        // Mão pública (IsPrivate = false) não entra nos diários privados.
        var pubId = Guid.NewGuid();
        Assert.True(worker.TryEnqueue(new HandRecord(pubId, "tpub", "rookie", 1, 10, tBefore - 5000, tBefore,
            HandJson(pubId, [(0, ua, -500, false), (1, ub, 500, false)]), IsPrivate: false)));

        await worker.StartAsync(CancellationToken.None);
        await worker.FlushAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(0, worker.Dropped);

        var col = low == ua ? "flow_low_to_high" : "flow_high_to_low";
        Assert.Equal(100, await db.ScalarAsync($"SELECT hands FROM private_pair_daily WHERE day_utc = '2027-01-01' AND user_low = '{low}' AND user_high = '{high}'"));
        Assert.Equal(1000, await db.ScalarAsync($"SELECT {col} FROM private_pair_daily WHERE day_utc = '2027-01-01' AND user_low = '{low}' AND user_high = '{high}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT hands FROM private_pair_daily WHERE day_utc = '2027-01-02' AND user_low = '{low}' AND user_high = '{high}'"));
        Assert.Equal(50, await db.ScalarAsync($"SELECT {col} FROM private_pair_daily WHERE day_utc = '2027-01-02' AND user_low = '{low}' AND user_high = '{high}'"));

        // HandHistorySink captura is_private no HandStarted mesmo se a mesa sumir do TableRegistry antes de HandEnded!
        var reg = new TableRegistry();
        reg.AddTable("tvanish", "rookie", null!, isPrivate: true);
        reg.SetSeat("tvanish", new RegisteredSeat(0, "p0", false, ua.ToString("D"), "Alfa"));
        reg.SetSeat("tvanish", new RegisteredSeat(1, "p1", false, ub.ToString("D"), "Bravo"));
        var worker2 = new PersistenceWorker(db.DataSource);
        var sink = new HandHistorySink(NullTableEventSink.Instance, worker2, reg);
        var hid = Guid.NewGuid();
        sink.Publish(new TableUpdate("tvanish", 1, tAfter + 1000, null!, [new HandStarted(hid, 1, 0, 1, 10, [0, 1], 30)]));
        reg.RemoveTable("tvanish"); // mesa sumiu antes do fim da mão!
        sink.Publish(new TableUpdate("tvanish", 2, tAfter + 2000, null!,
        [
            new AntesPosted([new AntePost(0, 10, false, 190), new AntePost(1, 10, false, 190)]),
            new PotsAwarded(false, [new PotAward(0, 20, [0, 1], [new SeatAmount(1, 20)])], [new SeatAmount(0, 190), new SeatAmount(1, 210)]),
            new HandEnded(hid, tAfter + 5000),
        ]));
        await worker2.StartAsync(CancellationToken.None);
        await worker2.FlushAsync(CancellationToken.None);
        await worker2.StopAsync(CancellationToken.None);
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM hand_history WHERE hand_id = '{hid}' AND is_private"));
        Assert.Equal(2, await db.ScalarAsync($"SELECT hands FROM private_pair_daily WHERE day_utc = '2027-01-02' AND user_low = '{low}' AND user_high = '{high}'"));
    }

    [Fact(DisplayName = "PRV-24 todos os sinais no limite e 1 ficha abaixo, compra/reembolso com entry_via, 4815 uma vez por dia")]
    public async Task PRV_24_PrivateSignalsAndBankAlert4815()
    {
        var o = TestThresholds();
        var now = new DateTimeOffset(2027, 1, 1, 15, 0, 0, TimeSpan.Zero);
        var (a, b, c, d) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        PrivateHand Make(string table, DateTimeOffset at, params (int Seat, Guid? User, long Net, bool AllIn)[] seats)
        {
            var id = Guid.NewGuid();
            return new(HandNets.Read(id, HandJson(id, seats))!, table, at);
        }

        // Pair24h: soma 3 salas (400 + 350 + 250 = 1.000 marca; 999 não marca).
        Assert.Empty(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -400, false), (1, b, 400, false)),
             Make("t2", now.AddHours(-2), (0, a, -350, false), (1, b, 350, false)),
             Make("t3", now.AddHours(-3), (0, a, -249, false), (1, b, 249, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -400, false), (1, b, 400, false)),
             Make("t2", now.AddHours(-2), (0, a, -350, false), (1, b, 350, false)),
             Make("t3", now.AddHours(-3), (0, a, -250, false), (1, b, 250, false))], now, o),
            f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"24h:{a:N}>{b:N}");

        // Pair7d: 3.000 em 5 dias marca; 2.999 não.
        Assert.Empty(PrivateMatchRules.Find(
            [Make("t1", now.AddDays(-2), (0, a, -1500, false), (1, b, 1500, false)),
             Make("t2", now.AddDays(-4), (0, a, -1499, false), (1, b, 1499, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find(
            [Make("t1", now.AddDays(-2), (0, a, -1500, false), (1, b, 1500, false)),
             Make("t2", now.AddDays(-4), (0, a, -1500, false), (1, b, 1500, false))], now, o),
            f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"7d:{a:N}>{b:N}");

        // AllIn: 3 all-ins somando 500 marca; 499 ou 2 all-ins não.
        Assert.Empty(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -200, true), (1, b, 200, false)),
             Make("t2", now.AddHours(-2), (0, a, -200, true), (1, b, 200, false)),
             Make("t3", now.AddHours(-3), (0, a, -99, true), (1, b, 99, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -200, true), (1, b, 200, false)),
             Make("t2", now.AddHours(-2), (0, a, -200, true), (1, b, 200, false)),
             Make("t3", now.AddHours(-3), (0, a, -100, true), (1, b, 100, false))], now, o),
            f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"allin:{a:N}>{b:N}");

        // Split (in e out): 750 + 750 = 1.500 marca; 750 + 749 não.
        Assert.Empty(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -750, false), (1, c, 750, false)),
             Make("t2", now.AddHours(-2), (0, b, -749, false), (1, c, 749, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -750, false), (1, c, 750, false)),
             Make("t2", now.AddHours(-2), (0, b, -750, false), (1, c, 750, false))], now, o),
            f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"in:{c:N}");

        // Chain: A→B 800 e B→C 800 marca; 799 não.
        Assert.Empty(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -800, false), (1, b, 800, false)),
             Make("t2", now.AddHours(-2), (0, b, -799, false), (1, c, 799, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -800, false), (1, b, 800, false)),
             Make("t2", now.AddHours(-2), (0, b, -800, false), (1, c, 800, false))], now, o),
            f => f.Kind == PrivateMatchRules.Chain && f.Subject == $"{a:N}>{b:N}>{c:N}");

        // BotBridge: A perde 600 para a banca e B ganha 600 da banca na mesma mesa → marca; 599 não.
        Assert.Empty(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -600, false), (1, null, 600, false)),
             Make("t1", now.AddHours(-1).AddMinutes(1), (0, b, 599, false), (1, null, -599, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find(
            [Make("t1", now.AddHours(-1), (0, a, -600, false), (1, null, 600, false)),
             Make("t1", now.AddHours(-1).AddMinutes(1), (0, b, 600, false), (1, null, -600, false))], now, o),
            f => f.Kind == PrivateMatchRules.Bot && f.Subject == $"bridge:{a:N}>{b:N}");

        // BotGain 24h (2.000) e 7d (5.000).
        Assert.Empty(PrivateMatchRules.Find([Make("t1", now.AddHours(-1), (0, d, 1999, false), (1, null, -1999, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find([Make("t1", now.AddHours(-1), (0, d, 2000, false), (1, null, -2000, false))], now, o),
            f => f.Kind == PrivateMatchRules.Bot && f.Subject == $"gain24h:{d:N}");

        // Integração com PostgreSQL real: SecurityJobsService + TransferSuspect + 4815 uma vez por dia + mesa órfã ignorada!
        await using var db = await pg.CreateAsync();
        var u1 = Guid.Parse(await db.NewUserAsync(2000));
        var u2 = Guid.Parse(await db.NewUserAsync(2000));
        var u3 = Guid.Parse(await db.NewUserAsync(2000));

        // Compra + entrada privada (host/link/invite) + mesa órfã sem mão gravada.
        await db.ExecAsync($"""
            INSERT INTO purchases (user_id, store, sku, chips, state, credited_at, store_transaction_id, store_checked_at)
            VALUES ('{u1}', 'google', 'chips_5k', 5000, 'credited', now() - interval '2 hours', 'tx-p1', now());
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via)
            VALUES ('tm1', '{u1}', '{u2}', 'link'), ('tm1', '{u2}', '{u2}', 'host'), ('tm1', '{u3}', '{u2}', 'invite'),
                   ('torphan', '{u1}', '{u2}', 'link');
            """);
        var purchaseId = await db.ScalarAsync("SELECT id FROM purchases WHERE store_transaction_id = 'tx-p1'");

        var worker = new PersistenceWorker(db.DataSource);
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // u1 perde 600 para u2 e 400 para u3 (total 1.000 = PurchaseLossChips), e u2 ganha 1.000 dos bots (banca perde 1.000 = BankDailyLossAlert).
        worker.TryEnqueue(new HandRecord(Guid.NewGuid(), "tm1", "rookie", 1, 10, nowMs - 2000, nowMs - 1000,
            HandJson(Guid.NewGuid(), [(0, u1, -600, false), (1, u2, 600, false)]), IsPrivate: true));
        worker.TryEnqueue(new HandRecord(Guid.NewGuid(), "tm1", "rookie", 2, 10, nowMs - 1500, nowMs - 500,
            HandJson(Guid.NewGuid(), [(0, u1, -400, false), (1, u3, 400, false)]), IsPrivate: true));
        worker.TryEnqueue(new HandRecord(Guid.NewGuid(), "tm1", "rookie", 3, 10, nowMs - 1200, nowMs - 200,
            HandJson(Guid.NewGuid(), [(0, u2, 1000, false), (1, null, -1000, false)]), IsPrivate: true));
        await worker.StartAsync(CancellationToken.None);
        await worker.FlushAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        var purchaseStore = new PgPurchaseStore(db.DataSource);
        var transfer = new TransferSuspect(db.DataSource, purchaseStore, o);
        // Varredura de reembolso (purchaseId != null) acha private_purchase_transfer com trigger='refund', entry_via e sem mesa órfã!
        var refundFlags = await transfer.FindAsync(DateTimeOffset.UtcNow, purchaseId, CancellationToken.None);
        var pf = Assert.Single(refundFlags, f => f.Kind == PrivateMatchRules.Purchase);
        var pfJson = JsonSerializer.Serialize(pf.Details);
        Assert.Contains("\"trigger\":\"refund\"", pfJson);
        Assert.Contains("\"via\":\"link\"", pfJson);
        Assert.Contains("\"via\":\"invite\"", pfJson);
        Assert.DoesNotContain("torphan", pfJson);

        // Rodada dos jobs: gera private_purchase_transfer, private_bank_loss e EventId 4815 uma vez por dia; não muda users.status.
        var log = new EventCaptureLogger<SecurityJobsService>();
        var jobs = new SecurityJobsService(new PgSecurityJobStore(db.DataSource), new SsvSignalCollector(),
            new SecurityJobsOptions(), Weights, TimeProvider.System, log, transfer, o);
        var run1 = await jobs.RunOnceAsync(CancellationToken.None);
        Assert.True(run1.Inserted >= 2);
        var alert = Assert.Single(log.Events, e => e.EventId.Id == 4815 && e.Level == LogLevel.Critical);
        Assert.Equal("PrivateBankDailyLoss", alert.EventId.Name);
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM security_flags WHERE kind = 'private_bank_loss'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = 'private_purchase_transfer' AND user_id = '{u1}'"));

        // 2ª rodada no mesmo dia: 4815 NÃO repete!
        var run2 = await jobs.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, run2.Inserted);
        Assert.Single(log.Events, e => e.EventId.Id == 4815);
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM users WHERE status <> 'active'"));
    }

    private sealed class EventCaptureLogger<T> : ILogger<T>
    {
        public readonly List<(LogLevel Level, EventId EventId, string Message)> Events = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Events.Add((logLevel, eventId, formatter(state, exception)));
    }

    [Fact(DisplayName = "PRV-25 hand_history sai em 30 d sem levar diários; 3 tabelas saem em 180 d em lotes (MoreSocial)")]
    public async Task PRV_25_Retention30dVs180dBatchedPurge()
    {
        await using var db = await pg.CreateAsync();
        var u1 = Guid.Parse(await db.NewUserAsync(2000));
        var u2 = Guid.Parse(await db.NewUserAsync(2000));
        var (low, high) = string.CompareOrdinal(u1.ToString("D"), u2.ToString("D")) < 0 ? (u1, u2) : (u2, u1);

        // Mão de 35 dias atrás + registros de 35 dias (ficam!) + 3 registros vencidos (> 180 dias) em cada tabela.
        await db.ExecAsync($$"""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary, is_private)
            VALUES (gen_random_uuid(), 't35', 'rookie', 1, 10, now() - interval '35 days', now() - interval '35 days', '{"events":[]}'::jsonb, true);
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via, created_at) VALUES
              ('t35', '{{u1}}', '{{u1}}', 'host', now() - interval '35 days'),
              ('told1', '{{u1}}', '{{u1}}', 'host', now() - interval '4325 hours'),
              ('told2', '{{u1}}', '{{u1}}', 'link', now() - interval '4326 hours'),
              ('told3', '{{u1}}', '{{u1}}', 'invite', now() - interval '4327 hours');
            INSERT INTO private_pair_daily (day_utc, user_low, user_high, hands, flow_low_to_high, flow_high_to_low) VALUES
              ((now() AT TIME ZONE 'UTC')::date - 35, '{{low}}', '{{high}}', 1, 50, 0),
              ((now() AT TIME ZONE 'UTC')::date - 181, '{{low}}', '{{high}}', 1, 50, 0),
              ((now() AT TIME ZONE 'UTC')::date - 182, '{{low}}', '{{high}}', 1, 50, 0),
              ((now() AT TIME ZONE 'UTC')::date - 183, '{{low}}', '{{high}}', 1, 50, 0);
            INSERT INTO private_bot_daily (day_utc, user_id, hands, net_vs_bots) VALUES
              ((now() AT TIME ZONE 'UTC')::date - 35, '{{u1}}', 1, -10),
              ((now() AT TIME ZONE 'UTC')::date - 181, '{{u1}}', 1, -10),
              ((now() AT TIME ZONE 'UTC')::date - 182, '{{u1}}', 1, -10),
              ((now() AT TIME ZONE 'UTC')::date - 183, '{{u1}}', 1, -10);
            """);

        // Retenção de 30 dias apaga hand_history, mas NÃO toca nas 3 tabelas privadas.
        var retention = new HandHistoryRetentionService(db.DataSource, new HandHistoryRetentionOptions(), TimeProvider.System);
        Assert.Equal(1, await retention.RunOnceAsync(CancellationToken.None));
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM hand_history"));
        Assert.Equal(4, await db.ScalarAsync("SELECT count(*) FROM private_table_entries"));
        Assert.Equal(4, await db.ScalarAsync("SELECT count(*) FROM private_pair_daily"));
        Assert.Equal(4, await db.ScalarAsync("SELECT count(*) FROM private_bot_daily"));

        // Limpeza diária (AccountStore.PurgeAsync, lote = 2) apaga em lotes e sinaliza MoreSocial = true enquanto houver linha vencida!
        var store = new PgAccountStore(db.DataSource);
        var first = await store.PurgeAsync(batch: 2);
        Assert.True(first.MoreSocial);
        Assert.Equal(2, await db.ScalarAsync("SELECT count(*) FROM private_table_entries"));
        Assert.Equal(2, await db.ScalarAsync("SELECT count(*) FROM private_pair_daily"));
        Assert.Equal(2, await db.ScalarAsync("SELECT count(*) FROM private_bot_daily"));

        var second = await store.PurgeAsync(batch: 2);
        Assert.False(second.MoreSocial);
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM private_table_entries"));
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM private_pair_daily"));
        Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM private_bot_daily"));
    }
}
