using System.Reflection;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Tests.Tables;
using Microsoft.Extensions.Logging;
using static Limiar.Server.Tests.Security.RebuyOnlyThroughMatchmakerTests;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// P-68: um humano só entra na mesa depois do débito do buy-in, por <see cref="TableActor.SitAsync"/>, chamado só pelo
/// <c>Matchmaker.SeatHumanAsync</c>. Mesmo desenho do <see cref="RebuyOnlyThroughMatchmakerTests"/> (M4-T19), com o mesmo
/// leitor de IL: se outro caminho do servidor passar a sentar um humano, estes testes quebram.
/// </summary>
public sealed class SitOnlyThroughMatchmakerTests
{
    private static List<string> CallersOf(string method)
    {
        var target = typeof(TableActor).GetMethod(method, All)!;
        return [.. SitesOf(m => Same(m, target)).Select(s => s.Source).Distinct()];
    }

    [Fact]
    public void Only_the_Matchmaker_after_the_debit_calls_the_table_seating_methods()
    {
        Assert.Equal([$"{typeof(Matchmaker).FullName}.SeatHumanAsync"], CallersOf(nameof(TableActor.SitAsync)));
        Assert.Equal([$"{typeof(Matchmaker).FullName}.SeatBotAsync"], CallersOf(nameof(TableActor.SeatBotAsync)));
        Assert.True(typeof(TableActor).GetMethod(nameof(TableActor.SitAsync), All)!.IsAssembly); // internal
    }

    [Fact]
    public void Only_the_table_seating_methods_build_a_SitDown()
    {
        var builders = SitesOf(m => m is ConstructorInfo c && c.DeclaringType == typeof(SitDown)).Select(s => s.Source).Distinct();
        Assert.Equal(
            [$"{typeof(TableActor).FullName}.{nameof(TableActor.SeatBotAsync)}", $"{typeof(TableActor).FullName}.{nameof(TableActor.SitAsync)}"],
            builders.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SubmitAsync_refuses_a_human_SitDown_without_touching_the_table()
    {
        await using var t = TableHarness.Create();
        var refused = Assert.Throws<ArgumentException>(() => { _ = t.Actor.SubmitAsync(new SitDown(0, "human-0", 600)); });
        Assert.Contains(nameof(TableActor.SitAsync), refused.Message, StringComparison.Ordinal);
        await t.SyncAsync();
        Assert.Null(t.State.Seats[0]);
        Assert.Empty(t.Updates);

        Assert.True((await t.Actor.SitAsync(0, "human-0", 600)).Ok); // o mesmo pedido, pelo caminho do Matchmaker
        Assert.Equal(600, (await t.Actor.ReadCashAsync()).Book.BuyIns);
    }

    [Fact]
    public async Task Human_SitDown_posted_as_a_raw_command_is_refused_on_the_table_thread()
    {
        var log = new ListLogger<TableActor>();
        await using var actor = NewActor(log);
        var reply = new TaskCompletionSource<TableResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        actor.Post(new CommandMessage(new SitDown(0, "human-0", 600), null, reply));

        Assert.False((await reply.Task).Ok);
        Assert.Null(actor.Current.State.Seats[0]);
        Assert.Equal(TableCashBook.Empty, (await actor.ReadCashAsync()).Book);
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains("SitDown", StringComparison.Ordinal));
    }

    /// <summary>A desistência atômica do #176 (P-08) vale no caminho novo: cancelado antes de a mesa pegar, nunca é aplicado.</summary>
    [Fact]
    public async Task SitAsync_given_up_before_the_table_takes_it_is_never_applied()
    {
        await using var actor = NewActor(new ListLogger<TableActor>());
        using var gate = new ManualResetEventSlim();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = actor.InvokeAsync(_ => { inside.SetResult(); return gate.Wait(TimeSpan.FromSeconds(20)); });
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var claim = new TableClaim();
        var sit = actor.SitAsync(0, "human-0", 600, claim);
        Assert.True(claim.TryCancel());
        gate.Set();

        Assert.Equal(TableCashBook.Empty, (await actor.ReadCashAsync()).Book); // depois do SitDown na fila
        Assert.Null(actor.Current.State.Seats[0]);
        Assert.False(sit.IsCompleted);
    }
}
