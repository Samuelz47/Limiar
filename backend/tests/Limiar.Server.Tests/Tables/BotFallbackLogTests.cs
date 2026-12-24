using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Projections;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Tables;

/// <summary>SEC-P09-03: a ação e o valor que o bot pretendia derivam das cartas fechadas e só saem em Debug.</summary>
public sealed class BotFallbackLogTests
{
    [Fact]
    public void Warning_carries_only_the_code_and_the_detail_stays_in_debug()
    {
        var log = new ListLogger<TableActor>();
        var decision = new BotDecision(new PlaceBet(2, 7, BetAction.Fold), true, "betting: Raise 120 ilegal (motivo)");

        TableActor.LogBotFallback(log, "tbl_test", 2, decision);

        var warning = Assert.Single(log.Entries, e => e.Level >= LogLevel.Information);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("(betting)", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Raise", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("120", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Fold", warning.Message, StringComparison.Ordinal);

        var debug = Assert.Single(log.Entries, e => e.Level == LogLevel.Debug);
        Assert.Contains("Raise 120 ilegal", debug.Message, StringComparison.Ordinal);
    }
}
