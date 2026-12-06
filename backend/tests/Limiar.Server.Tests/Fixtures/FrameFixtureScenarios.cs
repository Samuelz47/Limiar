using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using EBet = Limiar.Engine.Betting.BetAction;
using CBet = Limiar.Contracts.BetAction;

namespace Limiar.Server.Tests.Fixtures;

/// <summary>
/// As 20 mãos das fixtures (M2-T11). Cada cenário é um roteiro de decisões dos 4 humanos + uma seed do RNG do jogo. O
/// baralho é sorteado (o servidor não aceita baralho armado), então a seed é <b>procurada</b> até a mão satisfazer o
/// predicado do cenário (<see cref="Scenario.Holds"/>); a seed achada fica fixa aqui. Para procurar de novo (mudou o
/// roteiro, o motor ou o RNG): <c>LIMIAR_FIXTURES_SEARCH=1 dotnet test --filter FrameFixtureSearch</c>.
/// </summary>
internal static class FrameFixtureScenarios
{
    /// <summary>Seed fixa de cada cenário (achada por <c>FrameFixtureSearch</c>); sem entrada, a busca parte de 100.</summary>
    private static readonly Dictionary<string, ulong> Found = new()
    {
        ["01-wo-rodada1"] = 1,
        ["02-wo-rodada2"] = 1,
        ["03-showdown-sem-apostas"] = 1,
        ["04-aposta-call-compra"] = 13,
        ["05-raise"] = 1,
        ["06-compras-multiplas"] = 26,
        ["07-estouro-unico"] = 10,
        ["08-todos-estourados"] = 1,
        ["09-baralho-vazio"] = 1,
        ["10-side-pot-um-allin"] = 1,
        ["11-side-pot-dois-allins"] = 1,
        ["12-allin-recompra"] = 2,
        ["13-aposta-nao-paga"] = 1,
        ["14-empate-divide-pote"] = 19,
        ["15-fold-rodada2-showdown"] = 1,
        ["16-afk-escolha-carta"] = 1,
        ["17-afk-remocao"] = 1,
        ["18-afk-compra"] = 1,
        ["19-reconexao-janela-revelacao"] = 1,
        ["20-reconexao-compras-resync"] = 1,
    };

    private static readonly long[] Even = [600, 600, 600, 600];

