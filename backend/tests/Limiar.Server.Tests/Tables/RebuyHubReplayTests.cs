using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Tests.Tables;

/// <summary>
/// M4-T18, ponta a ponta pelo hub (<c>Program</c> real, clientes SignalR reais): a recompra é idempotente até o ledger, não
/// só pelos 60 s do <see cref="CommandIdempotencyCache"/>. O cache do hub anda num relógio virtual (<see cref="ManualTime"/>):
/// passar 61 s nele faz a repetição atravessar o hub e chegar ao Matchmaker e à carteira. A mesa fica parada entre mãos
/// (avançar o relógio dela 61 s com os clientes pagando tudo quebra os jogadores e tira o comprador da mesa).
/// </summary>
public sealed class RebuyHubReplayTests
{
    [Fact]
    public async Task Same_rebuy_commandId_after_61_s_and_after_reconnecting_debits_and_applies_once()
    {
        var time = new ManualTime(1_796_320_800_000);
        await using var host = new AppHost(seed: 91, services: s => s.AddSingleton(sp =>
            new CommandIdempotencyCache(time, sp.GetRequiredService<IOptions<LimiarHubOptions>>())));
        var users = new List<GameClient>();
        foreach (var u in new[] { "a", "b" })
        {
            var c = await host.ConnectAsync(u);
            Assert.True((await c.JoinAsync()).Ok);
            users.Add(c);
        }
        await host.SettleAsync();
        var buyer = users[0];
        var seat = buyer.Seat!.Value;
        var tableId = buyer.TableId!;
        var wallet = host.Services.GetRequiredService<InMemoryWalletService>();
        var id = Guid.NewGuid();
        var key = Matchmaker.RebuyKey(buyer.UserId, id);
        Task<CommandAck> Rebuy(GameClient c, long amount) =>
            c.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(id, tableId, amount));
        int Debits() => wallet.Ledger.Count(l => l.IdempotencyKey == key);
        int Applied() => host.Sink.Updates.Where(u => u.TableId == tableId)
            .SelectMany(u => u.Events).OfType<PlayerRebought>().Count(r => r.Seat == seat);

        var first = await Rebuy(buyer, 100);
        await host.SettleAsync();
        Assert.True(first.Ok, first.Error?.Code);
        Assert.Equal((1, 1), (Debits(), Applied())); // C1: a chave no ledger é a do commandId do cliente

        // 61 s no relógio do hub: o ack guardado venceu.
        time.Advance(61_000);
        var afterWindow = await Rebuy(buyer, 100);
        await host.SettleAsync();
        Assert.True(afterWindow.Ok, afterWindow.Error?.Code);
        Assert.Equal((1, 1), (Debits(), Applied()));

        // Reconecta (sessão nova) e passa a janela de novo: mesmo desfecho, ainda 1 débito e 1 aplicação.
        var reconnected = await host.ConnectAsync(buyer.UserId);
        await host.SettleAsync();
        time.Advance(61_000);
        var afterReconnect = await Rebuy(reconnected, 100);
        var otherAmount = await reconnected.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(id, tableId, 50));
        await host.SettleAsync();
        Assert.True(afterReconnect.Ok, afterReconnect.Error?.Code);
        Assert.Equal(afterReconnect, otherAmount); // na janela do hub, o mesmo commandId devolve o mesmo ack
        Assert.Equal((1, 1), (Debits(), Applied()));

        // Outro valor com o mesmo commandId, depois da janela: INVALID_AMOUNT sem efeito (SEC-T8-01).
        time.Advance(61_000);
        var invalid = await reconnected.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(id, tableId, 50));
        await host.SettleAsync();
        Assert.Equal(ErrorCodes.InvalidAmount, invalid.Error?.Code);
        Assert.Equal((1, 1), (Debits(), Applied()));
        await CashChecks.AssertConservedAsync(host, users.Select(u => u.UserId).ToList());
    }

    /// <summary>Relógio virtual do cache (só <c>GetUtcNow</c>, que é o que o cache lê).</summary>
    private sealed class ManualTime(long startMs) : TimeProvider
    {
        private long _nowMs = startMs;

        public void Advance(long ms) => Interlocked.Add(ref _nowMs, ms);

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Interlocked.Read(ref _nowMs));
    }
}
