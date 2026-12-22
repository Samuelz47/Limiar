using System.Net;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Tests.Hubs;

/// <summary>P-03 / P-08 (D-136): limites por usuário e por IP, com relógio parado. As peças e o hub com cliente real.</summary>
public sealed class HubLimitsTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static (KeyedRateLimiter Limiter, ManualTimeProvider Time) Create(int burst, int tokens, TimeSpan per, int maxKeys = 100)
    {
        var time = new ManualTimeProvider(Start);
        return (new KeyedRateLimiter(time, burst, tokens, per, maxKeys), time);
    }

    // ---- KeyedRateLimiter ----

    [Fact]
    public void Bucket_allows_the_burst_refuses_the_next_and_recovers_one_by_one()
    {
        var (l, time) = Create(burst: 3, tokens: 10, per: Second); // 1 a cada 100 ms
        for (var i = 0; i < 3; i++) Assert.True(l.TryAcquire("a").Allowed);
        var refused = l.TryAcquire("a");
        Assert.Equal((false, 100.0), (refused.Allowed, refused.RetryAfter.TotalMilliseconds));

        time.Advance(TimeSpan.FromMilliseconds(99));
        Assert.False(l.TryAcquire("a").Allowed);
        time.Advance(TimeSpan.FromMilliseconds(1)); // recusados não gastam: volta no instante anunciado
        Assert.True(l.TryAcquire("a").Allowed);
        Assert.False(l.TryAcquire("a").Allowed);

        time.Advance(TimeSpan.FromMinutes(1)); // parado, enche até o burst e não mais
        for (var i = 0; i < 3; i++) Assert.True(l.TryAcquire("a").Allowed);
        Assert.False(l.TryAcquire("a").Allowed);
    }

    [Fact]
    public void Bucket_is_per_key_and_logs_once_a_minute()
    {
        var (l, time) = Create(burst: 1, tokens: 1, per: TimeSpan.FromMinutes(5));
        Assert.True(l.TryAcquire("a").Allowed);
        Assert.True(l.TryAcquire("b").Allowed);
        Assert.True(l.TryAcquire("a").ShouldLog);
        Assert.False(l.TryAcquire("a").ShouldLog);
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.True(l.TryAcquire("a").ShouldLog);
    }

    /// <summary>Teto de memória: chave cheia é esquecida na varredura; com o teto tomado por chaves em uso, a nova é recusada e as vivas continuam contando.</summary>
    [Fact]
    public void Keys_are_capped_and_swept_without_resetting_a_live_one()
    {
        var (l, time) = Create(burst: 1, tokens: 1, per: TimeSpan.FromSeconds(5), maxKeys: 2);
        Assert.True(l.TryAcquire("a").Allowed);
        Assert.True(l.TryAcquire("b").Allowed);
        Assert.False(l.TryAcquire("c").Allowed);
        Assert.False(l.TryAcquire("a").Allowed); // "a" não foi expulsa para dar lugar a "c"
        Assert.Equal(2, l.Count);

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(l.TryAcquire("c").Allowed);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(l.TryAcquire("d").Allowed);
        Assert.Equal(1, l.Count);
    }

    [Fact]
    public void Clock_going_back_never_locks_a_key_for_longer_than_an_empty_bucket()
    {
        var (l, time) = Create(burst: 2, tokens: 1, per: Second);
        Assert.True(l.TryAcquire("a").Allowed);
        time.Advance(TimeSpan.FromHours(-1));
        Assert.False(l.TryAcquire("a").Allowed);
        time.Advance(Second);
        Assert.True(l.TryAcquire("a").Allowed);
    }

    /// <summary>Uma conexão no máximo do limite dela (10 em qualquer 1 s), por 5 minutos, nunca encosta no do usuário.</summary>
    [Fact]
    public void A_single_connection_at_its_own_limit_never_hits_the_user_limit()
    {
        var time = new ManualTimeProvider(Start);
        var options = new LimiarHubOptions();
        var connection = new ConnectionRateLimiter(time, options);
        var limits = new HubLimits(time, Options.Create(options));
        var accepted = 0;
        for (var ms = 0; ms < 300_000; ms += 7)
        {
            if (connection.TryAcquire() == RateLimitDecision.Allowed)
            {
                Assert.True(limits.Commands.TryAcquire("u").Allowed, $"em {ms} ms");
                accepted++;
            }
            time.Advance(TimeSpan.FromMilliseconds(7));
        }
        Assert.InRange(accepted, 2_900, 3_010);
    }

    /// <summary>
    /// Reconexão legítima (backoff do app, 03 §3.1: 0, 1, 2, 5, 10, 10… s), uma hora seguida sem conseguir ficar conectado, mais
    /// uma volta do segundo plano a cada 20 s: nenhuma recusa.
    /// </summary>
    [Fact]
    public void The_apps_backoff_never_hits_the_reconnect_limit()
    {
        var time = new ManualTimeProvider(Start);
        var limits = new HubLimits(time, Options.Create(new LimiarHubOptions()));
        int[] backoff = [0, 1, 2, 5, 10];
        for (var s = 0; s < 3600;)
        {
            for (var attempt = 0; attempt < 6; attempt++) // a cada ciclo o backoff zera, como depois de voltar ao app
            {
                var wait = backoff[Math.Min(attempt, 4)];
                time.Advance(TimeSpan.FromSeconds(wait));
                s += wait;
                Assert.True(limits.ConnectsPerUser.TryAcquire("u").Allowed, $"em {s} s");
            }
        }
    }

    [Theory]
    [InlineData("203.0.113.7", "v4:203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "v4:203.0.113.7")]
    [InlineData("2001:db8:1:2:3:4:5:6", "v6:20010db800010002")]
    [InlineData("2001:db8:1:2:ffff::1", "v6:20010db800010002")]
    [InlineData("2001:db8:1:3::1", "v6:20010db800010003")]
    public void Host_is_the_whole_IPv4_or_the_IPv6_64(string ip, string expected) =>
        Assert.Equal(expected, NetworkPrefix.HostOf(IPAddress.Parse(ip)));

    // ---- No hub: comandos ----

    private static Task<CommandAck<SyncClockResult>> Sync(HubConnection c) =>
        c.InvokeAsync<CommandAck<SyncClockResult>>("SyncClock", new SyncClockCommand(0));

    [Fact]
    public async Task P_03_user_command_limit_survives_reconnecting_and_recovers()
    {
        await using var host = await HubTestHost.StartAsync();
        for (var connection = 0; connection < 2; connection++) // 2 × 10 = o burst do usuário
        {
            var c = await host.ConnectAsync("u1");
            for (var i = 0; i < 10; i++) Assert.True((await Sync(c)).Ok);
        }
        var third = await host.ConnectAsync("u1"); // o limite da conexão está novo; o do usuário, não
        Assert.Equal(ErrorCodes.RateLimited, (await Sync(third)).Error?.Code);
        var other = await host.ConnectAsync("u2");
        Assert.True((await Sync(other)).Ok);

        host.Time.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < 10; i++) Assert.True((await Sync(third)).Ok);
    }

    [Fact]
    public async Task P_03_user_excesses_close_the_connection_like_HUB03()
    {
        await using var host = await HubTestHost.StartAsync(o => o.UserCommandBurst = 1);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var c = host.Build("u1", handlers: h => h.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; });
        await c.StartAsync();
        Assert.True((await Sync(c)).Ok);
        for (var i = 0; i < 2; i++) Assert.Equal(ErrorCodes.RateLimited, (await Sync(c)).Error?.Code);
        try { await Sync(c); } catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { }
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // ---- No hub: Rebuy (SEC-T8-04) ----

    private static Task<CommandAck> Rebuy(HubConnection c, Guid? id = null) =>
        c.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(id ?? Guid.NewGuid(), "tbl_A", 400));

    [Fact]
    public async Task P_08_rebuy_is_limited_per_second_and_per_minute_across_connections()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var c = await host.ConnectAsync("u1");

        Assert.True((await Rebuy(c)).Ok);
        var refusedId = Guid.NewGuid();
        Assert.Equal(ErrorCodes.RateLimited, (await Rebuy(c, refusedId)).Error?.Code);
        Assert.True((await c.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), "tbl_A"))).Ok); // só o Rebuy
        c = await host.ConnectAsync("u1");
        Assert.Equal(ErrorCodes.RateLimited, (await Rebuy(c)).Error?.Code); // reconectar não zera

        host.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await Rebuy(c, refusedId)).Ok); // a recusa não ficou no cache: o mesmo comando vale depois

        // Um por segundo: os 10 do minuto (+ os que voltam, 1 a cada 6 s) acabam.
        var ok = 2;
        for (var s = 0; s < 20; s++)
        {
            host.Time.Advance(TimeSpan.FromSeconds(1));
            if ((await Rebuy(c)).Ok) ok++;
        }
        Assert.InRange(ok, 12, 14);
        Assert.Equal(ErrorCodes.RateLimited, (await Rebuy(c)).Error?.Code);
        host.Time.Advance(TimeSpan.FromSeconds(6));
        Assert.True((await Rebuy(c)).Ok);
    }

    /// <summary>O app reenvia o mesmo <c>commandId</c> depois de reconectar: tem de receber o ack da 1ª vez, não a recusa.</summary>
    [Fact]
    public async Task P_08_resending_an_applied_rebuy_right_away_gets_its_ack_and_costs_nothing()
    {
        await using var host = await HubTestHost.StartAsync();
        host.Gateway.Seat("u1");
        var id = Guid.NewGuid();
        var first = await Rebuy(await host.ConnectAsync("u1"), id);
        var again = await Rebuy(await host.ConnectAsync("u1"), id);
        Assert.True(first.Ok);
        Assert.Equal(first, again);
        Assert.Single(host.Gateway.Submitted);
    }

    // ---- Conexões por minuto ----

    [Fact]
    public async Task P_03_connects_per_user_are_refused_with_429_before_the_hub_and_recover()
    {
        await using var host = await HubTestHost.StartAsync();
        for (var i = 0; i < 20; i++) await host.ConnectAsync("u1");
        var registered = host.Services.GetRequiredService<ConnectionRegistry>();

        for (var i = 0; i < 3; i++)
        {
            var refused = await Assert.ThrowsAnyAsync<Exception>(() => host.ConnectAsync("u1"));
            Assert.Contains("429", refused.ToString()); // falha de conexão, não uma conexão que abre e cai
        }
        Assert.True(registered.TryGet("u1", out var current) && !current.IsReplaced); // a conexão boa não foi substituída
        Assert.Single(host.Logs.Entries, e => e.EventId.Id == 4109);
        await host.ConnectAsync("u2"); // outro usuário não é afetado

        host.Time.Advance(TimeSpan.FromSeconds(3));
        await host.ConnectAsync("u1");
        await Assert.ThrowsAnyAsync<Exception>(() => host.ConnectAsync("u1"));
    }

    [Fact]
    public async Task P_03_connects_per_ip_are_shared_by_users_and_ignore_forwarded_headers()
    {
        await using var host = await HubTestHost.StartAsync(o => o.ConnectsPerMinutePerIp = 2);
        async Task<int> Open(string user, string ip)
        {
            // GET sem upgrade: passa pela porta e o SignalR recusa depois (≠ 429); basta para contar.
            var res = await host.Server.SendAsync(ctx =>
            {
                ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                ctx.Request.Headers["X-Forwarded-For"] = $"198.51.100.{user.Length}{user[^1]}";
                ctx.Request.Method = "GET";
                ctx.Request.Path = TableHub.Path;
                ctx.Request.QueryString = new Microsoft.AspNetCore.Http.QueryString($"?access_token={host.Token(user)}&pv=1");
            });
            return res.Response.StatusCode;
        }

        Assert.NotEqual(429, await Open("a1", "2001:db8:0:1::1"));
        Assert.NotEqual(429, await Open("a2", "2001:db8:0:1::2"));
        Assert.Equal(429, await Open("a3", "2001:db8:0:1:ffff::3")); // mesmo /64
        Assert.NotEqual(429, await Open("a4", "2001:db8:0:2::1"));
        host.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.NotEqual(429, await Open("a3", "2001:db8:0:1::3"));
    }

    [Fact]
    public async Task P_03_one_user_over_the_limit_does_not_spend_the_shared_ip()
    {
        await using var host = await HubTestHost.StartAsync(o => (o.ConnectsPerMinutePerUser, o.ConnectsPerMinutePerIp) = (2, 4));
        async Task<int> Negotiate(string user)
        {
            var res = await host.Server.SendAsync(ctx =>
            {
                ctx.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
                ctx.Request.Method = "POST";
                ctx.Request.Path = $"{TableHub.Path}/negotiate";
                ctx.Request.QueryString = new Microsoft.AspNetCore.Http.QueryString($"?negotiateVersion=1&access_token={host.Token(user)}");
            });
            return res.Response.StatusCode;
        }

        var statuses = new List<int>();
        foreach (var user in new[] { "x", "x", "x", "x", "x", "x", "y", "y", "z" }) statuses.Add(await Negotiate(user));
        Assert.Equal(new List<int> { 200, 200, 429, 429, 429, 429, 200, 200, 429 }, statuses);
    }

    [Fact]
    public async Task P_03_the_429_body_is_the_contract_error_with_retry_after()
    {
        await using var host = await HubTestHost.StartAsync(o => o.ConnectsPerMinutePerUser = 1);
        var client = host.Server.CreateClient();
        var url = $"{TableHub.Path}/negotiate?negotiateVersion=1&pv=1&access_token={host.Token("u1")}";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(url, null)).StatusCode);
        var res = await client.PostAsync(url, null);
        Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(60), res.Headers.RetryAfter!.Delta);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal(ErrorCodes.RateLimited, doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        // Sem token continua 401 e não gasta balde de ninguém.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"{TableHub.Path}/negotiate?negotiateVersion=1", null)).StatusCode);
    }
}

