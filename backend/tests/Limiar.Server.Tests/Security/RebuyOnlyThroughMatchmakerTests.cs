using System.Reflection;
using System.Text.RegularExpressions;
using Limiar.Bots;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Tests.Tables;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// M4-T19 (pendência da M2-T8, D-028): a recompra só entra na mesa depois do débito na carteira. O único caminho que
/// aplica <see cref="Rebuy"/> é <see cref="TableActor.RebuyAsync"/>, chamado pelo <see cref="Matchmaker"/> em
/// <c>TopUpAndSubmitAsync</c> (débito → mesa → estorno se recusada; recompra do jogador e dos bots).
/// <see cref="TableActor.SubmitAsync"/> recusa <see cref="Rebuy"/> (regras de ouro 5 e 6, INV-02).
/// <para>
/// Os testes de arquitetura leem o IL do <c>Limiar.Server</c> (lambdas e máquinas de estado de <c>async</c> incluídas,
/// atribuídas ao tipo e ao método de origem), com o mesmo leitor de <see cref="ArchitectureSecurityTests"/>.
/// </para>
/// </summary>
public sealed class RebuyOnlyThroughMatchmakerTests
{
    private static readonly Assembly Server = typeof(TableActor).Assembly;

    internal const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // ------------------------------------------------------------ arquitetura (IL)

    [Fact]
    public void Only_the_Matchmaker_after_the_debit_calls_TableActor_RebuyAsync()
    {
        var rebuyAsync = typeof(TableActor).GetMethod(nameof(TableActor.RebuyAsync), All)!;

        var callers = SitesOf(m => Same(m, rebuyAsync)).Select(s => s.Source).Distinct().ToList();

        // TopUpAndSubmitAsync debita (carteira/banca → escrow) antes e estorna na recusa. Outro chamador = recompra que
        // pode pular o débito: precisa de revisão do Security antes de entrar nesta lista.
        Assert.Equal([$"{typeof(Matchmaker).FullName}.TopUpAndSubmitAsync"], callers);
    }

    [Fact]
    public void Hubs_never_call_the_table_cash_methods_directly()
    {
        // O hub manda Rebuy/LeaveTable ao Matchmaker pelo gateway, nunca direto ao actor (o mesmo assembly enxerga os
        // métodos internal: quem garante é este teste).
        string[] cash = [nameof(TableActor.RebuyAsync), nameof(TableActor.CheckRebuyAsync), nameof(TableActor.LeaveAsync), nameof(TableActor.SitAsync)];
        var fromHubs = SitesOf(m => m is MethodBase mb && mb.DeclaringType == typeof(TableActor) && cash.Contains(mb.Name))
            .Where(s => s.Owner.Namespace == "Limiar.Server.Hubs")
            .Select(s => s.Source)
            .ToList();
        Assert.Empty(fromHubs);
    }

    [Fact]
    public void Only_the_table_cash_methods_and_the_hub_intent_build_a_Rebuy()
    {
        // Onde o servidor monta um Rebuy: o RebuyAsync (aplica, depois do débito), o CheckRebuyAsync (simulação pura,
        // descartada) e o hub (intenção do cliente, que o gateway entrega ao Matchmaker). Nenhum outro tipo do servidor
        // tem por que montar uma recompra para a mesa.
        var builders = SitesOf(m => m is ConstructorInfo c && c.DeclaringType == typeof(Rebuy))
            .Select(s => s.Source).Distinct().Order(StringComparer.Ordinal).ToList();

        Assert.Equal(
            new[]
            {
                $"{typeof(TableHub).FullName}.{nameof(TableHub.Rebuy)}",
                $"{typeof(TableActor).FullName}.{nameof(TableActor.CheckRebuyAsync)}",
                $"{typeof(TableActor).FullName}.{nameof(TableActor.RebuyAsync)}",
            }.Order(StringComparer.Ordinal),
            builders);
    }

    [Fact]
    public void Self_check_the_scanner_attributes_lambdas_and_async_state_machines_to_their_source_method()
    {
        // TopUpAndSubmitAsync é async e chama RebuyAsync dentro de uma lambda: o teste acima só vale se o leitor enxerga
        // a chamada lá dentro (num tipo gerado pelo compilador) e a atribui ao método de origem.
        var rebuyAsync = typeof(TableActor).GetMethod(nameof(TableActor.RebuyAsync), All)!;
        var site = Assert.Single(SitesOf(m => Same(m, rebuyAsync)));
        Assert.NotEqual(typeof(Matchmaker), site.DeclaringType);
        Assert.StartsWith("<", site.DeclaringType.Name, StringComparison.Ordinal);
        Assert.Equal(typeof(Matchmaker), site.Owner);

        Assert.Equal("M", SourceMethod("<M>b__0", "<>c__DisplayClass5_0"));
        Assert.Equal("M", SourceMethod("<M>g__f|0_0", "Matchmaker"));
        Assert.Equal("M", SourceMethod("MoveNext", "<M>d__12"));
        Assert.Equal("M", SourceMethod("MoveNext", "<<M>b__0>d"));
        Assert.Equal("M", SourceMethod("M", "Matchmaker"));
    }

    // ------------------------------------------------------------ regressão (tempo de execução)

