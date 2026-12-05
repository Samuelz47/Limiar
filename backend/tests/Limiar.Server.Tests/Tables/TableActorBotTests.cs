using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Tables;

namespace Limiar.Server.Tests.Tables;

/// <summary>M2-T3: agendamento dos bots com atraso uniforme de 2.000–4.000 ms (01 §9.1, 04 A2).</summary>
public sealed class TableActorBotTests
{
    private const long Start = TableHarness.StartMs;

    [Theory]
    [InlineData(0)]     // 2.000 ms
    [InlineData(1)]
    [InlineData(1_234)]
    [InlineData(2_000)] // 4.000 ms
    public async Task Bot_acts_exactly_after_the_drawn_delay_within_2000_to_4000_ms(int drawn)
    {
        await using var t = TableHarness.Create(new FixedRandom(drawn));
        await t.SeatBotsAsync(4);
        var reveal = Assert.Single(t.Events.OfType<RevealPhaseStarted>());
        var actAt = Start + 2_000 + drawn;

        await t.AdvanceToAsync(actAt - 1);
        Assert.Empty(t.Events.OfType<PlayerReady>());

        await t.AdvanceToAsync(actAt);
        Assert.Equal(4, t.Events.OfType<PlayerReady>().Count());
        Assert.All(t.Updates.Where(u => u.Events.OfType<PlayerReady>().Any()), u => Assert.Equal(actAt, u.ServerTimeMs));
        Assert.True(actAt - reveal.DeadlineMs < 0);
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    [InlineData(3UL)]
    public async Task Bots_play_full_hands_always_within_the_window_and_never_time_out(ulong seed)
    {
        await using var t = TableHarness.Create(seed: seed);
        await t.RunWithRefillAsync(15 * 60_000); // 15 min virtuais

        var updates = t.Updates;
        Assert.True(t.State.HandNumber >= 10, $"só {t.State.HandNumber} mãos");
        Assert.Empty(updates.SelectMany(u => u.Events).OfType<AutoActionTaken>()); // bot nunca estoura o tempo

        var delays = new List<long>();
        long? revealAt = null;
        (int Seat, long At)? turn = null;
        foreach (var u in updates)
        {
            foreach (var e in u.Events)
            {
                switch (e)
                {
                    case PlayerReady r when revealAt is { } at:
                        delays.Add(u.ServerTimeMs - at);
                        break;
                    case BetPlaced { Auto: false } b when turn is { } open && b.Seat == open.Seat:
                        delays.Add(u.ServerTimeMs - open.At);
                        turn = null;
                        break;
                    case PlayerHit h when turn is { } open && h.Seat == open.Seat:
                        delays.Add(u.ServerTimeMs - open.At);
                        turn = null;
                        break;
                    case PlayerStayed { Auto: false } s when turn is { } open && s.Seat == open.Seat:
                        delays.Add(u.ServerTimeMs - open.At);
                        turn = null;
                        break;
                }
            }
            // O que abre o próximo turno vem depois da ação no mesmo lote.
            if (u.Events.OfType<RevealPhaseStarted>().Any()) revealAt = u.ServerTimeMs;
            if (u.Events.OfType<CardsRevealed>().Any()) revealAt = null;
            if (u.Events.OfType<TurnStarted>().LastOrDefault() is { } ts) turn = (ts.Seat, u.ServerTimeMs);
            if (u.Events.OfType<HandEnded>().Any()) turn = null;
        }

        Assert.True(delays.Count > 50, $"só {delays.Count} decisões medidas");
        Assert.All(delays, d => Assert.InRange(d, 2_000, 4_000));
        Assert.True(delays.Distinct().Count() > 10, "atraso deveria variar (uniforme)");
    }

    [Fact]
    public async Task State_version_rises_by_one_per_event_and_chips_are_conserved()
    {
        await using var t = TableHarness.Create(seed: 7);
        await t.RunWithRefillAsync(10 * 60_000, buyIn: 400);

        var expected = 1L;
        foreach (var u in t.Updates)
        {
            Assert.Equal(expected, u.FirstVersion);
            expected = u.LastVersion + 1;
        }
        Assert.Equal(expected - 1, t.Actor.Current.StateVersion);

        // Regra de ouro 6: Σ stacks + Σ potes = Σ buy-ins − Σ cash-outs.
        var buyIns = t.Events.OfType<PlayerSeated>().Sum(s => s.Stack) + t.Events.OfType<PlayerRebought>().Sum(r => r.Amount);
        var cashOuts = t.Events.OfType<PlayerRemoved>().Sum(r => r.CashOut);
        Assert.Equal(buyIns - cashOuts, t.State.ChipsOnTable);
    }

    [Theory]
    [InlineData(11UL)]
    [InlineData(12UL)]
    [InlineData(13UL)]
    public async Task Broke_bot_is_removed_when_the_rebuy_window_closes(ulong seed)
    {
        // Stacks no mínimo: em 30 min alguém zera, fica sentado fora e sai 10 s depois (CASH-04).
        await using var t = TableHarness.Create(seed: seed);
        await t.RunWithRefillAsync(30 * 60_000, buyIn: 200);

        // Ofertas cujo prazo cai depois do fim da simulação ainda estão abertas.
        var offers = t.Updates.SelectMany(u => u.Events.OfType<RebuyOffered>().Select(o => (u.ServerTimeMs, o)))
            .Where(x => x.o.DeadlineMs <= t.Clock.NowMs).ToList();
        Assert.NotEmpty(offers);
        foreach (var (at, offer) in offers)
        {
            Assert.Equal(at + 10_000, offer.DeadlineMs);
            var removal = t.Updates.Single(u => u.Events.OfType<PlayerRemoved>()
                .Any(r => r.Seat == offer.Seat && r.Reason == RemovalReason.Broke) && u.ServerTimeMs == offer.DeadlineMs);
            Assert.NotNull(removal);
        }
    }

    [Fact]
    public async Task Human_and_bots_share_the_table_and_the_human_turn_still_times_out()
    {
        await using var t = TableHarness.Create(new FixedRandom(500));
        await t.SeatBotsAsync(3);
        Assert.True((await t.Actor.SubmitAsync(new SitDown(5, "human-5", 1000))).Ok);
        Assert.Equal(TablePhase.InHand, t.State.Phase);

        await t.AdvanceAsync(10_000);
        var auto = Assert.Single(t.Events.OfType<AutoActionTaken>());
        Assert.Equal(5, auto.Seat); // só o humano estourou a revelação
        Assert.Equal(3, t.Events.OfType<PlayerReady>().Count());
        Assert.Equal(HandPhase.Betting, t.State.Hand!.Phase);
    }
}
