using Limiar.Server.Ads;
using Limiar.Server.Security.Jobs;
using static Limiar.Server.Tests.Security.Jobs.SyntheticHands;

namespace Limiar.Server.Tests.Security.Jobs;

/// <summary>
/// M4-T13 (DoD: "cada regra de 04 A5 gera flag nos fixtures sintéticos; nenhum ban automático"). Cada regra tem o caso que
/// dispara e o caso logo abaixo do limiar, que não dispara. As regras são puras: o que o job grava é exatamente isto.
/// </summary>
public sealed class AntiAbuseRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly SecurityJobsOptions Options = new();
    private static readonly Guid A = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid B = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static List<HandFacts> Hands(int n, Func<Guid, string> summary, TimeSpan? spacing = null) =>
        [.. Enumerable.Range(0, n).Select(i =>
        {
            var id = Guid.NewGuid();
            return Facts(id, summary(id), Now - (spacing ?? TimeSpan.FromMinutes(10)) * (i + 1));
        })];

    // ------------------------------------------------------------------ H_estimado (01 §9.2, "showdown hipotético")

    [Fact]
    public void H_estimado_is_the_bot_strength_formula_from_the_folders_own_view()
    {
        var strong = Facts(Guid.NewGuid(), BBetsAFolds(Guid.NewGuid(), A.ToString(), B.ToString(), Strong), Now);
        var weak = Facts(Guid.NewGuid(), BBetsAFolds(Guid.NewGuid(), A.ToString(), B.ToString(), Weak), Now);

        // T = 10 = L → 0,4 × 1; B mostra 1 com 2 fechadas: U = 35 − {7,2,1} − {1} = 31 cartas de soma 66, Est_B = 1 + 2 × 66/31
        // ≈ 5,26 < T → Beat = 1 → H = 0,4 + 0,6 = 1,0.
        Assert.Equal(1.0, Assert.Single(strong.Folds).Strength, 6);
        // T = 1 → 0,4 × 0,1 = 0,04; Est_B ≈ 5,26 > T e round ≠ T → Beat = 0 → H = 0,04.
        Assert.Equal(0.04, Assert.Single(weak.Folds).Strength, 6);
        Assert.Equal((A, B), (strong.Folds[0].Folder, strong.Folds[0].Aggressor));
    }

    // ------------------------------------------------------------------ chip dumping

    [Fact]
    public void A5_chip_dumping_flags_five_strong_folds_to_the_same_bettor_in_24h()
    {
        var hands = Hands(5, h => BBetsAFolds(h, A.ToString(), B.ToString(), Strong));

        var flag = Assert.Single(AntiAbuseRules.ChipDumping(hands, Now, Options));
        Assert.Equal(SecurityFlagKinds.ChipDump, flag.Kind);
        Assert.Equal(A, flag.UserId); // quem entregou as fichas
        Assert.Equal(B, flag.Details["to"]);
        Assert.Equal(5, flag.Details["folds"]);
        Assert.Equal(TimeSpan.FromHours(24), flag.DedupWindow);
    }

    [Fact]
    public void A5_chip_dumping_does_not_flag_four_folds_weak_hands_old_hands_or_bots()
    {
        Assert.Empty(AntiAbuseRules.ChipDumping(Hands(4, h => BBetsAFolds(h, A.ToString(), B.ToString(), Strong)), Now, Options));
        Assert.Empty(AntiAbuseRules.ChipDumping(Hands(9, h => BBetsAFolds(h, A.ToString(), B.ToString(), Weak)), Now, Options));
        // 5 folds, mas espalhados em mais de 24 h (um a cada 6 h): no máximo 4 na janela.
        Assert.Empty(AntiAbuseRules.ChipDumping(
            Hands(5, h => BBetsAFolds(h, A.ToString(), B.ToString(), Strong), TimeSpan.FromHours(6)), Now, Options));
        // Para bot: fichas de bot são da banca, não há colusão.
        Assert.Empty(AntiAbuseRules.ChipDumping(
            Hands(5, h => BBetsAFolds(h, A.ToString(), null, Strong, bIsBot: true)), Now, Options));
    }

    // ------------------------------------------------------------------ soft play

    [Fact]
    public void A5_soft_play_flags_a_pair_with_20_shared_hands_and_no_raise_between_them()
    {
        var flag = Assert.Single(AntiAbuseRules.SoftPlay(Hands(20, h => BothCheck(h, A.ToString(), B.ToString())), Now, Options));
        Assert.Equal(SecurityFlagKinds.SoftPlay, flag.Kind);
        Assert.Equal(new[] { A, B }, flag.Details["pair"]);
        Assert.Equal(20, flag.Details["sharedHands"]);
    }

    [Fact]
    public void A5_soft_play_does_not_flag_19_hands_or_a_pair_that_raised_once()
    {
        Assert.Empty(AntiAbuseRules.SoftPlay(Hands(19, h => BothCheck(h, A.ToString(), B.ToString())), Now, Options));

        var hands = Hands(20, h => BothCheck(h, A.ToString(), B.ToString()));
        var raised = Guid.NewGuid();
        hands.Add(Facts(raised, ABetsBCalls(raised, A.ToString(), B.ToString()), Now - TimeSpan.FromMinutes(1)));
        Assert.Contains(HandFacts.Pair(A, B), hands[^1].Aggressions);
        Assert.Empty(AntiAbuseRules.SoftPlay(hands, Now, Options));
    }

    // ------------------------------------------------------------------ AFK farming

    [Fact]
    public void A5_afk_farming_flags_more_than_30_percent_of_hands_ended_by_afk_removal_in_7_days()
    {
        // 10 mãos em 7 dias; em 4 (40%) A sai por tempo e B leva o pote por W.O.
        var hands = Hands(6, h => BothCheck(h, A.ToString(), B.ToString()), TimeSpan.FromHours(12));
        hands.AddRange(Hands(4, h => BBetsAFolds(h, A.ToString(), B.ToString(), Weak, autoFold: true, afkRemoved: true), TimeSpan.FromHours(13)));

        var flags = AntiAbuseRules.AfkFarming(hands, Now, Options).ToList();
        Assert.Equal(2, flags.Count);
        Assert.All(flags, f => Assert.Equal(SecurityFlagKinds.AfkFarm, f.Kind));
        var removed = Assert.Single(flags, f => (string)f.Details["role"]! == "removed");
        Assert.Equal((A, 4, 10, 0.4), (removed.UserId, removed.Details["afkHands"], removed.Details["hands"], removed.Details["ratio"]));
        var beneficiary = Assert.Single(flags, f => (string)f.Details["role"]! == "beneficiary");
        Assert.Equal(B, beneficiary.UserId);
    }

    [Fact]
    public void A5_afk_farming_does_not_flag_exactly_30_percent_or_a_sample_below_the_minimum()
    {
        var thirty = Hands(7, h => BothCheck(h, A.ToString(), B.ToString()), TimeSpan.FromHours(12));
        thirty.AddRange(Hands(3, h => BBetsAFolds(h, A.ToString(), B.ToString(), Weak, autoFold: true, afkRemoved: true), TimeSpan.FromHours(13)));
        Assert.Empty(AntiAbuseRules.AfkFarming(thirty, Now, Options));

        // 1 mão, 100% por tempo: abaixo da amostra mínima (P-155).
        Assert.Empty(AntiAbuseRules.AfkFarming(
            Hands(1, h => BBetsAFolds(h, A.ToString(), B.ToString(), Weak, autoFold: true, afkRemoved: true)), Now, Options));
    }

    // ------------------------------------------------------------------ multi-conta

    [Fact]
    public void A5_multi_account_flags_more_than_three_accounts_per_device_or_network_in_7_days()
    {
        var four = new AntiAbuseRules.AccountGroup("net", [0xab, 0xcd], [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]);
        var three = new AntiAbuseRules.AccountGroup("device", [0x01], [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]);

        var flag = Assert.Single(AntiAbuseRules.GuestFarm([four, three], Options));
        Assert.Equal((SecurityFlagKinds.GuestFarm, (Guid?)null, "net:abcd"), (flag.Kind, flag.UserId, flag.Subject));
        Assert.Equal(4, flag.Details["count"]);
    }

    // ------------------------------------------------------------------ SSV inválido (P-112, D-081)

    [Fact]
    public void A5_ssv_invalid_flags_bad_signatures_and_refused_callbacks_but_not_missing_keys()
    {
        var c = new SsvSignalCollector();
        c.Rejected(SsvVerdict.BadSignature);
        c.Rejected(SsvVerdict.BadSignature);
        c.Rejected(SsvVerdict.UnknownKey);
        c.Rejected(SsvVerdict.KeysUnavailable); // falha nossa, não do chamador
        c.Rejected(SsvVerdict.Valid);
        c.Refused(A.ToString(), "UnknownNonce");
        c.Refused(A.ToString(), "UnknownNonce");
        c.Refused("nao-e-uuid", "BAD_USER_ID");

        var w = c.Drain();
        Assert.True(c.Drain().IsEmpty); // a janela fecha
        var flags = SsvSignalCollector.ToFlags(w, Now.AddHours(-1), Now).ToList();

        Assert.Equal(3, flags.Count);
        Assert.All(flags, f => Assert.Equal(SecurityFlagKinds.SsvInvalid, f.Kind));
        var sig = Assert.Single(flags, f => (string)f.Details["source"]! == "signature");
        Assert.Null(sig.UserId);
        Assert.Equal(3L, sig.Details["total"]);
        Assert.Equal(new Dictionary<string, long> { ["BadSignature"] = 2, ["UnknownKey"] = 1 }, sig.Details["counts"]);
        var refused = flags.Where(f => (string)f.Details["source"]! == "refused").ToList();
        Assert.Equal((A, 2L), (refused.Single(f => f.UserId is not null).UserId!.Value, (long)refused.Single(f => f.UserId is not null).Details["count"]!));
        Assert.Null(refused.Single(f => f.UserId is null).UserId);
    }

    [Fact]
    public void Ssv_collector_memory_is_bounded_and_a_failed_write_is_restored()
    {
        var c = new SsvSignalCollector();
        for (var i = 0; i < SsvSignalCollector.MaxKeys + 10; i++) c.Refused(Guid.NewGuid().ToString(), "UnknownNonce");
        var w = c.Drain();
        Assert.Equal(SsvSignalCollector.MaxKeys, w.Refused.Count);
        Assert.Equal(10, w.Overflow);
        Assert.Single(SsvSignalCollector.ToFlags(w, Now, Now), f => (string)f.Details["source"]! == "overflow");

        c.Restore(w);
        var again = c.Drain();
        Assert.Equal((SsvSignalCollector.MaxKeys, 10L), (again.Refused.Count, again.Overflow));
    }

    // ------------------------------------------------------------------ atribuição

    [Fact]
    public void Hands_without_seats_or_without_accounts_are_not_attributed()
    {
        Assert.Null(HandSummaryAnalyzer.Analyze(Guid.NewGuid(), Now, Limit, """{"events":[]}""", Weights)); // antes da M4-T13
        Assert.Null(HandSummaryAnalyzer.Analyze(Guid.NewGuid(), Now, Limit,
            BBetsAFolds(Guid.NewGuid(), null, null, Strong, aIsBot: true, bIsBot: true), Weights));
        // conta que não é uuid (token de dev/tester) não entra
        Assert.Null(HandSummaryAnalyzer.Analyze(Guid.NewGuid(), Now, Limit, BBetsAFolds(Guid.NewGuid(), "tester_x", "dev-1", Strong), Weights));
    }
}