    public static IReadOnlyList<Scenario> All { get; } =
    [
        S("01-wo-rodada1", 100, 0, Even, WoRound1, (e, _) => Awarded(e).ByForfeit && !e.OfType<HitPhaseEnded>().Any(),
            "W.O. na 1ª rodada: uma aposta, todos desistem; sem compras nem showdown"),
        S("02-wo-rodada2", 100, 1, Even, WoRound2, (e, _) => Awarded(e).ByForfeit && e.OfType<HitPhaseEnded>().Any(),
            "W.O. na 2ª rodada, depois das compras"),
        S("03-showdown-sem-apostas", 100, 2, Even, () => new Brain(), (e, _) => Showdown(e) is { Hands.Length: 4 },
            "Mesa passa (check) as duas rodadas, ninguém compra: showdown de 4"),
        S("04-aposta-call-compra", 100, 3, Even, BetCallOneHit, (e, _) => Showdown(e) is { } sd && sd.Hands.All(h => !h.Busted) && e.OfType<PlayerHit>().Any(),
            "Aposta + calls, cada um compra 1 carta, ninguém estoura"),
        S("05-raise", 100, 0, Even, RaiseWar, (e, _) => e.OfType<BetPlaced>().Any(b => b.Action == EBet.Raise) && Showdown(e) is not null,
            "Bet, raise e calls até o showdown"),
        S("06-compras-multiplas", 100, 1, Even, () => new Brain { Hit = c => c.HitsSoFar < 2 },
            (e, _) => e.OfType<PlayerHit>().Count() >= 6 && Showdown(e) is { } sd && sd.Hands.All(h => !h.Busted),
            "Várias voltas de compras (até 2 cartas por jogador), sem estouro"),
        S("07-estouro-unico", 100, 2, Even, () => new Brain { Hit = c => c.HitsSoFar < 1 + c.User },
            (e, _) => Showdown(e) is { } sd && sd.Hands.Count(h => h.Busted) == 1 && sd.Hands.Length >= 3,
            "Exatamente um jogador estoura no showdown; vence quem está dentro do limite"),
        S("08-todos-estourados", 100, 3, Even, () => new Brain { Hit = c => c.HitsSoFar < 3 },
            (e, _) => Showdown(e) is { } sd && sd.Hands.Length == 4 && sd.Hands.All(h => h.Busted),
            "Todos os 4 do showdown estouram: ranking pelo maior total (D-004)"),
        S("09-baralho-vazio", 100, 0, Even, () => new Brain { Hit = _ => true },
            (e, _) => e.OfType<HitPhaseEnded>().Any(h => h.Reason == HitPhaseEndReason.DeckEmpty),
            "Todos puxam até o baralho acabar: fase termina, quem não parou vira Stay (01 §5.5)"),
        S("10-side-pot-um-allin", 100, 1, [200, 600, 600, 600], () => AllInBy(0), (e, _) => Awarded(e) is { ByForfeit: false, Pots.Length: >= 2 },
            "Stack curto vai all-in e outro aumenta: pote principal + pote lateral"),
        S("11-side-pot-dois-allins", 100, 2, [200, 400, 600, 600], () => AllInBy(0, 1), (e, _) => Awarded(e) is { ByForfeit: false, Pots.Length: >= 3 },
            "Dois all-ins de tamanhos diferentes: 3 potes"),
        S("12-allin-recompra", 100, 0, [200, 200, 600, 600], () => AllInBy(0, 1),
            (e, v) => e.OfType<RebuyOffered>().Any(r => r.Seat == v) && Showdown(e) is not null,
            "O dono da fixture perde o all-in, fica com 0 e recebe RebuyOffer só para ele (a fixture vai até o HandCleanup)", throughCleanup: true),
        S("13-aposta-nao-paga", 100, 1, [1000, 600, 600, 600], () => AllInBy(0),
            (e, _) => e.OfType<BettingRoundEnded>().Any(r => !r.UncalledReturned.IsDefaultOrEmpty) && Showdown(e) is not null,
            "All-in maior que os stacks dos outros: a diferença volta (uncalledReturned) antes dos potes"),
        S("14-empate-divide-pote", 100, 2, Even, () => new Brain { Hit = c => c.HitsSoFar < 1 },
            (e, _) => Showdown(e) is { } sd && sd.Hands.Count(h => h.Rank == 1) >= 2 && Awarded(e).Pots.Any(p => p.Winners.Length >= 2),
            "Dois jogadores empatam no 1º lugar e dividem o pote"),
        S("15-fold-rodada2-showdown", 100, 3, Even, FoldInRound2, (e, _) => Showdown(e) is { Hands.Length: 3 },
            "Um desistente na 2ª rodada: showdown só com 3, o desistente não aparece"),
        S("16-afk-escolha-carta", 100, 0, Even, () => new Brain { SilentReveal = [2] },
            (e, _) => e.OfType<AfkStrikeChanged>().Any() && e.OfType<CardsRevealed>().Any(c => c.Reveals.Any(r => r.Auto)),
            "u2 não escolhe a carta: revelação automática (auto) e 1 strike"),
        S("17-afk-remocao", 100, 1, Even, () => new Brain { SilentReveal = [2], SilentBet = [2] },
            (e, _) => e.OfType<PlayerRemoved>().Any(r => r.Reason == RemovalReason.Afk),
            "u2 estoura o tempo na revelação e na aposta: 2º strike, fold e PlayerRemoved(afk)"),
        S("18-afk-compra", 100, 2, Even, () => new Brain { SilentHit = [1], Hit = c => c.HitsSoFar < 1 },
            (e, _) => e.OfType<PlayerStayed>().Any(p => p.Auto),
            "u1 não age na compra: Stay automático"),
        S("19-reconexao-janela-revelacao", 100, 3, Even, ReconnectInReveal, (e, _) => Showdown(e) is not null,
            "O dono reconecta na janela de revelação: SessionReplaced na conexão antiga, snapshot com reveal na nova"),
        S("20-reconexao-compras-resync", 100, 0, Even, ReconnectInHitPhase, (e, _) => e.OfType<PlayerHit>().Any() && Showdown(e) is not null,
            "O dono reconecta durante as compras e pede Resync no meio da mão"),
    ];

    // ------------------------------------------------------------ predicados

    private static PotsAwarded Awarded(IReadOnlyList<DomainEvent> e) => e.OfType<PotsAwarded>().Single();

    private static ShowdownRevealed? Showdown(IReadOnlyList<DomainEvent> e) => e.OfType<ShowdownRevealed>().SingleOrDefault();

    private static Scenario S(string slug, ulong seed, int viewer, long[] buyIns, Func<Brain> brain, Func<IReadOnlyList<DomainEvent>, int, bool> holds, string covers, bool throughCleanup = false) =>
        new(slug, SeedFor(slug, seed), viewer, buyIns, brain, holds, covers, throughCleanup);