/// <summary>P-03 c: teto do <see cref="CommandIdempotencyCache"/> sem expulsar entrada viva.</summary>
public sealed class CommandIdempotencyCacheCapTests
{
    private static (CommandIdempotencyCache Cache, ManualTimeProvider Time) Create(int perUser, int total, int reserve = 0, int reservedTotal = 0)
    {
        var time = new ManualTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        return (new CommandIdempotencyCache(time, Options.Create(new LimiarHubOptions { IdempotencyMaxPerUser = perUser, IdempotencyMaxTotal = total,
            IdempotencyReservedPerUser = reserve, IdempotencyReservedTotal = reservedTotal })), time);
    }

    private sealed class Probe
    {
        public int Runs;
        public Task<CommandAck> Run() => Task.FromResult(new CommandAck(true, Guid.Empty, ++Runs));
    }

    [Fact]
    public async Task Full_for_the_user_refuses_new_commands_and_still_replays_the_stored_ones()
    {
        var (cache, time) = Create(perUser: 3, total: 100);
        var probe = new Probe();
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids) Assert.True((await cache.GetOrExecuteAsync("u1", id, probe.Run)).Ok);

        var extra = Guid.NewGuid();
        Assert.Equal(ErrorCodes.RateLimited, (await cache.GetOrExecuteAsync("u1", extra, probe.Run)).Error?.Code);
        for (var i = 0; i < 3; i++) Assert.Equal(i + 1, (await cache.GetOrExecuteAsync("u1", ids[i], probe.Run)).StateVersion); // sem reexecutar
        Assert.Equal((3, 3), (probe.Runs, cache.Count));
        Assert.True((await cache.GetOrExecuteAsync("u2", extra, probe.Run)).Ok);

