using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// P-143 (M4-T18, 02 §6, 03 §5 regra 7): a recompra incerta de <b>bot</b>. Ela passa pelo mesmo <c>TopUpAndSubmitAsync</c>
/// da humana, mas quem pede é o fim de mão, com a chave do servidor <c>botrebuy:{mesa}:{assento}:{mão}</c>, e o assento
/// retido é pulado nas recompras seguintes. Aqui o bot cai abaixo de 30% jogando, com o débito sem resposta: gravado ou não.
/// </summary>
public abstract class BotRebuyUncertainScenarios
{
    /// <summary>
    /// Nesta seed o bot do assento 1 cai abaixo de 30% do buy-in ainda com fichas e continua assim nas mãos seguintes. O
    /// teste confere isso por asserção: se as regras ou o bot mudarem a partida, ele falha em vez de passar vazio.
    /// </summary>
    private const ulong Seed = 27;

    private const int HandsRetained = 3;

    private protected abstract Task<PgDatabase?> DatabaseAsync();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task P_143_bot_rebuy_with_an_uncertain_debit_is_retained_reverted_once_and_rebought_once(bool committed)
    {
        await using var db = await DatabaseAsync();
        FlakyRebuyWallet? flaky = null;
        await using var h = new MatchmakerHarness(Seed, pg: db, wrapWallet: w => flaky = new FlakyRebuyWallet(w));
        var human = await h.SeatAsync(Guid.NewGuid().ToString(), buyIn: 1000);
        var table = human.TableId;
        flaky!.SabotageFirst(k => k.StartsWith("botrebuy:", StringComparison.Ordinal), committed, topUpThrows: 3, revertThrows: int.MaxValue);

        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 1, maxMs: 1_200_000);

        // A recompra é de um bot, com a chave dele (mesa, assento e a mão que acabou) nas 3 tentativas.
        var request = flaky.TopUps.First(t => t.IdempotencyKey == flaky.Key);
        var seat = request.Seat;
        var bot = Events().OfType<PlayerSeated>().Single(s => s.Seat == seat);
        Assert.True(bot.IsBot);
        var buyIn = bot.Stack;
        var hand = (await EscrowAsync(human.Seat)).HandNumber;
        var key = $"botrebuy:{table}:{seat}:{hand}";
        Assert.Equal(key, flaky.Key);
        Assert.Equal([request, request, request], flaky.TopUps);
        Assert.Equal(1, h.Matchmaker.UncertainRebuys);

        var debit = committed ? request.Amount : 0;
        Assert.Equal(buyIn - StackAtLastHand(), request.Amount);
        await AssertRetainedAsync();

        // Mãos seguintes com o bot ainda abaixo de 30%: o assento retido não pede outra recompra, e o escrow dele anda com a
        // mesa por delta, guardando o débito incerto (P-146).
        for (var i = 0; i < HandsRetained; i++)
        {
            await NextHandAsync();
            await AssertRetainedAsync();
        }

        // A carteira volta: o estorno desfaz o débito uma vez (se ele foi gravado) e solta o assento.
        flaky.RevertThrows = 0;
        await h.AdvanceUntilAsync(() => h.Matchmaker.RetainedSeats == 0);
        Assert.Equal(committed ? [(key, -request.Amount), ("revert:" + key, request.Amount)] : [], await LedgerOfAsync(key));
        var recorded = await (db?.Wallet ?? (IWalletService)h.Wallet).FindTopUpAsync(request);
        if (committed) Assert.Equal((false, ErrorCodes.ServerDraining), (recorded!.Ok, recorded.Code));
        else Assert.Null(recorded);
        Assert.Empty(Rebought());
        await AssertChipsAsync();

