using Limiar.Server.Hubs;
using Limiar.Server.Social;
using Limiar.Server.Tests.Hubs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Limiar.Server.Tests;

public sealed class SocialPresenceTests
{
    private readonly PresenceClock _clock = new();

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task Social_desligado_nao_informa_presenca(string? socialEnabled)
    {
        var registry = Registry(socialEnabled);
        var user = Guid.NewGuid();
        var connection = Connect(registry, user);
        Assert.True(registry.IsCurrent(user.ToString("D"), connection.ConnectionId));
        Assert.Null(registry.IsFriendOnline(user));

        await Disconnect(registry, connection);
        Assert.Null(registry.IsFriendOnline(user));
    }

    [Fact]
    public async Task Queda_mantem_online_por_60_segundos_e_api_reiniciada_comeca_offline()
    {
        var registry = Registry();
        var user = Guid.NewGuid();
        Assert.False(registry.IsFriendOnline(user));

        var connection = Connect(registry, user);
        Assert.True(registry.IsFriendOnline(user));
        Assert.False(Registry().IsFriendOnline(user));
        await Disconnect(registry, connection);
        _clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True(registry.IsFriendOnline(user));
        Assert.False(Registry().IsFriendOnline(user));

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.False(registry.IsFriendOnline(user));
    }

    [Fact]
    public async Task Reconexao_no_prazo_mantem_presenca_e_a_proxima_queda_tem_seu_proprio_prazo()
    {
        var registry = Registry();
        var user = Guid.NewGuid();
        await Disconnect(registry, Connect(registry, user));
        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(registry.IsFriendOnline(user));

        var connection = Connect(registry, user);
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(registry.IsFriendOnline(user));
        await Disconnect(registry, connection);
        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(registry.IsFriendOnline(user));
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(registry.IsFriendOnline(user));
    }

    [Fact]
    public async Task Queda_da_conexao_substituida_nao_remove_nem_renova_presenca()
    {
        var registry = Registry();
        var user = Guid.NewGuid();
        var old = Connect(registry, user);
        var current = Connect(registry, user);
        Assert.True(old.IsReplaced);
        registry.Unregister(old.UserId, old.ConnectionId);

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(registry.IsFriendOnline(user));
        await Disconnect(registry, current);

        _clock.Advance(TimeSpan.FromSeconds(59));
        await Disconnect(registry, old);
        registry.Unregister(current.UserId, current.ConnectionId);
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(registry.IsFriendOnline(user));
    }

    [Fact]
    public async Task Conexoes_simultaneas_da_mesma_conta_preservam_a_presenca()
    {
        var registry = Registry();
        var user = Guid.NewGuid();
        var connections = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => Connect(registry, user))));
        var current = Assert.Single(connections, connection => registry.IsCurrent(connection.UserId, connection.ConnectionId));

        await Task.WhenAll(connections.Where(connection => connection != current)
            .Select(connection => Task.Run(() => registry.Unregister(connection.UserId, connection.ConnectionId))));
        Assert.True(registry.IsFriendOnline(user));

        await Disconnect(registry, current);
        Assert.True(registry.IsFriendOnline(user));
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.False(registry.IsFriendOnline(user));
        await Task.WhenAll(connections.Select(connection => connection.Completion)).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Troca_de_conta_nao_transfere_a_presenca_para_a_nova_conta()
    {
        var registry = Registry();
        var oldUser = Guid.NewGuid();
        var newUser = Guid.NewGuid();
        var old = Connect(registry, oldUser);
        registry.Drop(old.UserId);
        await Disconnect(registry, old);

        Assert.False(registry.IsFriendOnline(newUser));
        var current = Connect(registry, newUser);
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.False(registry.IsFriendOnline(oldUser));
        Assert.True(registry.IsFriendOnline(newUser));
        await Disconnect(registry, current);
    }

    [Fact]
    public void Janela_limita_a_memoria_e_descarta_as_quedas_mais_antigas_primeiro()
    {
        var presence = new FriendPresence(_clock, capacity: 2);
        lock (presence.SyncRoot)
        {
            presence.RememberDisconnect("a");
            presence.RememberDisconnect("b");
            presence.RememberDisconnect("a");
            presence.RememberDisconnect("c");

            Assert.True(presence.ReadGrace("a"));
            Assert.Null(presence.ReadGrace("b"));
            Assert.True(presence.ReadGrace("c"));

            _clock.Advance(TimeSpan.FromSeconds(61));
            Assert.False(presence.ReadGrace("a"));
            Assert.False(presence.ReadGrace("b"));
            Assert.False(presence.ReadGrace("c"));
        }
    }

    private ConnectionRegistry Registry(string? socialEnabled = "true")
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Social:Enabled"] = socialEnabled })
            .Build();
        return new ConnectionRegistry(new NullHubContext(), _clock, NullLogger<ConnectionRegistry>.Instance, configuration);
    }

    private static ClientConnection Connect(ConnectionRegistry registry, Guid user) =>
        registry.Register(new ClientConnection(Guid.NewGuid().ToString("D"), user.ToString("D"),
            _ => Task.CompletedTask, () => { }, NullLogger.Instance));

    private static async Task Disconnect(ConnectionRegistry registry, ClientConnection connection)
    {
        registry.Unregister(connection.UserId, connection.ConnectionId);
        await connection.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class PresenceClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }
}
