using System.Reflection;
using System.Text.RegularExpressions;
using Limiar.Server.Config;
using Limiar.Server.Matchmaking;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Matchmaking;

/// <summary>
/// P-136 (D-074, SEC-FX-03; M4-T29): a chave do buy-in do humano é só do servidor, <c>buyin:{mesa}:{assento}:{nonce}</c>,
/// com nonce novo a cada pedido. Nenhum caminho de produção aceita chave do cliente: o <see cref="JoinRequest"/> não tem
/// campo para ela e a costura de teste (<see cref="MatchmakerServices.BuyInNonceFactory"/>) é nula na DI.
/// </summary>
public sealed class BuyInServerKeyTests
{
    [Fact]
    public void JoinRequest_has_no_client_key()
    {
        Assert.Null(typeof(JoinRequest).GetProperty("IdempotencyKey"));
        var ctor = Assert.Single(typeof(JoinRequest).GetConstructors(), c => c.GetParameters().Length > 1);
        Assert.Equal(["Player", "Tier", "BuyIn"], ctor.GetParameters().Select(p => p.Name));
    }

    [Fact]
    public async Task Production_wiring_has_no_nonce_seam_and_each_buy_in_gets_a_fresh_server_key()
    {
        var services = new ServiceCollection();
        services.AddSingleton(LimiarConfig.Load(Path.Combine(AppContext.BaseDirectory, "config")));
        services.AddLogging();
        services.AddLimiarMatchmaking();
        await using var sp = services.BuildServiceProvider();
        var mm = sp.GetRequiredService<Matchmaker>();
        var wallet = sp.GetRequiredService<InMemoryWalletService>();

        var wired = (MatchmakerServices)typeof(Matchmaker).GetField("_s", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(mm)!;
        Assert.Null(wired.BuyInNonceFactory); // a costura só existe nos testes

        var player = new MatchmakingPlayer("u1", "Nome", "d1", "1.2.3.4");
        var keepAlive = new MatchmakingPlayer("u2", "Outro", "d2", "5.6.7.8");
        Assert.Equal(JoinStatus.Seated, (await mm.JoinAsync(new JoinRequest(keepAlive, "rookie", 500))).Status);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(JoinStatus.Seated, (await mm.JoinAsync(new JoinRequest(player, "rookie", 500))).Status);
            Assert.True((await mm.LeaveAsync("u1")).Ok);
            for (var spin = 0; spin < 200 && mm.Registry.TryGetSeat("u1", out _); spin++)
            {
                await mm.SyncAsync();
                await Task.Delay(10);
            }
            Assert.False(mm.Registry.TryGetSeat("u1", out _));
        }

        var keys = wallet.Ledger.Where(e => e.Account == "user:u1" && e.Reason == LedgerReasons.TableBuyIn).Select(e => e.IdempotencyKey).ToList();
        Assert.Equal(3, keys.Count);
        Assert.Equal(3, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, k => Assert.Matches(new Regex("^buyin:[^:]+:[0-5]:[0-9a-f]{32}$"), k));
    }
}