        time.Advance(TimeSpan.FromMilliseconds(59_999)); // no último milissegundo da janela nada reabre
        Assert.Equal(ErrorCodes.RateLimited, (await cache.GetOrExecuteAsync("u1", extra, probe.Run)).Error?.Code);
        Assert.Equal(1, (await cache.GetOrExecuteAsync("u1", ids[0], probe.Run)).StateVersion);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True((await cache.GetOrExecuteAsync("u1", extra, probe.Run)).Ok); // a recusa não ficou guardada
    }

    /// <summary>Sem reserva (ou com a área reservada também cheia), o teto total vale para todos.</summary>
    [Fact]
    public async Task Full_in_total_refuses_everyone_new_until_the_window_passes()
    {
        var (cache, time) = Create(perUser: 3, total: 4);
        var probe = new Probe();
        var first = Guid.NewGuid();
        await cache.GetOrExecuteAsync("u0", first, probe.Run);
        for (var u = 1; u < 4; u++) await cache.GetOrExecuteAsync($"u{u}", Guid.NewGuid(), probe.Run);
        Assert.Equal(ErrorCodes.RateLimited, (await cache.GetOrExecuteAsync("novo", Guid.NewGuid(), probe.Run)).Error?.Code);
        Assert.Equal(1, (await cache.GetOrExecuteAsync("u0", first, probe.Run)).StateVersion);
        Assert.Equal(4, cache.Count);
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.True((await cache.GetOrExecuteAsync("novo", Guid.NewGuid(), probe.Run)).Ok);
        Assert.Equal(1, cache.Count);
    }

    /// <summary>Comando ainda executando depois dos 60 s (mesa travada) não é varrido, mesmo com o teto cheio.</summary>
    [Fact]
    public async Task A_running_command_is_never_dropped()
    {
        var (cache, time) = Create(perUser: 1, total: 1);
        var gate = new TaskCompletionSource<CommandAck>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = Guid.NewGuid();
        var runs = 0;
        Task<CommandAck> Slow() { runs++; return gate.Task; }
        var running = cache.GetOrExecuteAsync("u1", id, Slow);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(ErrorCodes.RateLimited, (await cache.GetOrExecuteAsync("u1", Guid.NewGuid(), Slow)).Error?.Code);
        Assert.Equal(ErrorCodes.RateLimited, (await cache.GetOrExecuteAsync("u2", Guid.NewGuid(), Slow)).Error?.Code);
        var repeated = cache.GetOrExecuteAsync("u1", id, Slow);
        gate.SetResult(new CommandAck(true, id, 7));
        Assert.Equal((7L, 7L, 1), ((await running).StateVersion, (await repeated).StateVersion, runs));
    }

    [Fact]
    public async Task Concurrent_new_commands_never_pass_the_cap()
    {
        var (cache, _) = Create(perUser: 50, total: 120);
        var runs = 0;
        Task<CommandAck> Run() { Interlocked.Increment(ref runs); return Task.FromResult(new CommandAck(true, Guid.Empty)); }
        await Parallel.ForEachAsync(Enumerable.Range(0, 2_000), async (i, _) => await cache.GetOrExecuteAsync($"u{i % 4}", Guid.NewGuid(), Run));
        Assert.Equal((120, 120), (runs, cache.Count));
    }

    // ---- SEC-R176-01 (P-377): reserva por usuário ----

    /// <summary>
    /// Números de produção: 200 contas, cada uma no máximo do próprio limite, enchem a área comum por 5 minutos. Quem joga a 1
    /// comando por segundo (bem mais que uma pessoa) nunca é recusado; as contas são, e o total fica no limite documentado.
    /// </summary>
    [Fact]
    public async Task Accounts_filling_the_cache_never_block_a_normal_player()
    {
        var time = new ManualTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1_796_320_800_000));
        var options = new LimiarHubOptions();
        var cache = new CommandIdempotencyCache(time, Options.Create(options));
        var probe = new Probe();
        int refusedAttackers = 0, peak = 0;
        for (var second = 0; second < 300; second++)
        {
            for (var i = 0; i < 200 * options.UserCommandsPerSecond; i++)
                if (!(await cache.GetOrExecuteAsync($"conta{i % 200}", Guid.NewGuid(), probe.Run)).Ok) refusedAttackers++;
            Assert.True((await cache.GetOrExecuteAsync("vítima", Guid.NewGuid(), probe.Run)).Ok, $"vítima recusada em {second} s");
            peak = Math.Max(peak, cache.Count);
            time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.True(refusedAttackers > 0);
        Assert.InRange(peak, options.IdempotencyMaxTotal, options.IdempotencyMaxTotal + options.IdempotencyReservedTotal);
    }

    [Fact]
    public async Task Common_area_full_refuses_who_used_the_reserve_and_keeps_the_stored_commands()
    {
        var (cache, time) = Create(perUser: 10, total: 6, reserve: 2, reservedTotal: 100);
        var probe = new Probe();
        var first = Guid.NewGuid();
        await cache.GetOrExecuteAsync("guloso", first, probe.Run);
        for (var i = 0; i < 5; i++) Assert.True((await cache.GetOrExecuteAsync("guloso", Guid.NewGuid(), probe.Run)).Ok);

        Assert.Equal(ErrorCodes.RateLimited, (await cache.GetOrExecuteAsync("guloso", Guid.NewGuid(), probe.Run)).Error?.Code);
        for (var i = 0; i < 2; i++) Assert.True((await cache.GetOrExecuteAsync("outro", Guid.NewGuid(), probe.Run)).Ok);
        Assert.Equal(ErrorCodes.RateLimited, (await cache.GetOrExecuteAsync("outro", Guid.NewGuid(), probe.Run)).Error?.Code);
        Assert.Equal(1, (await cache.GetOrExecuteAsync("guloso", first, probe.Run)).StateVersion); // nada foi expulso nem reexecutado
        Assert.Equal((8, 8), (probe.Runs, cache.Count));
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.True((await cache.GetOrExecuteAsync("guloso", Guid.NewGuid(), probe.Run)).Ok);
    }

    /// <summary>Muitas contas entrando aos poucos, e em paralelo: o total para no limite, exato.</summary>
    [Fact]
    public async Task Total_never_passes_common_plus_reserved_however_many_users_come()
    {
        var (cache, _) = Create(perUser: 30, total: 100, reserve: 5, reservedTotal: 50);
        var runs = 0;
        Task<CommandAck> Run() { Interlocked.Increment(ref runs); return Task.FromResult(new CommandAck(true, Guid.Empty)); }
        for (var u = 0; u < 60; u++)
            await Parallel.ForEachAsync(Enumerable.Range(0, 40), async (_, _) => await cache.GetOrExecuteAsync($"u{u}", Guid.NewGuid(), Run));
        Assert.Equal((150, 150), (runs, cache.Count));
    }
}
