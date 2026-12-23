using System.Reflection;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Hubs;
using Microsoft.AspNetCore.SignalR.Client;
using EngineBetAction = Limiar.Engine.Betting.BetAction;
using EngineChooseReveal = Limiar.Engine.Hand.ChooseReveal;
using EngineHitDecision = Limiar.Engine.Hand.HitDecision;
using EngineHitOrStay = Limiar.Engine.Hand.HitOrStay;
using EnginePlaceBet = Limiar.Engine.Betting.PlaceBet;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #202 (P-04 = SEC-T12-01), <c>docs/reviews/m4-200-201-202-security-review.md</c> (D-165): a tradução saiu
/// do hub sem mudar nenhum comando, e o caminho novo não dá ao hub acesso a cartas.
/// </summary>
public sealed class Review202SecurityTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Todo valor do contrato chega à mesa como o comando do motor de mesmo nome, com o assento do servidor e o resto intacto.</summary>
    [Fact]
    public async Task SEC_R202_every_play_command_reaches_the_table_unchanged()
    {
        await using var host = await HubTestHost.StartAsync(o => (o.CommandsPerSecond, o.UserCommandsPerSecond, o.UserCommandBurst) = (1_000, 1_000, 1_000));
        host.Gateway.Seat("ana", seat: 4);
        var hub = await host.ConnectAsync("ana");
        var hand = Guid.NewGuid();
        var expected = new List<TableCommand>();
        async Task SendAsync(string method, object command, TableCommand engine)
        {
            Assert.True((await hub.InvokeAsync<CommandAck>(method, command)).Ok);
            expected.Add(engine);
        }

        foreach (var action in Enum.GetValues<BetAction>())
            foreach (var amount in new long?[] { null, 0, -1, long.MaxValue })
                await SendAsync("PlaceBet", new PlaceBetCommand(Guid.NewGuid(), "tbl_A", hand, int.MaxValue, action, amount),
                    new PlayHand(new EnginePlaceBet(4, int.MaxValue, Enum.Parse<EngineBetAction>(action.ToString()), amount)));
        foreach (var decision in Enum.GetValues<HitDecision>())
            await SendAsync("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), "tbl_A", hand, 63, decision),
                new PlayHand(new EngineHitOrStay(4, 63, Enum.Parse<EngineHitDecision>(decision.ToString()))));
        foreach (var slot in new[] { 0, 1, 2, -1, int.MaxValue })
            await SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), "tbl_A", hand, slot), new PlayHand(new EngineChooseReveal(4, slot)));

        Assert.Equal(expected, host.Gateway.Submitted.Select(s => s.Command));
        Assert.All(host.Gateway.Submitted, s => Assert.Equal(hand, s.HandId));
        // Enum fora do contrato (o JSON do hub já o recusa) não vira comando nenhum.
        Assert.Null(ClientHandCommands.PlaceBet(4, 1, (BetAction)99, null));
        Assert.Null(ClientHandCommands.HitOrStay(4, 1, (HitDecision)99));
    }

    /// <summary>
    /// Do motor, o hub só alcança <c>Limiar.Engine.Table</c>, pelo IL e pelas assinaturas de tudo o que ele chama. Vale também para o
    /// que ele recebe de <c>Tables/</c>: um auxiliar novo que devolvesse mão, carta, projeção ou comando do motor quebraria aqui.
    /// </summary>
    [Fact]
    public void SEC_R202_the_hub_reaches_nothing_of_the_engine_but_the_table()
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        void Add(Type? t)
        {
            if (t is null) return;
            if (t.HasElementType) { Add(t.GetElementType()); return; }
            if (t.IsGenericType) foreach (var a in t.GetGenericArguments()) Add(a);
            if (t.Namespace?.StartsWith("Limiar.Engine", StringComparison.Ordinal) == true) reached.Add(t.Namespace);
        }

        var calls = 0;
        foreach (var type in typeof(TableHub).Assembly.GetTypes().Where(t => t.Namespace == typeof(TableHub).Namespace))
            foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                foreach (var local in method.GetMethodBody()?.LocalVariables ?? []) Add(local.LocalType);
                foreach (var member in ArchitectureSecurityTests.Operands(method, method.GetMethodBody()?.GetILAsByteArray() ?? []).Append(method))
                {
                    calls++;
                    Add(member as Type ?? member.DeclaringType);
                    if (member is FieldInfo f) Add(f.FieldType);
                    if (member is MethodInfo m) Add(m.ReturnType);
                    if (member is MethodBase b) foreach (var p in b.GetParameters()) Add(p.ParameterType);
                    if (member is MethodBase { IsGenericMethod: true } g) foreach (var a in g.GetGenericArguments()) Add(a);
                }
            }
        Assert.True(calls > 1_000, $"leitura vazia: {calls}");
        Assert.Equal(["Limiar.Engine.Table"], reached);
    }
}