        // No fim de mão seguinte o bot, ainda abaixo de 30%, recompra com uma chave nova: um débito e uma aplicação.
        await NextHandAsync();
        var low = StackAtLastHand();
        AssertBelowRebuyThreshold(low);
        var nextKey = $"botrebuy:{table}:{seat}:{(await EscrowAsync(human.Seat)).HandNumber}";
        Assert.NotEqual(key, nextKey);
        var next = Assert.Single(flaky.TopUps.Skip(3), t => t.Seat == seat);
        Assert.Equal((nextKey, buyIn - low), (next.IdempotencyKey, next.Amount));
        Assert.Equal([(nextKey, -next.Amount)], await LedgerOfAsync(nextKey));
        Assert.Equal(next.Amount, Assert.Single(Rebought()).Amount);
        Assert.Equal(buyIn, (await EscrowAsync(seat)).Stack);
        await AssertChipsAsync();

        await NextHandAsync();
        Assert.Single(Rebought());
        Assert.Equal((1L, 0, 0L), (h.Matchmaker.UncertainRebuys, h.Matchmaker.RetainedSeats, h.Matchmaker.LedgerViolations));
        await AssertChipsAsync();

        IEnumerable<DomainEvent> Events() => h.Sink.Updates.Where(u => u.TableId == table).SelectMany(u => u.Events);
        IEnumerable<PlayerRebought> Rebought() => Events().OfType<PlayerRebought>().Where(r => r.Seat == seat);
        long StackAtLastHand() => Events().OfType<PotsAwarded>().Last().Stacks.Single(s => s.Seat == seat).Amount;

        async Task NextHandAsync()
        {
            var before = Events().OfType<PotsAwarded>().Count();
            await h.AdvanceUntilAsync(() => Events().OfType<PotsAwarded>().Count() > before);
        }

        void AssertBelowRebuyThreshold(long stack)
        {
            var limit = MatchmakerHarness.Economy.House.BotRebuyBelowFraction * buyIn;
            Assert.True(stack > 0 && stack < limit, $"o bot não está abaixo do corte: stack {stack}, corte {limit} (seed {Seed})");
        }

        async Task AssertRetainedAsync()
        {
            AssertBelowRebuyThreshold(StackAtLastHand());
            Assert.Equal(1, h.Matchmaker.RetainedSeats);
            Assert.Equal(3, flaky.TopUps.Count(t => t.Seat == seat)); // só as tentativas da 1ª
            Assert.Empty(Rebought());
            var (botEscrow, humanEscrow) = (await EscrowAsync(seat), await EscrowAsync(human.Seat));
            Assert.Equal((humanEscrow.HandNumber, StackAtLastHand() + debit), (botEscrow.HandNumber, botEscrow.Stack));
            await AssertChipsAsync();
        }

        async Task<EscrowEntry> EscrowAsync(int at) =>
            (await (db?.Escrow ?? (IEscrowStore)h.Escrow).GetAsync(table, at))!;

        async Task<List<(string, long)>> LedgerOfAsync(string of)
        {
            var ledger = db is null ? h.Wallet.Ledger : await db.TableLedgerAsync();
            var entries = ledger.Where(l => l.IdempotencyKey == of || l.IdempotencyKey == "revert:" + of).ToList();
            Assert.All(entries, l => Assert.Equal("house:rookie", l.Account));
            return [.. entries.Select(l => (l.IdempotencyKey, l.Delta))];
        }

        async Task AssertChipsAsync()
        {
            if (db is null) Assert.Equal(h.Granted, h.ChipsInSystem);
            else Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        }
    }
}

/// <summary>Com a carteira, o escrow e o ledger em memória.</summary>
public sealed class BotRebuyUncertainTests : BotRebuyUncertainScenarios
{
    private protected override Task<PgDatabase?> DatabaseAsync() => Task.FromResult<PgDatabase?>(null);
}

/// <summary>O mesmo cenário no PostgreSQL (<c>house_ledger</c>, <c>wallet_operations</c> e <c>table_escrow</c> reais).</summary>
[Collection("pg")]
public sealed class PgBotRebuyUncertainTests(PgContainerFixture pg) : BotRebuyUncertainScenarios
{
    private protected override async Task<PgDatabase?> DatabaseAsync() => await pg.CreateAsync();
}
