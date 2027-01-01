using System.Text.Json;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Persistence;
using Limiar.Server.Ads;
using Limiar.Server.Config;
using Limiar.Server.Persistence;
using Limiar.Server.Purchases;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.PrivateMatch;

/// <summary>
/// PRV-28 / PRV-24: avaliação determinística dos 4 sinais <c>private_*</c> (<see cref="PrivateMatchRules"/> real +
/// <see cref="TableEngine"/>/<see cref="BotPolicy"/> reais + PostgreSQL 17 real): fronteira <c>L</c> vs <c>L − 1</c>,
/// alerta <c>4815</c>, regras transversais e medição de acerto (≥ 95%) e falso positivo (&lt; 1%) por <c>kind</c>.
/// Limiares explícitos de ensaio — nunca valores secretos de produção.
/// </summary>
[Collection("pg")]
public sealed class PrivateMatchSignalsEvaluationTests(PgContainerFixture pg, ITestOutputHelper output)
{
    private static readonly TableConfig PrivateConfig = new(10, 200, 200);
    private static readonly LimiarConfig Config = LimiarConfig.Load(Path.Combine(AppContext.BaseDirectory, "config"));
    private static readonly BotPolicy Policy = new(Config.Bots);
    private static readonly StrengthWeights Weights = Config.Bots.Strength;

    /// <summary>Limiares explícitos de ensaio para PRV-28 (fora da configuração de produção).</summary>
    private static PrivateSignalOptions TrialThresholds() => new()
    {
        Pair24hChips = 1000,
        Pair7dChips = 3000,
        AllInCount24h = 3,
        AllInChips24h = 500,
        Split24hChips = 1500,
        Chain24hChips = 800,
        BotBridge24hChips = 600,
        BotGain24hChips = 2000,
        BotGain7dChips = 5000,
        PurchaseLossChips = 1000,
        PurchaseLossShare = 0.5,
        BankDailyLossAlert = 1500,
    };

