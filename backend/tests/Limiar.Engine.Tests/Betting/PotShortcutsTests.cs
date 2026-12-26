using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Testing;
using static Limiar.Engine.Tests.Betting.BetKit;
using static Limiar.Engine.Tests.Hand.HandTestKit;

namespace Limiar.Engine.Tests.Betting;

/// <summary>BET-11: atalhos ½ POTE e POTE (01 §5.2.1, P-40), e os valores finais dos eventos de fichas (P-28).</summary>
public class PotShortcutsTests
{
    private static PotShortcuts? Shortcuts(EngineResult r) => BettingRules.Shortcuts(r.State, r.State.ToActSeat!.Value);

    [Fact] // os números da tabela de 01 §5.2.1
    public void BET_11_numeric_example()
    {
        var r = Round1(10, 1000, 1000, 520, 1000);
        Assert.Equal(new PotShortcuts(20, 40), Shortcuts(r)); // A: pote 40, nada a pagar

        r = r.Act(BetAction.Bet, 40).Ok();
        Assert.Equal(new PotShortcuts(100, 160), Shortcuts(r)); // B: pote 80 + pagar 40 = 120

        r = r.Act(BetAction.Raise, 160).Ok();
        Assert.Equal(new PotShortcuts(360, 510), Shortcuts(r)); // C: pote 240 + pagar 160 = 400; POTE 560 → all-in de 510

        r = r.Act(BetAction.Raise, 510).Ok();
        Assert.True(r.State.Players[2].AllIn);
    }

    [Fact]
    public void BET_11_odd_pot_rounds_half_down()
    {
        var r = Round1(10, 1000, 1000, 1000, 7); // antes 10 + 10 + 10 + 7
        Assert.Equal(new PotShortcuts(18, 37), Shortcuts(r));
    }

    [Fact]
    public void BET_11_no_shortcut_without_a_legal_bet_or_raise_amount()
    {
        // BET-05: all-in incompleto fecha a ação de quem já agiu.
        var r = Round1(10, 1000, 1000, 160, 1000)
            .Act(BetAction.Bet, 100).Ok().Act(BetAction.Call).Ok().Act(BetAction.AllIn).Ok().Act(BetAction.Call).Ok();
        Assert.Null(r.Legal().MaxRaiseTo);
        Assert.Null(Shortcuts(r));

        // Stack não cobre o aumento mínimo: só resta o all-in.
        r = Round1(10, 1000, 60, 1000, 1000).Act(BetAction.Bet, 40).Ok();
        Assert.Equal(50, r.Legal().AllInAmount);
        Assert.Null(Shortcuts(r));

        Assert.Null(BettingRules.Shortcuts(r.State, 2)); // não é a vez dele
    }

    /// <summary>
    /// Mãos ao acaso (seed fixa): todo atalho é aceito pelo motor, POTE ≥ ½ POTE, e os valores finais do evento são os do
    /// estado do motor.
    /// </summary>
    [Fact]
    public void BET_11_and_P_28_hold_in_random_rounds()
    {
        var rng = new SeededRandomSource(228);
        int accepted = 0, returned = 0;
        for (var hand = 0; hand < 1_500; hand++)
        {
            var r = Round1(10, [.. Enumerable.Range(0, 4 + rng.NextInt(3)).Select(_ => 1L + rng.NextInt(rng.NextInt(4) == 0 ? 30 : 900))]);
            while (r.State.Phase is HandPhase.Betting or HandPhase.HitOrStay)
            {
                if (r.State.Phase == HandPhase.HitOrStay)
                {
                    r = Round2(r);
                    continue;
                }

                var legal = r.Legal();
                var shortcuts = Shortcuts(r);
                Assert.Equal(legal.MaxRaiseTo is null, shortcuts is null);
                var seat = r.State.ToActSeat!.Value;
                if (shortcuts is { } s)
                {
                    Assert.True(s.HalfPotTo <= s.PotTo);
                    var action = legal.MinBet is null ? BetAction.Raise : BetAction.Bet;
                    r.Act(action, s.HalfPotTo).Ok();
                    r.Act(action, s.PotTo).Ok();
                    accepted++;
                }

                r = rng.NextInt(6) switch
                {
                    0 when legal.CanFold => r.Act(BetAction.Fold).Ok(),
                    1 when legal.AllInAmount is not null => r.Act(BetAction.AllIn).Ok(),
                    2 when shortcuts is not null => r.Act(legal.MinBet is null ? BetAction.Raise : BetAction.Bet, shortcuts.HalfPotTo).Ok(),
                    3 when shortcuts is not null => r.Act(legal.MinBet is null ? BetAction.Raise : BetAction.Bet, shortcuts.PotTo).Ok(),
                    _ => r.Act(legal.CanCheck ? BetAction.Check : BetAction.Call).Ok(),
                };

                var bet = r.Single<BetPlaced>();
                var back = 0L;
                if (r.Events.OfType<BettingRoundEnded>().SingleOrDefault() is { } ended)
                {
                    Assert.Equal(r.State.PlayersInOrder.Select(SeatChips.Of), ended.Seats);
                    back = ended.UncalledReturned.Where(u => u.Seat == seat).Sum(u => u.Amount);
                    returned += ended.UncalledReturned.Length;
                }
                Assert.Equal(r.State.Players[seat].HandContrib + back, bet.HandContrib);
                if (back == 0) Assert.Equal(r.State.Players[seat].Status, bet.Status);
            }
        }
        Assert.True(accepted > 1_000 && returned > 100, $"{accepted} atalhos, {returned} devoluções");
    }
}