    private static ulong SeedFor(string slug, ulong start) => Found.TryGetValue(slug, out var seed) ? seed : start;

    // ------------------------------------------------------------ roteiros

    private static Move CallOrAllIn(BetCtx c)
    {
        if (c.CanCheck) return Move.Check;
        var call = c.Legal.GetProperty("callAmount").GetInt64();
        return c.Legal.GetProperty("allInAmount") is { ValueKind: System.Text.Json.JsonValueKind.Number } a && call >= a.GetInt64() ? Move.AllIn : Move.Call;
    }

    private static Brain WoRound1()
    {
        var opened = false;
        return new Brain
        {
            Bet = c =>
            {
                if (!c.CanCheck) return Move.Fold;
                if (opened || c.MinBet is not { } min) return Move.Check;
                opened = true;
                return new Move(CBet.Bet, min);
            },
        };
    }

    private static Brain WoRound2()
    {
        var opened = false;
        return new Brain
        {
            Bet = c =>
            {
                if (c.Hand.BettingRound == 1) return c.Passive;
                if (!c.CanCheck) return Move.Fold;
                if (opened || c.MinBet is not { } min) return Move.Check;
                opened = true;
                return new Move(CBet.Bet, min);
            },
        };
    }

    private static Brain BetCallOneHit()
    {
        var opened = false;
        return new Brain
        {
            Hit = c => c.HitsSoFar < 1,
            Bet = c =>
            {
                if (c.Hand.BettingRound == 1 && c.CanCheck && !opened && c.MinBet is { } min)
                {
                    opened = true;
                    return new Move(CBet.Bet, min);
                }
                return c.Passive;
            },
        };
    }

    private static Brain RaiseWar()
    {
        var opened = false;
        var raised = false;
        return new Brain
        {
            Bet = c =>
            {
                if (c.Hand.BettingRound != 1) return c.Passive;
                if (c.CanCheck && !opened && c.MinBet is { } min)
                {
                    opened = true;
                    return new Move(CBet.Bet, min);
                }
                if (!c.CanCheck && opened && !raised && c.MinRaiseTo is { } to)
                {
                    raised = true;
                    return new Move(CBet.Raise, to);
                }
                return c.Passive;
            },
        };
    }

    /// <summary>
    /// Os usuários em <paramref name="shorts"/> vão all-in no 1º turno; o 1º não curto que age depois de um all-in aumenta
    /// (se puder); os demais pagam (ou vão all-in se o call consome o stack). Nas compras: ninguém compra.
    /// </summary>
    private static Brain AllInBy(params int[] shorts)
    {
        var done = new HashSet<int>();
        var raised = false;
        return new Brain
        {
            Bet = c =>
            {
                if (c.Hand.BettingRound != 1) return c.Passive;
                if (shorts.Contains(c.User) && done.Add(c.User)) return Move.AllIn;
                if (!shorts.Contains(c.User) && !raised && done.Count > 0 && c.MinRaiseTo is { } to)
                {
                    raised = true;
                    return new Move(CBet.Raise, to);
                }
                return CallOrAllIn(c);
            },
        };
    }

    private static Brain FoldInRound2()
    {
        var opened = false;
        var folded = false;
        return new Brain
        {
            Bet = c =>
            {
                if (c.Hand.BettingRound == 1) return c.Passive;
                if (c.CanCheck && !opened && c.MinBet is { } min)
                {
                    opened = true;
                    return new Move(CBet.Bet, min);
                }
                if (!c.CanCheck && !folded)
                {
                    folded = true;
                    return Move.Fold;
                }
                return c.Passive;
            },
        };
    }

    private static Brain ReconnectInReveal() => new()
    {
        Hooks =
        [
            (h => h.Phase == HandPhase.ChoosingReveal && h.Players.Values.Count(p => p.ChosenSlot is not null) >= 2,
                async r => await r.Cap.ConnectAsync(r.ViewerId)),
        ],
    };

    private static Brain ReconnectInHitPhase() => new()
    {
        Hit = c => c.HitsSoFar < 1,
        Hooks =
        [
            (h => h.Phase == HandPhase.HitOrStay && h.Players.Values.Any(p => !p.Hits.IsDefaultOrEmpty),
                async r =>
                {
                    await r.Cap.ConnectAsync(r.ViewerId);
                    await r.Cap.SettleAsync();
                    await r.Cap.Of(r.ViewerId).ResyncAsync(r.Table.TableId);
                }),
        ],
    };
}