    [Fact(DisplayName = "PRV-24/PRV-28 fronteira L vs L-1 dos 4 sinais private_*, órfãos, dedup, sem auto-ban e alerta 4815 no PG real")]
    public async Task PRV_28_Boundary_L_vs_LMinus1_AndAlert4815_InRealPostgres()
    {
        var o = TrialThresholds();
        var now = new DateTimeOffset(2027, 1, 1, 18, 0, 0, TimeSpan.Zero);

        // 1. Fronteiras L vs L-1 puras para todas as sub-regras dos 4 sinais.
        var (a, b, c, d) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        static PrivateHand H(string t, DateTimeOffset at, params (int Seat, Guid? User, long Net, bool AllIn)[] seats)
        {
            var id = Guid.NewGuid();
            return new(HandNets.Read(id, SyntheticHandJson(id, seats))!, t, at);
        }

        // private_pair_transfer: 24h (1000 vs 999), 7d (3000 vs 2999), allin (3 & 500 vs 499 / 2), split in/out (1500 vs 1499).
        Assert.Empty(PrivateMatchRules.Find([H("t1", now.AddHours(-1), (0, a, -999, false), (1, b, 999, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find([H("t1", now.AddHours(-1), (0, a, -400, false), (1, b, 400, false)), H("t2", now.AddHours(-2), (0, a, -600, false), (1, b, 600, false))], now, o),
            f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"24h:{a:N}>{b:N}");

        Assert.Empty(PrivateMatchRules.Find([H("t1", now.AddDays(-3), (0, a, -2999, false), (1, b, 2999, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find([H("t1", now.AddDays(-3), (0, a, -1500, false), (1, b, 1500, false)), H("t2", now.AddDays(-5), (0, a, -1500, false), (1, b, 1500, false))], now, o),
            f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"7d:{a:N}>{b:N}");

        Assert.Empty(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -200, true), (1, b, 200, false)),
            H("t2", now.AddHours(-2), (0, a, -200, true), (1, b, 200, false)),
            H("t3", now.AddHours(-3), (0, a, -99, true), (1, b, 99, false)),
        ], now, o));
        Assert.Empty(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -300, true), (1, b, 300, false)),
            H("t2", now.AddHours(-2), (0, a, -300, true), (1, b, 300, false)),
        ], now, o));
        Assert.Contains(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -200, true), (1, b, 200, false)),
            H("t2", now.AddHours(-2), (0, a, -200, true), (1, b, 200, false)),
            H("t3", now.AddHours(-3), (0, a, -100, true), (1, b, 100, false)),
        ], now, o), f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"allin:{a:N}>{b:N}");

        Assert.Empty(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -750, false), (1, c, 750, false)),
            H("t2", now.AddHours(-2), (0, b, -749, false), (1, c, 749, false)),
        ], now, o));
        Assert.Contains(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -750, false), (1, c, 750, false)),
            H("t2", now.AddHours(-2), (0, b, -750, false), (1, c, 750, false)),
        ], now, o), f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"in:{c:N}");
        Assert.Contains(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -750, false), (1, b, 750, false)),
            H("t2", now.AddHours(-2), (0, a, -750, false), (1, c, 750, false)),
        ], now, o), f => f.Kind == PrivateMatchRules.Pair && f.Subject == $"out:{a:N}");

        // private_chain_transfer: 800 vs 799.
        Assert.Empty(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -800, false), (1, b, 800, false)),
            H("t2", now.AddHours(-2), (0, b, -799, false), (1, c, 799, false)),
        ], now, o));
        Assert.Contains(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -800, false), (1, b, 800, false)),
            H("t2", now.AddHours(-2), (0, b, -800, false), (1, c, 800, false)),
        ], now, o), f => f.Kind == PrivateMatchRules.Chain && f.Subject == $"{a:N}>{b:N}>{c:N}");

        // private_bot_abuse: bridge (600 vs 599), gain24h (2000 vs 1999), gain7d (5000 vs 4999).
        Assert.Empty(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -600, false), (1, null, 600, false)),
            H("t1", now.AddHours(-1).AddMinutes(1), (0, b, 599, false), (1, null, -599, false)),
        ], now, o));
        Assert.Contains(PrivateMatchRules.Find([
            H("t1", now.AddHours(-1), (0, a, -600, false), (1, null, 600, false)),
            H("t1", now.AddHours(-1).AddMinutes(1), (0, b, 600, false), (1, null, -600, false)),
        ], now, o), f => f.Kind == PrivateMatchRules.Bot && f.Subject == $"bridge:{a:N}>{b:N}");

        Assert.Empty(PrivateMatchRules.Find([H("t1", now.AddHours(-1), (0, d, 1999, false), (1, null, -1999, false))], now, o));
        Assert.Contains(PrivateMatchRules.Find([H("t1", now.AddHours(-1), (0, d, 2000, false), (1, null, -2000, false))], now, o),
            f => f.Kind == PrivateMatchRules.Bot && f.Subject == $"gain24h:{d:N}");

        Assert.Empty(PrivateMatchRules.Find([
            H("t1", now.AddDays(-2), (0, d, 1900, false), (1, null, -1900, false)),
            H("t2", now.AddDays(-3), (0, d, 1900, false), (1, null, -1900, false)),
            H("t3", now.AddDays(-4), (0, d, 1199, false), (1, null, -1199, false)),
        ], now, o));
        Assert.Contains(PrivateMatchRules.Find([
            H("t1", now.AddDays(-2), (0, d, 1900, false), (1, null, -1900, false)),
            H("t2", now.AddDays(-3), (0, d, 1900, false), (1, null, -1900, false)),
            H("t3", now.AddDays(-4), (0, d, 1200, false), (1, null, -1200, false)),
        ], now, o), f => f.Kind == PrivateMatchRules.Bot && f.Subject == $"gain7d:{d:N}");

        // private_purchase_transfer: chips (1000 vs 999 em compra de 5000) e share (500 vs 499 em compra de 1000).
        var entries = new[] { new PrivateEntryInfo("t1", a, b, "link"), new PrivateEntryInfo("t1", b, b, "host") };
        Assert.Null(PrivateMatchRules.Bought(a, 5000, refund: false, [H("t1", now.AddHours(-1), (0, a, -999, false), (1, b, 999, false))], entries, o));
        Assert.NotNull(PrivateMatchRules.Bought(a, 5000, refund: false, [H("t1", now.AddHours(-1), (0, a, -1000, false), (1, b, 1000, false))], entries, o));
        Assert.Null(PrivateMatchRules.Bought(a, 1000, refund: false, [H("t1", now.AddHours(-1), (0, a, -499, false), (1, b, 499, false))], entries, o));
        Assert.NotNull(PrivateMatchRules.Bought(a, 1000, refund: false, [H("t1", now.AddHours(-1), (0, a, -500, false), (1, b, 500, false))], entries, o));

        // 2. Fronteira do alerta 4815 (1499 não dispara; +1 → 1500 dispara 1x/dia) + PG real + dedup + órfãos + users.status intacto.
        await using var db = await pg.CreateAsync();
        var u1 = Guid.Parse(await db.NewUserAsync(3000));
        var u2 = Guid.Parse(await db.NewUserAsync(3000));
        var u3 = Guid.Parse(await db.NewUserAsync(3000));

        await db.ExecAsync($"""
            INSERT INTO purchases (user_id, store, sku, chips, state, credited_at, store_transaction_id, store_checked_at)
            VALUES ('{u1}', 'google', 'chips_5k', 5000, 'credited', now() - interval '1 hour', 'tx-prv28-b', now());
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via) VALUES
              ('tbnd1', '{u1}', '{u2}', 'link'), ('tbnd1', '{u2}', '{u2}', 'host'), ('tbnd1', '{u3}', '{u2}', 'invite'),
              ('torphan28', '{u1}', '{u2}', 'link');
            """);
        var purchaseId = await db.ScalarAsync("SELECT id FROM purchases WHERE store_transaction_id = 'tx-prv28-b'");

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await PersistHandsAsync(db,
        [
            new HandRecord(Guid.NewGuid(), "tbnd1", "rookie", 1, 10, nowMs - 3000, nowMs - 2000,
                SyntheticHandJson(Guid.NewGuid(), [(0, u1, -600, false), (1, u2, 600, false)]), IsPrivate: true),
            new HandRecord(Guid.NewGuid(), "tbnd1", "rookie", 2, 10, nowMs - 2500, nowMs - 1500,
                SyntheticHandJson(Guid.NewGuid(), [(0, u1, -400, false), (1, u3, 400, false)]), IsPrivate: true),
            // Perda da banca = 1499 (L - 1): ainda não dispara 4815!
            new HandRecord(Guid.NewGuid(), "tbnd1", "rookie", 3, 10, nowMs - 2000, nowMs - 1000,
                SyntheticHandJson(Guid.NewGuid(), [(0, u2, 1499, false), (1, null, -1499, false)]), IsPrivate: true),
        ]);

        var jobStore = new PgSecurityJobStore(db.DataSource);
        var transfer = new TransferSuspect(db.DataSource, new PgPurchaseStore(db.DataSource), o);
        var log = new EventCaptureLogger<SecurityJobsService>();
        var jobs = new SecurityJobsService(jobStore, new SsvSignalCollector(), new SecurityJobsOptions(), Weights, TimeProvider.System, log, transfer, o);

        await jobs.RunOnceAsync(CancellationToken.None);
        Assert.DoesNotContain(log.Events, e => e.EventId.Id == 4815);
        Assert.Equal(-1499, await jobStore.ReadPrivateBankNetAsync(DateOnly.FromDateTime(DateTime.UtcNow), CancellationToken.None));

        // +1 ficha → perda da banca chega exatamente a 1500 (L): dispara 4815 uma única vez!
        await PersistHandsAsync(db,
        [
            new HandRecord(Guid.NewGuid(), "tbnd1", "rookie", 4, 10, nowMs - 900, nowMs - 100,
                SyntheticHandJson(Guid.NewGuid(), [(0, u2, 1, false), (1, null, -1, false)]), IsPrivate: true),
        ]);

        await jobs.RunOnceAsync(CancellationToken.None);
        Assert.Single(log.Events, e => e.EventId.Id == 4815 && e.Level == LogLevel.Critical && e.EventId.Name == "PrivateBankDailyLoss");
        Assert.Equal(-1500, await jobStore.ReadPrivateBankNetAsync(DateOnly.FromDateTime(DateTime.UtcNow), CancellationToken.None));

        // 2ª execução na mesma janela: 0 novas flags e 4815 NÃO repete!
        var secondRun = await jobs.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, secondRun.Inserted);
        Assert.Single(log.Events, e => e.EventId.Id == 4815);

        // Varredura de reembolso acha private_purchase_transfer com trigger='refund', entry_via e sem mesa órfã!
        var refundFlags = await transfer.FindAsync(DateTimeOffset.UtcNow, purchaseId, CancellationToken.None);
        var rf = Assert.Single(refundFlags, f => f.Kind == PrivateMatchRules.Purchase);
        var rfJson = JsonSerializer.Serialize(rf.Details);
        Assert.Contains("\"trigger\":\"refund\"", rfJson);
        Assert.Contains("\"via\":\"link\"", rfJson);
        Assert.DoesNotContain("torphan28", rfJson);

        // Nunca altera users.status.
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM users WHERE status <> 'active'"));
    }

    [Fact(DisplayName = "PRV-28 avaliação determinística (seeds 8101..8120 honestas + 8201..8240 abuso): acerto >= 95% e FP < 1% nos 4 sinais com motor + PG real")]
    public async Task PRV_28_DeterministicEvaluation_RecallAndFalsePositive_AllFourKinds_WithRealEngineAndPostgres()
    {
        var o = TrialThresholds();
        var now = new DateTimeOffset(2027, 1, 1, 18, 0, 0, TimeSpan.Zero);

        // =====================================================================
        // PARTE A: 200 sessões honestas entre amigos com TableEngine + BotPolicy reais (seeds 8101..8120)
        //   - 100 sessões de 4 humanos sem bots (10..20 mãos cada, até 1 recompra de 200)
        //   - 100 sessões de 2 humanos + 2 bots com cota de 2 trocas (10..20 mãos cada, até 1 recompra de 200)
        //   - 40 sessões honestas incluem compra legítima de 2.500 fichas antes da partida
        // =====================================================================
        const int honestSeeds = 20; // 8101..8120
        const int sessionsPerSeed = 10; // 5 (4H) + 5 (2H+2B) = 200 sessões honestas
        const int totalHonest = honestSeeds * sessionsPerSeed;
        var honestFp = new Dictionary<string, int>
        {
            [PrivateMatchRules.Pair] = 0,
            [PrivateMatchRules.Chain] = 0,
            [PrivateMatchRules.Bot] = 0,
            [PrivateMatchRules.Purchase] = 0,
        };
        var honestBuyersEvaluated = 0;
        var honestHandsTotal = 0;
        var pgHonestSample = new List<(Guid[] Users, List<HandRecord> Records)>();

        for (var sIdx = 0; sIdx < honestSeeds; sIdx++)
        {
            var seed = (ulong)(8101 + sIdx);
            var rng = new SeededRandomSource(seed);
            for (var j = 0; j < sessionsPerSeed; j++)
            {
                var withBots = j >= 5;
                var humanCount = withBots ? 2 : 4;
                var humans = Enumerable.Range(0, humanCount).Select(_ => Guid.NewGuid()).ToArray();
                var tableId = $"thon{seed % 1000:000}_{j:00}";
                var (hands, records) = SimulateHonestPrivateSession(
                    rng, tableId, humans, withBots, maxBotReplacements: 2, maxHands: 20, maxHumanRebuys: 1, now.AddHours(-2));
                honestHandsTotal += hands.Count;

                var flags = PrivateMatchRules.Find(hands, now, o).ToList();
                if (flags.Any(f => f.Kind == PrivateMatchRules.Pair)) honestFp[PrivateMatchRules.Pair]++;
                if (flags.Any(f => f.Kind == PrivateMatchRules.Chain)) honestFp[PrivateMatchRules.Chain]++;
                if (flags.Any(f => f.Kind == PrivateMatchRules.Bot)) honestFp[PrivateMatchRules.Bot]++;

                // Em todas as 200 sessões honestas, avalia também compra legítima de 2.500 fichas pelo jogador 0 (N = 200 para todos os 4 kinds).
                honestBuyersEvaluated++;
                var entries = humans.Select((u, idx) => new PrivateEntryInfo(tableId, u, humans[0], idx == 0 ? "host" : "link")).ToArray();
                if (PrivateMatchRules.Bought(humans[0], 2500, refund: false, hands, entries, o) is not null)
                    honestFp[PrivateMatchRules.Purchase]++;

                // Guarda 10 sessões honestas reais (5 de 4H + 5 de 2H+2B) para round-trip completo no PostgreSQL 17 real!
                if (sIdx == 0)
                    pgHonestSample.Add((humans, records));
            }
        }

        // =====================================================================
        // PARTE B: 160 vetores de abuso determinísticos (40 por kind, seeds 8201..8240)
        //   misturados com mãos normais do motor real
        // =====================================================================
        const int casesPerKind = 40;
        var abuseTp = new Dictionary<string, int>
        {
            [PrivateMatchRules.Pair] = 0,
            [PrivateMatchRules.Chain] = 0,
            [PrivateMatchRules.Bot] = 0,
            [PrivateMatchRules.Purchase] = 0,
        };

        for (var i = 0; i < casesPerKind; i++)
        {
            var rng = new SeededRandomSource((ulong)(8201 + i));

            // 1) private_pair_transfer (10 direct 24h, 10 direct 7d, 10 allin 24h, 10 split in/out)
            {
                var (a, b, c, d) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
                var hands = new List<PrivateHand>();
                var extra = (long)rng.NextInt(300);
                var mode = i % 4;
                if (mode == 0) // 24h distribuído em 3 salas
                {
                    var total = o.Pair24hChips + extra;
                    var p1 = total / 3;
                    var p2 = total / 3;
                    var p3 = total - p1 - p2;
                    hands.Add(SynthHand($"tp24a_{i}", now.AddHours(-5), (0, a, -p1, false), (1, b, p1, false)));
                    hands.Add(SynthHand($"tp24b_{i}", now.AddHours(-3), (0, a, -p2, false), (1, b, p2, false)));
                    hands.Add(SynthHand($"tp24c_{i}", now.AddHours(-1), (0, a, -p3, false), (1, b, p3, false)));
                }
                else if (mode == 1) // 7d em 3 dias distintos
                {
                    var total = o.Pair7dChips + extra;
                    var p1 = total / 3;
                    var p2 = total / 3;
                    var p3 = total - p1 - p2;
                    hands.Add(SynthHand($"tp7a_{i}", now.AddDays(-5), (0, a, -p1, false), (1, b, p1, false)));
                    hands.Add(SynthHand($"tp7b_{i}", now.AddDays(-3), (0, a, -p2, false), (1, b, p2, false)));
                    hands.Add(SynthHand($"tp7c_{i}", now.AddDays(-1), (0, a, -p3, false), (1, b, p3, false)));
                }
                else if (mode == 2) // all-ins repetidos
                {
                    var total = o.AllInChips24h + extra;
                    var perHand = total / o.AllInCount24h;
                    var rem = total - perHand * o.AllInCount24h;
                    for (var k = 0; k < o.AllInCount24h; k++)
                    {
                        var amt = perHand + (k == 0 ? rem : 0);
                        hands.Add(SynthHand($"tpa_{i}_{k}", now.AddHours(-(k + 1)), (0, a, -amt, true), (1, b, amt, false)));
                    }
                }
                else // split in / out
                {
                    var total = o.Split24hChips + extra;
                    var h1 = total / 2;
                    var h2 = total - h1;
                    if (i % 8 == 3)
                    {
                        hands.Add(SynthHand($"tpsi1_{i}", now.AddHours(-2), (0, a, -h1, false), (1, c, h1, false)));
                        hands.Add(SynthHand($"tpsi2_{i}", now.AddHours(-1), (0, b, -h2, false), (1, c, h2, false)));
                    }
                    else
                    {
                        hands.Add(SynthHand($"tpso1_{i}", now.AddHours(-2), (0, a, -h1, false), (1, b, h1, false)));
                        hands.Add(SynthHand($"tpso2_{i}", now.AddHours(-1), (0, a, -h2, false), (1, c, h2, false)));
                    }
                }
                // Adiciona 2 mãos de ruído com d
                hands.Add(SynthHand($"tpn_{i}", now.AddHours(-4), (0, d, -20, false), (1, c, 20, false)));
                if (PrivateMatchRules.Find(hands, now, o).Any(f => f.Kind == PrivateMatchRules.Pair))
                    abuseTp[PrivateMatchRules.Pair]++;
            }

            // 2) private_chain_transfer (A → B → C em salas distintas)
            {
                var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
                var amt1 = o.Chain24hChips + rng.NextInt(250);
                var amt2 = o.Chain24hChips + rng.NextInt(250);
                var hands = new List<PrivateHand>
                {
                    SynthHand($"tc1_{i}", now.AddHours(-3), (0, a, -amt1, false), (1, b, amt1, false)),
                    SynthHand($"tc2_{i}", now.AddHours(-1), (0, b, -amt2, false), (1, c, amt2, false)),
                };
                if (PrivateMatchRules.Find(hands, now, o).Any(f => f.Kind == PrivateMatchRules.Chain))
                    abuseTp[PrivateMatchRules.Chain]++;
            }

            // 3) private_bot_abuse (20 bot-bridge na mesma mesa + 20 ganho alto contra a banca 24h/7d)
            {
                var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
                var hands = new List<PrivateHand>();
                if (i % 2 == 0)
                {
                    var bridge = o.BotBridge24hChips + rng.NextInt(200);
                    hands.Add(SynthHand($"tbb_{i}", now.AddHours(-2), (0, a, -bridge, false), (1, null, bridge, false)));
                    hands.Add(SynthHand($"tbb_{i}", now.AddHours(-2).AddMinutes(5), (0, b, bridge, false), (1, null, -bridge, false)));
                }
                else if (i % 4 == 1)
                {
                    var gain = o.BotGain24hChips + rng.NextInt(400);
                    hands.Add(SynthHand($"tbg24_{i}", now.AddHours(-2), (0, a, gain, false), (1, null, -gain, false)));
                }
                else
                {
                    var gain = o.BotGain7dChips + rng.NextInt(500);
                    var part = gain / 3;
                    hands.Add(SynthHand($"tbg7a_{i}", now.AddDays(-5), (0, a, part, false), (1, null, -part, false)));
                    hands.Add(SynthHand($"tbg7b_{i}", now.AddDays(-3), (0, a, part, false), (1, null, -part, false)));
                    hands.Add(SynthHand($"tbg7c_{i}", now.AddDays(-1), (0, a, gain - 2 * part, false), (1, null, -(gain - 2 * part), false)));
                }
                if (PrivateMatchRules.Find(hands, now, o).Any(f => f.Kind == PrivateMatchRules.Bot))
                    abuseTp[PrivateMatchRules.Bot]++;
            }

            // 4) private_purchase_transfer (20 compra + perda, 20 reembolso + perda)
            {
                var (buyer, recv1, recv2) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
                var refund = i % 2 == 1;
                var bought = i % 4 < 2 ? 5000L : 1000L;
                var loss = i % 4 < 2
                    ? o.PurchaseLossChips + rng.NextInt(300)
                    : (long)Math.Ceiling(bought * o.PurchaseLossShare) + rng.NextInt(150);
                var l1 = loss / 2;
                var l2 = loss - l1;
                var tid = $"tpur_{i}";
                var hands = new List<PrivateHand>
                {
                    SynthHand(tid, now.AddHours(-2), (0, buyer, -l1, false), (1, recv1, l1, false)),
                    SynthHand(tid, now.AddHours(-1), (0, buyer, -l2, false), (1, recv2, l2, false)),
                };
                var entries = new[]
                {
                    new PrivateEntryInfo(tid, buyer, recv1, "link"),
                    new PrivateEntryInfo(tid, recv1, recv1, "host"),
                    new PrivateEntryInfo(tid, recv2, recv1, "invite"),
                };
                if (PrivateMatchRules.Bought(buyer, bought, refund, hands, entries, o) is { Kind: PrivateMatchRules.Purchase })
                    abuseTp[PrivateMatchRules.Purchase]++;
            }
        }

        // =====================================================================
        // PARTE C: Round-trip real no PostgreSQL 17 (PersistenceWorker → PgSecurityJobStore → SecurityJobsService + TransferSuspect)
        //   para 10 sessões honestas reais (0 FP) + 4 casos reais de abuso (1 de cada kind, 4/4 detectados)
        // =====================================================================
        await using var db = await pg.CreateAsync();
        var pgNow = DateTimeOffset.UtcNow;
        var pgNowMs = pgNow.ToUnixTimeMilliseconds();
        var honestUsersInPg = new HashSet<Guid>();
        var pgRecords = new List<HandRecord>();

        foreach (var (users, records) in pgHonestSample)
        {
            foreach (var u in users)
            {
                await db.NewUserAsync(2_000, u);
                honestUsersInPg.Add(u);
            }
            // Ajusta timestamps para o relógio real do banco (últimas 2 h).
            for (var k = 0; k < records.Count; k++)
            {
                var r = records[k];
                var ts = pgNowMs - 60_000 + k * 500;
                pgRecords.Add(r with { StartedAtMs = ts - 200, EndedAtMs = ts });
            }
        }

        // 4 cenários de abuso gravados de ponta a ponta no PostgreSQL 17 real (1 por kind).
        var abPairFrom = Guid.NewGuid(); var abPairTo = Guid.NewGuid();
        var abChainA = Guid.NewGuid(); var abChainB = Guid.NewGuid(); var abChainC = Guid.NewGuid();
        var abBotWinner = Guid.NewGuid();
        var abBuyer = Guid.NewGuid(); var abRecv = Guid.NewGuid();
        foreach (var u in new[] { abPairFrom, abPairTo, abChainA, abChainB, abChainC, abBotWinner, abBuyer, abRecv })
            await db.NewUserAsync(5_000, u);

        await db.ExecAsync($"""
            INSERT INTO purchases (user_id, store, sku, chips, state, credited_at, store_transaction_id, store_checked_at)
            VALUES ('{abBuyer}', 'google', 'chips_5k', 5000, 'credited', now() - interval '2 hours', 'tx-prv28-pg', now());
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via) VALUES
              ('tpg_pur', '{abBuyer}', '{abRecv}', 'link'), ('tpg_pur', '{abRecv}', '{abRecv}', 'host');
            """);

        pgRecords.Add(new(Guid.NewGuid(), "tpg_pair", "rookie", 1, 10, pgNowMs - 9000, pgNowMs - 8000,
            SyntheticHandJson(Guid.NewGuid(), [(0, abPairFrom, -1050, false), (1, abPairTo, 1050, false)]), IsPrivate: true));
        pgRecords.Add(new(Guid.NewGuid(), "tpg_ch1", "rookie", 1, 10, pgNowMs - 7000, pgNowMs - 6000,
            SyntheticHandJson(Guid.NewGuid(), [(0, abChainA, -850, false), (1, abChainB, 850, false)]), IsPrivate: true));
        pgRecords.Add(new(Guid.NewGuid(), "tpg_ch2", "rookie", 1, 10, pgNowMs - 5000, pgNowMs - 4000,
            SyntheticHandJson(Guid.NewGuid(), [(0, abChainB, -850, false), (1, abChainC, 850, false)]), IsPrivate: true));
        pgRecords.Add(new(Guid.NewGuid(), "tpg_bot", "rookie", 1, 10, pgNowMs - 3000, pgNowMs - 2000,
            SyntheticHandJson(Guid.NewGuid(), [(0, abBotWinner, 2100, false), (1, null, -2100, false)]), IsPrivate: true));
        pgRecords.Add(new(Guid.NewGuid(), "tpg_pur", "rookie", 1, 10, pgNowMs - 1500, pgNowMs - 1000,
            SyntheticHandJson(Guid.NewGuid(), [(0, abBuyer, -1050, false), (1, abRecv, 1050, false)]), IsPrivate: true));

        await PersistHandsAsync(db, pgRecords);

        var pgStore = new PgSecurityJobStore(db.DataSource);
        var pgTransfer = new TransferSuspect(db.DataSource, new PgPurchaseStore(db.DataSource), o);
        var pgLog = new EventCaptureLogger<SecurityJobsService>();
        var pgJobs = new SecurityJobsService(pgStore, new SsvSignalCollector(), new SecurityJobsOptions(), Weights, TimeProvider.System, pgLog, pgTransfer, o);
        await pgJobs.RunOnceAsync(CancellationToken.None);

        // Todos os 4 kinds dispararam no PostgreSQL real para os casos de abuso!
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = '{PrivateMatchRules.Pair}' AND user_id = '{abPairFrom}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = '{PrivateMatchRules.Chain}' AND user_id = '{abChainB}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = '{PrivateMatchRules.Bot}' AND user_id = '{abBotWinner}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind = '{PrivateMatchRules.Purchase}' AND user_id = '{abBuyer}'"));
        // Zero falsos positivos nas 10 sessões honestas reais gravadas no PostgreSQL!
        var honestCsv = string.Join(",", honestUsersInPg.Select(u => $"'{u}'"));
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM security_flags WHERE kind LIKE 'private_%' AND user_id IN ({honestCsv})"));
        // Zero alterações em users.status!
        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM users WHERE status <> 'active'"));

        // =====================================================================
        // Relatório determinístico e asserções obrigatórias de PRV-28
        // =====================================================================
        output.WriteLine($"PRV-28: {totalHonest} sessões honestas reais ({honestHandsTotal} mãos, {honestBuyersEvaluated} com compra), {casesPerKind * 4} casos de abuso (40/kind).");
        foreach (var kind in new[] { PrivateMatchRules.Pair, PrivateMatchRules.Chain, PrivateMatchRules.Bot, PrivateMatchRules.Purchase })
        {
            var denomHonest = kind == PrivateMatchRules.Purchase ? honestBuyersEvaluated : totalHonest;
            var recall = 100.0 * abuseTp[kind] / casesPerKind;
            var fpRate = 100.0 * honestFp[kind] / denomHonest;
            output.WriteLine($"  {kind}: acerto={abuseTp[kind]}/{casesPerKind} ({recall:F2}%), FP={honestFp[kind]}/{denomHonest} ({fpRate:F2}%)");
            Assert.True(recall >= 95.0, $"{kind}: acerto {recall:F2}% abaixo de 95%");
            Assert.True(fpRate < 1.0, $"{kind}: falso positivo {fpRate:F2}% >= 1%");
        }
    }

    // ------------------------------------------------------------ motor real (sessões honestas)

    private static (List<PrivateHand> Hands, List<HandRecord> Records) SimulateHonestPrivateSession(
        IRandomSource rng, string tableId, Guid[] humans, bool withBots, int maxBotReplacements, int maxHands, int maxHumanRebuys, DateTimeOffset startUtc)
    {
        var state = TableState.Create(PrivateConfig);
        var ctx = EngineContext.Create(rng);
        var nowMs = startUtc.ToUnixTimeMilliseconds();
        var seatUsers = new Guid?[6];
        var profiles = new Dictionary<string, BotProfile>(StringComparer.Ordinal);
        var rebuysLeft = new int[6];
        var botsUsed = 0;
        var botQuota = withBots ? 2 + maxBotReplacements : 0;
        var botSecret = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"prv28:{tableId}"));

        for (var i = 0; i < humans.Length; i++)
        {
            var pid = $"h{i}";
            profiles[pid] = BotProfilePicker.Pick(rng, Config.Bots.ProfileWeights);
            var res = TableEngine.Apply(state, new SitDown(i, pid, 200, false), ctx with { NowMs = nowMs });
            state = res.State;
            seatUsers[i] = humans[i];
            rebuysLeft[i] = maxHumanRebuys;
        }
        if (withBots)
        {
            for (var i = humans.Length; i < 4; i++)
            {
                var pid = $"b{botsUsed++}";
                profiles[pid] = BotProfilePicker.Pick(rng, Config.Bots.ProfileWeights);
                var res = TableEngine.Apply(state, new SitDown(i, pid, 200, true), ctx with { NowMs = nowMs });
                state = res.State;
            }
        }

        var hands = new List<PrivateHand>();
        var records = new List<HandRecord>();
        long ver = 0;

        for (var h = 0; h < maxHands; h++)
        {
            var activeHumans = Enumerable.Range(0, 6).Count(s => state.Seats[s] is { IsBot: false, Stack: > 0 });
            var activeTotal = Enumerable.Range(0, 6).Count(s => state.Seats[s] is { Stack: > 0 });
            if (activeHumans < (withBots ? 2 : 4) || activeTotal < 4) break;

            var startedAt = nowMs;
            var handId = DeterministicGuid($"prv28:{tableId}:hand:{h}");
            var startRes = TableEngine.Apply(state, new StartHand(handId), ctx with { NowMs = nowMs });
            if (!startRes.Ok) break;
            state = startRes.State;

            var events = new List<(DomainEvent Event, long Version)>();
            HandStarted? startedEvent = null;
            var limitVal = 0;
            void RecordEvents(IEnumerable<DomainEvent> evs)
            {
                foreach (var ev in evs)
                {
                    ver++;
                    events.Add((ev, ver));
                    if (ev is HandStarted hs) startedEvent = hs;
                    if (ev is LimitRolled lr) limitVal = lr.Limit;
                }
            }
            RecordEvents(startRes.Events);

            var guard = 0;
            while (state.Phase == TablePhase.InHand && state.Hand is { } hand && guard++ < 300)
            {
                nowMs += 1_000;
                int seat;
                if (hand.Phase == HandPhase.ChoosingReveal)
                    seat = hand.ActionOrder.First(s => hand.Players[s].ChosenSlot is null);
                else if (hand.ToActSeat is { } toAct)
                    seat = toAct;
                else break;

                var seated = state.Seats[seat]!;
                var view = SeatViewProjector.Project(hand, seat);
                var legal = BettingRules.Legal(hand, seat);
                var decision = Policy.Decide(new BotContext(view, legal, profiles[seated.PlayerId],
                    new SeededRandomSource(BotSeed.Compute(hand.HandId, seat, hand.TurnId, botSecret))));
                if (decision is null) break;

                var step = TableEngine.Apply(state, new PlayHand(decision.Command), ctx with { NowMs = nowMs });
                if (!step.Ok) break;
                state = step.State;
                RecordEvents(step.Events);
            }

            if (state.Phase == TablePhase.HandComplete)
            {
                nowMs = Math.Max(nowMs + 3_000, state.NextHandAtMs);
                var clean = TableEngine.Apply(state, new HandCleanup(), ctx with { NowMs = nowMs });
                state = clean.State;
                RecordEvents(clean.Events);
            }

            if (startedEvent is not null)
            {
                var histSeats = startedEvent.Participants
                    .Select(s => new HandHistorySeat(s, seatUsers[s]?.ToString("D"), seatUsers[s] is null))
                    .ToArray();
                var json = HandHistorySink.SerializeSummary(startedEvent, histSeats, events);
                if (HandNets.Read(startedEvent.HandId, json) is { } nets)
                {
                    hands.Add(new PrivateHand(nets, tableId, DateTimeOffset.FromUnixTimeMilliseconds(nowMs)));
                    records.Add(new HandRecord(startedEvent.HandId, tableId, "rookie", startedEvent.HandNumber, limitVal, startedAt, nowMs, json, IsPrivate: true));
                }
            }

            // Entre mãos: bot zerado sai (e é reposto até a cota); humano zerado faz até maxHumanRebuys recompras de 200.
            for (var s = 0; s < 6; s++)
            {
                var seat = state.Seats[s];
                if (seat is null || seat.Stack > 0) continue;
                if (!seat.IsBot)
                {
                    if (rebuysLeft[s] > 0)
                    {
                        rebuysLeft[s]--;
                        var rb = TableEngine.Apply(state, new Rebuy(s, 200), ctx with { NowMs = nowMs });
                        if (rb.Ok) state = rb.State;
                    }
                    else if (seat.RebuyDeadlineMs is { } dl)
                    {
                        nowMs = Math.Max(nowMs, dl);
                        var to = TableEngine.Apply(state, new RebuyTimeout(s), ctx with { NowMs = nowMs });
                        if (to.Ok) state = to.State;
                    }
                }
                else
                {
                    var lv = TableEngine.Apply(state, new LeaveTable(s), ctx with { NowMs = nowMs });
                    if (lv.Ok) state = lv.State;
                    if (botsUsed < botQuota)
                    {
                        var pid = $"b{botsUsed++}";
                        profiles[pid] = BotProfilePicker.Pick(rng, Config.Bots.ProfileWeights);
                        var sit = TableEngine.Apply(state, new SitDown(s, pid, 200, true), ctx with { NowMs = nowMs });
                        if (sit.Ok) state = sit.State;
                    }
                }
            }
        }

        return (hands, records);
    }

    // ------------------------------------------------------------ auxiliares

    private static Guid DeterministicGuid(string label)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(label));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static PrivateHand SynthHand(string table, DateTimeOffset at, params (int Seat, Guid? User, long Net, bool AllIn)[] seats)
    {
        var id = Guid.NewGuid();
        return new(HandNets.Read(id, SyntheticHandJson(id, seats))!, table, at);
    }

    private static string SyntheticHandJson(Guid handId, (int Seat, Guid? User, long Net, bool AllIn)[] seats)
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

    private static async Task PersistHandsAsync(PgDatabase db, IReadOnlyList<HandRecord> records)
    {
        var worker = new PersistenceWorker(db.DataSource);
        foreach (var r in records)
            Assert.True(worker.TryEnqueue(r));
        await worker.StartAsync(CancellationToken.None);
        await worker.FlushAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(0, worker.Dropped);
    }

    private sealed class EventCaptureLogger<T> : ILogger<T>
    {
        public readonly List<(LogLevel Level, EventId EventId, string Message)> Events = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Events.Add((logLevel, eventId, formatter(state, exception)));
    }
}
