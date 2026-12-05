using Limiar.Server.Config;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Matchmaking;

public sealed class MatchmakingWiringTests
{
    [Theory]
    [InlineData("200.10.20.5", "v4:200.10.20")]
    [InlineData("::ffff:200.10.20.5", "v4:200.10.20")]
    [InlineData("2001:db8:1:2:3:4:5:6", "v6:20010db800010002")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("não-é-ip", null)]
    public void Network_prefix_is_ipv4_slash_24_or_ipv6_slash_64(string? ip, string? expected) =>
        Assert.Equal(expected, NetworkPrefix.Of(ip));

    [Fact]
    public async Task AddLimiarMatchmaking_resolves_a_working_matchmaker_with_the_signup_bonus_as_dev_balance()
    {
        var services = new ServiceCollection();
        services.AddSingleton(LimiarConfig.Load(Path.Combine(AppContext.BaseDirectory, "config")));
        services.AddLogging();
        services.AddLimiarMatchmaking();
        await using var sp = services.BuildServiceProvider();

        var mm = sp.GetRequiredService<Matchmaker>();
        Assert.Same(sp.GetRequiredService<TableRegistry>(), mm.Registry);
        Assert.Same(sp.GetRequiredService<InMemoryWalletService>(), sp.GetRequiredService<IWalletService>());

        var bonus = sp.GetRequiredService<LimiarConfig>().Economy.SignupBonus;
        Assert.Equal(bonus, await sp.GetRequiredService<IWalletService>().GetBalanceAsync("u1"));

        var r = await mm.JoinAsync(new JoinRequest(new MatchmakingPlayer("u1", "Nome", "d1", "1.2.3.4"), "rookie", 500));
        Assert.Equal(JoinStatus.Seated, r.Status);
        Assert.True(mm.Registry.TryGetSeat("u1", out var seat));
        Assert.Equal(1, mm.Registry.CountTables("rookie"));
        Assert.Equal(1, mm.Registry.CountHumans("rookie"));
        Assert.Null(mm.Registry.FindUserId(seat.TableId, "outro"));
        Assert.Equal("u1", mm.Registry.FindUserId(seat.TableId, seat.PlayerId));
    }
}