    [Fact]
    public async Task SubmitAsync_refuses_Rebuy_without_touching_stack_cash_book_or_events()
    {
        await using var t = TableHarness.Create();
        await t.SeatHumansAsync(3, buyIn: 600);
        Assert.Null(await t.Actor.CheckRebuyAsync(0, "human-0", 400)); // a recompra seria válida agora: a recusa é do caminho
        var before = await t.Actor.ReadCashAsync();
        var updates = t.Updates.Count;

        var refused = Assert.Throws<ArgumentException>(() => { _ = t.Actor.SubmitAsync(new Rebuy(0, 400)); });
        Assert.Contains(nameof(TableActor.RebuyAsync), refused.Message, StringComparison.Ordinal);
        await t.SyncAsync();

        Assert.Equal(600, t.State.Seats[0]!.Stack);
        Assert.Equal(updates, t.Updates.Count);
        var after = await t.Actor.ReadCashAsync();
        Assert.Equal(before, after);
        Assert.True(after.Conserved);
        Assert.Equal(0, t.Actor.ConservationViolations);

        // O caminho legítimo (o que o Matchmaker chama depois do débito) aplica a mesma recompra.
        Assert.True((await t.Actor.RebuyAsync(0, "human-0", 400)).Ok);
        Assert.Equal(1000, t.State.Seats[0]!.Stack);
        Assert.Equal(before.Book with { Rebuys = before.Book.Rebuys + 400 }, (await t.Actor.ReadCashAsync()).Book);
    }

    [Fact]
    public async Task Rebuy_posted_as_a_raw_command_is_refused_on_the_table_thread()
    {
        // Defesa em profundidade: Post é internal; um CommandMessage com Rebuy montado à mão não pode aplicar nada.
        var log = new ListLogger<TableActor>();
        await using var actor = NewActor(log);
        Assert.True((await actor.SitAsync(0, "human-0", 600)).Ok);
        var before = await actor.ReadCashAsync();

        var reply = new TaskCompletionSource<TableResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        actor.Post(new CommandMessage(new Rebuy(0, 400), null, reply));
        var result = await reply.Task;

        Assert.False(result.Ok);
        Assert.Empty(result.Events);
        Assert.Equal(600, actor.Current.State.Seats[0]!.Stack);
        Assert.Equal(before, await actor.ReadCashAsync());
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains("Rebuy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rebuy_straight_to_the_table_is_refused_and_INV_02_ledger_stays_clean()
    {
        // Antes da M4-T19 este caminho criava 100 fichas sem débito e a INV-02-LEDGER acusava (RebuyReplayTests).
        // Agora a mesa recusa e só a recompra pelo Matchmaker entra, com débito. O DisposeAsync do harness falha se a
        // INV-02-LEDGER registrar qualquer violação.
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        var actor = h.Table(seat.TableId).Actor;
        var balance = await h.Wallet.GetBalanceAsync("a");

        Assert.Throws<ArgumentException>(() => { _ = actor.SubmitAsync(new Rebuy(seat.Seat, 100)); });
        await h.SettleAsync();
        Assert.Equal(400, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(balance, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(h.Granted, h.ChipsInSystem);

        Assert.True((await h.Matchmaker.RebuyAsync("a", 100, Guid.NewGuid())).Ok);
        await h.SettleAsync();
        Assert.Equal(500, h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack);
        Assert.Equal(balance - 100, await h.Wallet.GetBalanceAsync("a"));

        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 });
        Assert.Equal(0, actor.ConservationViolations);
        Assert.Equal(0, h.Matchmaker.LedgerViolations);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    // ------------------------------------------------------------ apoio

    internal static TableActor NewActor(ILogger log) => new("tbl_t19", TableHarness.Rookie, new TableActorServices(
        new FakeClock(TableHarness.StartMs),
        new SeededRandomSource(19),
        new SeededRandomSource(19 ^ 0x5EED),
        new BotPolicy(BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"))),
        [.. Enumerable.Range(0, 32).Select(i => (byte)i)],
        new RecordingSink(),
        log));

    internal static bool Same(MemberInfo m, MethodBase target) =>
        m is MethodBase mb && mb.Module == target.Module && mb.MetadataToken == target.MetadataToken;

    /// <summary>Uma referência no IL: tipo de fora (<c>Owner</c>), tipo onde o IL está e "Tipo.Método" do código-fonte.</summary>
    internal sealed record Site(Type Owner, Type DeclaringType, string Source);

    /// <summary>
    /// Cada método do servidor cujo IL referencia um membro que satisfaz <paramref name="match"/>. Tipos aninhados
    /// (lambdas, máquinas de estado) contam para o tipo de fora; o método é o do código-fonte.
    /// </summary>
    internal static IEnumerable<Site> SitesOf(Func<MemberInfo, bool> match)
    {
        foreach (var type in Server.GetTypes())
            foreach (var m in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                if (m.GetMethodBody()?.GetILAsByteArray() is not { } il) continue;
                if (!ArchitectureSecurityTests.Operands(m, il).Any(match)) continue;
                var owner = Outermost(type);
                yield return new Site(owner, type, $"{owner.FullName}.{SourceMethod(m.Name, type.Name)}");
            }
    }

    private static Type Outermost(Type t)
    {
        while (t.DeclaringType is { } outer) t = outer;
        return t;
    }

    private static readonly Regex Generated = new("^<+([^<>]+)>", RegexOptions.CultureInvariant);

    /// <summary>
    /// Nome do método no código-fonte: <c>&lt;M&gt;b__0</c> (lambda), <c>&lt;M&gt;g__f|0_0</c> (função local) → <c>M</c>;
    /// <c>MoveNext</c> de <c>&lt;M&gt;d__12</c> (máquina de estado) → <c>M</c>.
    /// </summary>
    private static string SourceMethod(string method, string declaringTypeName)
    {
        if (Generated.Match(method) is { Success: true } m) return m.Groups[1].Value;
        if (Generated.Match(declaringTypeName) is { Success: true } t) return t.Groups[1].Value;
        return method;
    }
}
