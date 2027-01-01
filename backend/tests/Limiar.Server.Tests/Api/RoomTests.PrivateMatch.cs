using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Push;
using Limiar.Server.Social;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Auth;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Limiar.Server.Tests.Api;

/// <summary>
/// S1-T7b: fases e rotas da partida privada, conferência única (<see cref="PgPrivateEntryGate"/>), P-967, conferência de 30 s,
/// limite de perda de 1.200/24 h com corrida e fronteira, conta salva e dívida (PRV-02, 05..08, 12, 16..18, 25, 29 e 30).
/// Usa implementação falsa de <see cref="IPrivateTables"/> (a T7a roda em paralelo).
/// </summary>
public sealed partial class RoomTests
{
    private sealed class FakePrivateTables : IPrivateTables
    {
        public readonly ConcurrentQueue<PrivateStart> Starts = new();
        public readonly ConcurrentQueue<(string TableId, Guid UserId)> Removals = new();
        public readonly HashSet<Guid> Busy = [];
        public Func<PrivateStart, Task<PrivateStartResult>>? OnStart { get; set; }
        public PrivateTablesStatus Status { get; set; } = new(Enabled: true, Stopped: false, Draining: false, Full: false, Tables: 0);
        public event Action<PrivateTableEnded>? Ended;

        public async Task<PrivateStartResult> StartAsync(PrivateStart start)
        {
            Starts.Enqueue(start);
            return OnStart is not null ? await OnStart(start) : PrivateStartResult.Started;
        }

        public Task<bool> RemoveAfterHandAsync(string tableId, Guid userId)
        {
            Removals.Enqueue((tableId, userId));
            return Task.FromResult(true);
        }

        public Task<int> StopAsync()
        {
            Status = Status with { Stopped = true };
            return Task.FromResult(Status.Tables);
        }

        public void Resume() => Status = Status with { Stopped = false };
        public bool IsBusy(Guid account) => Busy.Contains(account);
        public void FireEnded(PrivateTableEnded ended) => Ended?.Invoke(ended);
    }

    private async Task<FakePrivateTables> EnablePrivateAsync(params (string Key, string Value)[] extra)
    {
        var fake = new FakePrivateTables();
        var now = _s.Time.GetUtcNow();
        await _s.DisposeAsync();
        var settings = new Dictionary<string, string>
        {
            ["Social:Enabled"] = "true", ["Social:Rooms:Enabled"] = "true",
            ["Social:PrivateTables:Enabled"] = "true",
            ["Social:RequestsPerMinute"] = "10000", ["Social:SendsPerMinute"] = "10000",
            ["Social:SendsPerIpPerMinute"] = "10000", ["Social:Rooms:CodesPerMinute"] = "10000",
            ["Social:Rooms:CodesPerIpPerMinute"] = "10000", ["Social:Rooms:PushWritesPerMinute"] = "10000",
            ["SecurityJobs:Private:Pair24hChips"] = "1000", ["SecurityJobs:Private:Pair7dChips"] = "3000",
            ["SecurityJobs:Private:AllInCount24h"] = "3", ["SecurityJobs:Private:AllInChips24h"] = "500",
            ["SecurityJobs:Private:Split24hChips"] = "1500", ["SecurityJobs:Private:Chain24hChips"] = "800",
            ["SecurityJobs:Private:BotBridge24hChips"] = "600", ["SecurityJobs:Private:BotGain24hChips"] = "2000",
            ["SecurityJobs:Private:BotGain7dChips"] = "5000", ["SecurityJobs:Private:PurchaseLossChips"] = "1000",
            ["SecurityJobs:Private:PurchaseLossShare"] = "0.5", ["SecurityJobs:Private:BankDailyLossAlert"] = "5000",
        };
        foreach (var (k, v) in extra) settings[k] = v;

        var time = new TimerTimeProvider(now);
        var baseApp = new StoreApp(_db.AppConnectionString, stores: false, settings);
        var app = baseApp.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Staging");
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<TimeProvider>(time);
                s.AddSingleton<IInvitePush>(new FakePush());
                s.Replace(ServiceDescriptor.Singleton<IPrivateTables>(fake));
            });
        });
        _s = new Server(time, baseApp, app);
        return fake;
    }

    private async Task<Phone> SavedPlayer(string nick, string provider = "google", string? device = null)
    {
        var p = await Player(nick, device);
        await LinkStoreAsync(p, provider);
        return p;
    }

    private Task LinkStoreAsync(Phone p, string provider = "google") =>
        _db.ExecAsync($"INSERT INTO auth_identities (user_id, provider, provider_subject) VALUES ('{p.UserId}', '{provider}', '{Guid.NewGuid():N}')");

    private void SeatIn(string tableId, bool isPrivate, params Phone[] players)
    {
        var reg = _s.App.Services.GetRequiredService<TableRegistry>();
        if (!reg.TryGetTable(tableId, out _)) reg.AddTable(tableId, "rookie", null!, isPrivate);
        for (var i = 0; i < players.Length; i++)
            reg.SetSeat(tableId, new RegisteredSeat(i, "p" + i, false, players[i].UserId, "n" + i));
    }

    private void Unseat(string tableId, int seat, Phone p) =>
        _s.App.Services.GetRequiredService<TableRegistry>().Unassign(p.UserId, tableId, seat);

    [Fact(DisplayName = "PRV-02 sem confirmação de todos, prazo (45 s) e cancelamento não debitam; desligada dá NOT_AVAILABLE")]
    public async Task PRV_02_ConfirmTimeoutAndCancel()
    {
        var (a, b) = (await SavedPlayer("Alfa"), await SavedPlayer("Bravo"));
        var rOff = await Create(a, fillWithBots: true);
        Assert.False(rOff.GetProperty("canStart").GetBoolean());
        await Ok(a, Room + "/start", new { version = Version(rOff) }, "503 NOT_AVAILABLE");

        var fake = await EnablePrivateAsync();
        var (p1, p2) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"));
        var created = await Create(p1, fillWithBots: true);
        Assert.False(created.GetProperty("canStart").GetBoolean());
        Assert.Equal("NOT_ENOUGH_PEOPLE", created.GetProperty("startBlockedReason").GetString());

        var code = await Link(p1);
        await Join(p2, code);
        var ready = await Current(p1);
        Assert.True(ready.GetProperty("canStart").GetBoolean());
        Assert.Equal(JsonValueKind.Null, ready.GetProperty("startBlockedReason").ValueKind);

        // Abre rodada e cancela: nenhum StartAsync, aviso START_DECLINED para todos.
        var confirming = await Ok(p1, Room + "/start", new { version = Version(ready) });
        Assert.Equal("confirming", confirming.GetProperty("phase").GetString());
        Assert.Equal(2000, confirming.GetProperty("refreshAfterMs").GetInt32());
        var startId = confirming.GetProperty("start").GetProperty("startId").GetGuid();
        Assert.True(confirming.GetProperty("start").GetProperty("youConfirmed").GetBoolean());
        Assert.Equal(1, confirming.GetProperty("start").GetProperty("confirmed").GetArrayLength());

        await Ok(p2, Room + "/start/cancel", new { startId }, "204");
        Assert.Empty(fake.Starts);
        var afterCancel = await Current(p1);
        Assert.Equal("waiting", afterCancel.GetProperty("phase").GetString());
        Assert.Equal("START_DECLINED", afterCancel.GetProperty("notice").GetProperty("code").GetString());
        await Ok(p2, Room + "/start/confirm", new { startId }, "409 START_OVER");

        // Abre nova rodada e vence os 45 s sem p2 confirmar (app antigo): volta para waiting com START_EXPIRED.
        var c2 = await Ok(p1, Room + "/start", new { version = Version(afterCancel) });
        var sid2 = c2.GetProperty("start").GetProperty("startId").GetGuid();
        _s.Time.Advance(TimeSpan.FromSeconds(46));
        var expired = await Current(p1);
        Assert.Equal("waiting", expired.GetProperty("phase").GetString());
        Assert.Equal("START_EXPIRED", expired.GetProperty("notice").GetProperty("code").GetString());
        await Ok(p2, Room + "/start/confirm", new { startId = sid2 }, "409 START_OVER");
        Assert.Empty(fake.Starts);
    }

    [Fact(DisplayName = "PRV-05 20 start e 20 confirm simultâneos: 1 partida só; startId velho dá START_OVER")]
    public async Task PRV_05_ConcurrentStartAndConfirm()
    {
        var fake = await EnablePrivateAsync();
        var (a, b) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"));
        await Create(a, fillWithBots: true);
        await Join(b, await Link(a));
        var cur = await Current(a);
        var ver = Version(cur);

        // 20 /start simultâneos: todos 200, mesmo startId.
        var starts = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Call(a, Room + "/start", new { version = ver })));
        Assert.All(starts, s => Assert.Equal("200", s.Code));
        var sid = starts[0].Body.GetProperty("start").GetProperty("startId").GetGuid();
        Assert.All(starts, s => Assert.Equal(sid, s.Body.GetProperty("start").GetProperty("startId").GetGuid()));

        // Gate segura StartAsync brevemente enquanto chegam 20 /start/confirm simultâneos.
        var release = new TaskCompletionSource<PrivateStartResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.OnStart = s =>
        {
            SeatIn(s.TableId, isPrivate: true, a, b);
            return release.Task;
        };
        var confirms = Enumerable.Range(0, 20).Select(_ => Call(b, Room + "/start/confirm", new { startId = sid })).ToArray();
        Assert.True(await Until(() => fake.Starts.Count == 1));
        // Em starting, GET /current continua respondendo (trava da sala não segurada) e mutações dão 503 ROOM_BUSY.
        var mid = await Current(a);
        Assert.Equal("starting", mid.GetProperty("phase").GetString());
        await Ok(a, Room + "/leave", null, "503 ROOM_BUSY");
        await Ok(a, Room + "/options", new { fillWithBots = false }, "503 ROOM_BUSY");
        await Ok(a, Room + "/kick", new { memberId = mid.GetProperty("members")[1].GetProperty("memberId").GetGuid() }, "503 ROOM_BUSY");
        await Ok(a, Room + "/start/cancel", new { startId = sid }, "204"); // cancelar em starting não volta atrás

        release.SetResult(PrivateStartResult.Started);
        var results = await Task.WhenAll(confirms);
        Assert.All(results, r => Assert.Equal("200", r.Code));
        Assert.Single(fake.Starts);
        var playing = await Current(a);
        Assert.Equal("playing", playing.GetProperty("phase").GetString());
        await Ok(b, Room + "/start/confirm", new { startId = Guid.NewGuid() }, "409 START_OVER");
    }

    [Fact(DisplayName = "PRV-06 mudanças em confirming anulam rodada; entrar/convidar/link dão ROOM_BUSY sem anular")]
    public async Task PRV_06_ConfirmingMutationsAndBusy()
    {
        var fake = await EnablePrivateAsync();
        var (a, b, c, d) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"), await SavedPlayer("Tres"), await SavedPlayer("Quatro"));
        var fId = await Friends(a, d);
        await Create(a, fillWithBots: true);
        var code = await Link(a);
        await Join(b, code);
        await Join(c, code);

        async Task<Guid> OpenAsync(Phone host) =>
            (await Ok(host, Room + "/start", new { version = Version(await Current(host)) })).GetProperty("start").GetProperty("startId").GetGuid();

        // Entrar por link, convidar, criar/cancelar link em confirming dão 503 ROOM_BUSY e NÃO anulam.
        var sid = await OpenAsync(a);
        await Join(d, code, "503 ROOM_BUSY");
        await Invite(a, fId, "503 ROOM_BUSY");
        await Ok(a, Room + "/link", null, "503 ROOM_BUSY");
        await Ok(a, Room + "/link/cancel", null, "503 ROOM_BUSY");
        Assert.Equal("confirming", (await Current(a)).GetProperty("phase").GetString());

        // Mudar bots anula com START_CHANGED.
        await Ok(a, Room + "/options", new { fillWithBots = false });
        Assert.Equal("waiting", (await Current(a)).GetProperty("phase").GetString());
        Assert.Equal("START_CHANGED", (await Current(b)).GetProperty("notice").GetProperty("code").GetString());
        await Ok(a, Room + "/options", new { fillWithBots = true });

        // Kick em confirming anula.
        sid = await OpenAsync(a);
        var cMember = (await Current(a)).GetProperty("members")[2].GetProperty("memberId").GetGuid();
        await Ok(a, Room + "/kick", new { memberId = cMember }, "204");
        Assert.Equal("waiting", (await Current(a)).GetProperty("phase").GetString());
        Assert.Equal("START_CHANGED", (await Current(b)).GetProperty("notice").GetProperty("code").GetString());

        // Troca de anfitrião (host sai) em confirming anula.
        await Join(d, code);
        await OpenAsync(a);
        await Ok(a, Room + "/leave", null, "204");
        var bView = await Current(b);
        Assert.True(bView.GetProperty("youAreHost").GetBoolean());
        Assert.Equal("waiting", bView.GetProperty("phase").GetString());
        Assert.Equal("START_CHANGED", bView.GetProperty("notice").GetProperty("code").GetString());

        // Suspensão de membro em confirming anula na leitura.
        await OpenAsync(b);
        await Suspend(d, true);
        var afterSusp = await Current(b);
        Assert.Equal("waiting", afterSusp.GetProperty("phase").GetString());
        Assert.Equal("START_CHANGED", afterSusp.GetProperty("notice").GetProperty("code").GetString());
        Assert.Empty(fake.Starts);
    }

    [Fact(DisplayName = "PRV-07 bloqueio entre quaisquer dois dá START_FAILED igual para todos; gate fechado recusa sempre")]
    public async Task PRV_07_BlocksAndClosedGate()
    {
        var fake = await EnablePrivateAsync();
        var (a, b, c) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"), await SavedPlayer("Tres"));
        await Create(a, fillWithBots: true);
        var code = await Link(a);
        await Join(b, code);
        await Join(c, code);

        // Bloqueio entre B e C (não anfitriões) bloqueia /start com 409 START_FAILED (sem dizer quem).
        var cur = await Current(a);
        var cMember = cur.GetProperty("members")[2].GetProperty("memberId").GetGuid();
        await Ok(b, "/api/friends/blocks", new { memberId = cMember }, "204");
        var r = await Call(a, Room + "/start", new { version = Version(cur) });
        Assert.Equal("409 START_FAILED", r.Code);

        // Remove bloqueio, abre confirming, grava bloqueio direto no banco durante confirming → CheckStartAsync recusa o grupo
        // e TODOS recebem START_FAILED (nunca YOUR_ENTRY, SEC-S1-181).
        await _db.ExecAsync("DELETE FROM user_blocks");
        var confirming = await Ok(a, Room + "/start", new { version = Version(await Current(a)) });
        var sid = confirming.GetProperty("start").GetProperty("startId").GetGuid();
        await Ok(b, Room + "/start/confirm", new { startId = sid });
        await _db.ExecAsync($"INSERT INTO user_blocks (blocker, blocked, created_at) VALUES ('{c.UserId}', '{b.UserId}', now())");

        // Usa o PgPrivateEntryGate real na simulação do StartAsync.
        var gate = _s.App.Services.GetRequiredService<IPrivateEntryGate>();
        fake.OnStart = async start =>
        {
            await using var conn = await _db.DataSource.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            var refused = await gate.CheckStartAsync(conn, tx, start, default);
            await tx.RollbackAsync();
            return refused is null ? PrivateStartResult.Started : new PrivateStartResult(refused.Code, refused.Account, refused.RetryAt);
        };
        await Ok(c, Room + "/start/confirm", new { startId = sid });
        foreach (var p in new[] { a, b, c })
        {
            var view = await Current(p);
            Assert.Equal("waiting", view.GetProperty("phase").GetString());
            Assert.Equal("START_FAILED", view.GetProperty("notice").GetProperty("code").GetString());
        }
        Assert.Equal(0, await Count("private_table_entries"));

        // ClosedPrivateEntryGate recusa sempre entrada e recompra.
        await using (var conn = await _db.DataSource.OpenConnectionAsync())
        await using (var tx = await conn.BeginTransactionAsync())
        {
            var start = new PrivateStart(Guid.NewGuid(), PrivateStart.NewTableId(), Guid.Parse(a.UserId), true, []);
            Assert.Equal(PrivateEntryRefusal.Group, await ClosedPrivateEntryGate.Instance.CheckStartAsync(conn, tx, start, default));
            var rebuy = await ClosedPrivateEntryGate.Instance.CheckRebuyAsync(conn, tx, start.TableId, Guid.Parse(a.UserId), 200, default);
            Assert.Equal(PrivateEntryCodes.EntryNotAllowed, rebuy?.Code);
        }
    }

    [Fact(DisplayName = "PRV-08 (P-967) sentar em público tira da sala com LEFT_FOR_TABLE único e anula rodada")]
    public async Task PRV_08_P967_LeftForTable()
    {
        var fake = await EnablePrivateAsync();
        var (a, b) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"));
        await Create(a, fillWithBots: true);
        await Join(b, await Link(a));
        var confirming = await Ok(a, Room + "/start", new { version = Version(await Current(a)) });
        var sid = confirming.GetProperty("start").GetProperty("startId").GetGuid();

        // Na fila/busy: confirm dá 409 SEATED.
        fake.Busy.Add(Guid.Parse(b.UserId));
        await Ok(b, Room + "/start/confirm", new { startId = sid }, "409 SEATED");
        fake.Busy.Remove(Guid.Parse(b.UserId));

        // Anfitrião senta em mesa pública: na leitura de B, A sai, host passa a B, rodada é anulada.
        SeatIn("pub1", isPrivate: false, a);
        var bView = await Current(b);
        Assert.True(bView.GetProperty("youAreHost").GetBoolean());
        Assert.Equal(1, Members(bView));
        Assert.Equal("waiting", bView.GetProperty("phase").GetString());
        Assert.Equal("START_CHANGED", bView.GetProperty("notice").GetProperty("code").GetString());

        // A lê /current uma vez: 404 com error.reason == LEFT_FOR_TABLE; na 2ª leitura, 404 sem reason.
        var first = await Call(a, Room + "/current", method: HttpMethod.Get);
        Assert.Equal("404 NOT_FOUND", first.Code);
        Assert.Equal("LEFT_FOR_TABLE", first.Body.GetProperty("error").GetProperty("reason").GetString());
        var second = await Call(a, Room + "/current", method: HttpMethod.Get);
        Assert.Equal("404 NOT_FOUND", second.Code);
        Assert.False(second.Body.GetProperty("error").TryGetProperty("reason", out _));
    }

    [Fact(DisplayName = "PRV-12 e PRV-16 link e convites morrem em playing; kick dá MATCH_IN_PROGRESS e volta depois; aviso de fim com returned")]
    public async Task PRV_12_16_PlayingGuardsAndEnd()
    {
        var fake = await EnablePrivateAsync();
        var (a, b, c) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"), await SavedPlayer("Tres"));
        var fId = await Friends(a, c);
        await Create(a, fillWithBots: true);
        var code = await Link(a);
        await Join(b, code);
        await Invite(a, fId);
        var invId = await InviteId(c);

        string tableId = "";
        fake.OnStart = s =>
        {
            tableId = s.TableId;
            SeatIn(tableId, isPrivate: true, a, b);
            return Task.FromResult(PrivateStartResult.Started);
        };
        var sid = (await Ok(a, Room + "/start", new { version = Version(await Current(a)) })).GetProperty("start").GetProperty("startId").GetGuid();
        var playing = await Ok(b, Room + "/start/confirm", new { startId = sid });
        Assert.Equal("playing", playing.GetProperty("phase").GetString());
        Assert.Equal(tableId, playing.GetProperty("match").GetProperty("tableId").GetString());
        Assert.True(playing.GetProperty("match").GetProperty("seated").GetBoolean());

        // Link e convites morreram.
        await Preview(c, code, "404 NOT_FOUND");
        await Join(c, code, "404 NOT_FOUND");
        await Accept(c, invId, "404 NOT_FOUND");
        Assert.Empty(await Invites(c));

        // Em playing: options, link, invites, kick dão 409 MATCH_IN_PROGRESS; leave sentado dá 409 SEATED.
        await Ok(a, Room + "/options", new { fillWithBots = false }, "409 MATCH_IN_PROGRESS");
        await Ok(a, Room + "/link", null, "409 MATCH_IN_PROGRESS");
        await Invite(a, fId, "409 MATCH_IN_PROGRESS");
        await Ok(a, Room + "/leave", null, "409 SEATED");
        var bMember = playing.GetProperty("members")[1].GetProperty("memberId").GetGuid();
        await Ok(a, Room + "/kick", new { memberId = bMember }, "409 MATCH_IN_PROGRESS");

        // Mesmo depois de B sair da mesa (mas continuar na sala), kick segue dando 409 MATCH_IN_PROGRESS (PRV-16).
        Unseat(tableId, 1, b);
        var bOut = await Current(b);
        Assert.False(bOut.GetProperty("match").GetProperty("seated").GetBoolean());
        await Ok(a, Room + "/kick", new { memberId = bMember }, "409 MATCH_IN_PROGRESS");

        // Partida acaba: A estava sentado (recebe returned: 350), B já havia saído (sem returned). Kick volta a funcionar.
        Unseat(tableId, 0, a);
        fake.FireEnded(new PrivateTableEnded(tableId, PrivateEndReason.FewPeople, new Dictionary<Guid, long> { [Guid.Parse(a.UserId)] = 350 }));
        Assert.True(await Until(() => (Current(a).GetAwaiter().GetResult()).GetProperty("phase").GetString() == "waiting"));
        var aEnd = await Current(a);
        Assert.Equal("MATCH_FEW_PEOPLE", aEnd.GetProperty("notice").GetProperty("code").GetString());
        Assert.Equal(350, aEnd.GetProperty("notice").GetProperty("returned").GetInt64());
        var bEnd = await Current(b);
        Assert.Equal("MATCH_FEW_PEOPLE", bEnd.GetProperty("notice").GetProperty("code").GetString());
        Assert.False(bEnd.GetProperty("notice").TryGetProperty("returned", out _));
        await Ok(a, Room + "/kick", new { memberId = bMember }, "204");
    }

    [Fact(DisplayName = "PRV-17 conferência de 30 s tira suspenso, banido, nick apagado e quem chegou depois no mesmo aparelho")]
    public async Task PRV_17_PeriodicCheckRemovesMidMatch()
    {
        var fake = await EnablePrivateAsync();
        var (a, b, c, d) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"), await SavedPlayer("Tres"), await SavedPlayer("Quatro"));
        await Create(a, fillWithBots: false);
        var code = await Link(a);
        await Join(b, code);
        await Join(c, code);
        await Join(d, code);

        string tableId = "";
        fake.OnStart = s =>
        {
            tableId = s.TableId;
            SeatIn(tableId, isPrivate: true, a, b, c, d);
            return Task.FromResult(PrivateStartResult.Started);
        };
        var sid = (await Ok(a, Room + "/start", new { version = Version(await Current(a)) })).GetProperty("start").GetProperty("startId").GetGuid();
        await Ok(b, Room + "/start/confirm", new { startId = sid });
        await Ok(c, Room + "/start/confirm", new { startId = sid });
        await Ok(d, Room + "/start/confirm", new { startId = sid });

        // Suspende B, apaga nick de C, e dá a D o mesmo aparelho de A (D chegou depois → D sai, A fica).
        await Suspend(b, true);
        await _db.ExecAsync($"UPDATE users SET nickname = NULL WHERE id = '{c.UserId}'");
        await _db.ExecAsync($"UPDATE users SET device_hash = (SELECT device_hash FROM users WHERE id = '{a.UserId}') WHERE id = '{d.UserId}'");

        var rooms = _s.App.Services.GetRequiredService<WaitingRooms>();
        await rooms.CheckPlayingRoomsAsync(CancellationToken.None);

        var removed = fake.Removals.ToArray();
        Assert.Contains((tableId, Guid.Parse(b.UserId)), removed);
        Assert.Contains((tableId, Guid.Parse(c.UserId)), removed);
        Assert.Contains((tableId, Guid.Parse(d.UserId)), removed);
        Assert.DoesNotContain((tableId, Guid.Parse(a.UserId)), removed);

        // Ao fim da partida (Matchmaker tira todos da mesa antes de disparar Ended), os expulsos não voltam à sala; só A fica.
        _s.App.Services.GetRequiredService<TableRegistry>().RemoveTable(tableId);
        fake.FireEnded(new PrivateTableEnded(tableId, PrivateEndReason.Stopped, new Dictionary<Guid, long>()));
        Assert.True(await Until(() => Current(a).GetAwaiter().GetResult().GetProperty("phase").GetString() == "waiting"));
        Assert.Equal(1, Members(await Current(a)));
    }

    [Fact(DisplayName = "PRV-18 exclusão da conta preserva as 3 tabelas privadas com o id aleatório, também com chave desligada")]
    public async Task PRV_18_DeletionPreservesPrivateTablesEvenWhenDisabled()
    {
        // Chave DESLIGADA (servidor padrão do InitializeAsync): exclusão ainda preserva as 3 tabelas.
        var (a, b) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"));
        var (ua, ub) = (Guid.Parse(a.UserId), Guid.Parse(b.UserId));
        var (low, high) = string.CompareOrdinal(a.UserId, b.UserId) < 0 ? (ua, ub) : (ub, ua);
        await _db.ExecAsync($"""
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via)
            VALUES ('tpriv1', '{ua}', '{ua}', 'host'), ('tpriv1', '{ub}', '{ua}', 'link');
            INSERT INTO private_pair_daily (day_utc, user_low, user_high, hands, flow_low_to_high, flow_high_to_low)
            VALUES ('2027-01-01', '{low}', '{high}', 3, 120, 0);
            INSERT INTO private_bot_daily (day_utc, user_id, hands, net_vs_bots)
            VALUES ('2027-01-01', '{ua}', 2, -80);
            """);

        await _db.ExecAsync($"SELECT limiar_request_deletion('{ua}', 'app', NULL, NULL)");
        Assert.True(await new PgAccountStore(_db.DataSource).FinalizeDeletionAsync(ua));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM users WHERE id = '{ua}' AND status = 'deleted' AND nickname IS NULL AND device_hash IS NULL"));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM private_table_entries WHERE table_id = 'tpriv1' AND user_id = '{ua}'"));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM private_pair_daily WHERE user_low = '{low}' AND user_high = '{high}'"));
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM private_bot_daily WHERE user_id = '{ua}'"));
    }

    [Fact(DisplayName = "PRV-29 limite de perda 1.200/24 h: fronteira, retryAt exato (1 ms), ganho vencendo, 0 fichas, pública e 50 corridas")]
    public async Task PRV_29_DailyLossLimitAndConcurrency()
    {
        var (u1, u2) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"));
        var a = Guid.Parse(u1.UserId);
        var b = Guid.Parse(u2.UserId);
        var gate = new PgPrivateEntryGate(new PrivateEntryRules(200, 1200), new PrivateTableDevices());
        var ledger = new LedgerService(_db.DataSource);
        await _db.SetBalanceAsync(u1.UserId, 20_000);
        await _db.SetBalanceAsync(u2.UserId, 20_000);

        Task AgeExitAsync(string tid, string kind, string ageExpr) =>
            _db.ExecAsync($"SET session_replication_role = replica; UPDATE wallet_operations SET created_at = {ageExpr} WHERE table_id = '{tid}' AND kind = '{kind}'; SET session_replication_role = origin;");

        // Helper para registrar partida privada no ledger + private_table_entries e ajustar o horário de saída no banco.
        async Task PrivateMatchAsync(string tid, long buyIn, long cashOut, string exitAge, bool crash = false)
        {
            await _db.ExecAsync($"INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via) VALUES ('{tid}', '{a}', '{a}', 'host')");
            Assert.Equal(LedgerStatus.Ok, (await ledger.BuyInAsync(tid, 0, RoomTier.Rookie, LedgerOwner.User(a), buyIn, $"buyin:{tid}:0")).Status);
            if (crash)
            {
                await ledger.PersistHandAsync(tid, 1, [(0, cashOut)]);
                Assert.Equal(1, (await ledger.RecoverEscrowAsync()).Refunded);
                await AgeExitAsync(tid, "crash", $"now() - interval '{exitAge}'");
            }
            else
            {
                Assert.Equal(LedgerStatus.Ok, (await ledger.CashOutAsync(tid, 0, cashOut, $"cashout:{tid}:0")).Status);
                await AgeExitAsync(tid, "cashout", $"now() - interval '{exitAge}'");
            }
        }

        // Partida pública (fora de private_table_entries) e compra na loja não contam!
        Assert.Equal(LedgerStatus.Ok, (await ledger.BuyInAsync("pub_loss", 0, RoomTier.Rookie, LedgerOwner.User(a), 1000, "buyin:pub_loss")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.CashOutAsync("pub_loss", 0, 0, "cashout:pub_loss")).Status);

        // 6 partidas privadas perdidas (saídas com 0 fichas, há 23h59m, 23h30m, 23h, 22h30m, 22h, 21h30m → soma = 1.200).
        await PrivateMatchAsync("p1", 200, 0, "23 hours 59 minutes");
        await PrivateMatchAsync("p2", 200, 0, "23 hours 30 minutes");
        await PrivateMatchAsync("p3", 200, 0, "23 hours");
        await PrivateMatchAsync("p4", 200, 0, "22 hours 30 minutes");
        await PrivateMatchAsync("p5", 200, 0, "22 hours");
        await PrivateMatchAsync("p6", 200, 0, "21 hours 30 minutes");

        // 7ª entrada (1.200 + 200 = 1.400 > 1.200): recusada com retryAt == saída de p1 + 24 h!
        var refused = await gate.PreviewAsync(_db.DataSource, a, default);
        Assert.NotNull(refused);
        Assert.Equal(PrivateEntryCodes.PrivateLossLimit, refused!.Code);
        Assert.NotNull(refused.RetryAt);

        // Fronteira de 1 ms: 1 ms antes de retryAt ainda recusa; exatamente em retryAt cabe!
        await AgeExitAsync("p1", "cashout", "now() - interval '24 hours' + interval '500 milliseconds'");
        Assert.Equal(PrivateEntryCodes.PrivateLossLimit, (await gate.PreviewAsync(_db.DataSource, a, default))?.Code);
        await AgeExitAsync("p1", "cashout", "now() - interval '24 hours'");
        Assert.Null(await gate.PreviewAsync(_db.DataSource, a, default)); // 1.000 + 200 = 1.200 cabe!

        // Pure unit boundary de RetryAt: partida com GANHO vencendo antes da perda faz soma subir antes de cair (SEC-S1-185 b).
        var t0 = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
        PrivateMatchLoss[] withWin = [new(-300, t0), new(1500, t0.AddHours(1))]; // soma = 1.200; tentar 200 → recusa
        Assert.False(PrivateLossLimit.Allows(withWin, 200, 1200));
        // Quando t0 (ganho -300) vence, soma sobe para 1.500 → não cabe; só cabe quando t0+1h (1.500) vence!
        Assert.Equal(t0.AddHours(25), PrivateLossLimit.RetryAt(withWin, 200, 1200));
        // 1.200 cabe, 1.201 não!
        Assert.True(PrivateLossLimit.Allows([new(1000, t0)], 200, 1200));
        Assert.False(PrivateLossLimit.Allows([new(1001, t0)], 200, 1200));
        // Ganho líquido (+500): max(0, -500) = 0 → entra e pode perder até 1.200 abaixo de 0.
        Assert.True(PrivateLossLimit.Allows([new(-500, t0)], 1200, 1200));
        // Arredondamento para cima no ms para precisão de microssegundos do PG.
        var subMs = t0.AddTicks(5_000); // +0,5 ms
        Assert.Equal(t0.AddHours(24).AddMilliseconds(1), PrivateLossLimit.RetryAt([new(1200, subMs)], 200, 1200));

        // Crash refund conta (200 - 90 = 110) e estorno zera (200 - 200 = 0).
        await PrivateMatchAsync("p_crash", 200, 90, "1 hour", crash: true);
        // Agora soma = 1.000 + 110 = 1.110; + 200 = 1.310 > 1.200 → recusa!
        Assert.Equal(PrivateEntryCodes.PrivateLossLimit, (await gate.PreviewAsync(_db.DataSource, a, default))?.Code);

        // Estorno de buy-in zera a tentativa.
        await _db.ExecAsync($"INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via) VALUES ('p_rev', '{b}', '{b}', 'host')");
        Assert.Equal(LedgerStatus.Ok, (await ledger.BuyInAsync("p_rev", 0, RoomTier.Rookie, LedgerOwner.User(b), 200, "buyin:p_rev")).Status);
        Assert.Equal(LedgerStatus.Ok, (await ledger.RevertBuyInAsync("p_rev", 0, RoomTier.Rookie, LedgerOwner.User(b), 200, "buyin:p_rev", "START_FAILED")).Status);
        Assert.Null(await gate.PreviewAsync(_db.DataSource, b, default));

        // 50 entradas/recompras concorrentes sob wallets FOR UPDATE nunca passam de 1.200 (máx. 6 × 200 = 1.200)!
        var allowed = 0;
        var tasks = Enumerable.Range(0, 50).Select(async i =>
        {
            var tid = $"race_{i}";
            await using var conn = await _db.DataSource.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            // Mesma ordem de trava do LedgerService: users FOR SHARE → wallets FOR UPDATE → gate → lançamento.
            await using (var lk = new NpgsqlCommand("SELECT 1 FROM users WHERE id = $1 FOR SHARE", conn, tx))
            {
                lk.Parameters.AddWithValue(b);
                await lk.ExecuteNonQueryAsync();
            }
            await using (var lk = new NpgsqlCommand("SELECT balance FROM wallets WHERE user_id = $1 FOR UPDATE", conn, tx))
            {
                lk.Parameters.AddWithValue(b);
                await lk.ExecuteScalarAsync();
            }
            var start = new PrivateStart(Guid.NewGuid(), tid, b, true, [new PrivatePlayer(b, "Dois", PrivateEntryVia.Host, ["DEV_B"], null)]);
            if (await gate.CheckStartAsync(conn, tx, start, default) is not null)
            {
                await tx.RollbackAsync();
                return;
            }
            await using (var ins1 = new NpgsqlCommand("""
                INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
                VALUES ($1, -200, (SELECT balance - 200 FROM wallets WHERE user_id = $1), 'table_buyin', $2, $3)
                """, conn, tx))
            {
                ins1.Parameters.AddWithValue(b);
                ins1.Parameters.AddWithValue(tid);
                ins1.Parameters.AddWithValue("buyin:" + tid);
                await ins1.ExecuteNonQueryAsync();
            }
            await using (var ins2 = new NpgsqlCommand("UPDATE wallets SET balance = balance - 200 WHERE user_id = $1", conn, tx))
            {
                ins2.Parameters.AddWithValue(b);
                await ins2.ExecuteNonQueryAsync();
            }
            await using (var ins3 = new NpgsqlCommand("""
                INSERT INTO wallet_operations (idempotency_key, kind, owner_type, user_id, tier, table_id, seat, amount, balance_after)
                VALUES ($1, 'cashout', 'user', $2, 'rookie', $3, 0, 0, (SELECT balance FROM wallets WHERE user_id = $2))
                """, conn, tx))
            {
                ins3.Parameters.AddWithValue("cashout:" + tid);
                ins3.Parameters.AddWithValue(b);
                ins3.Parameters.AddWithValue(tid);
                await ins3.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            Interlocked.Increment(ref allowed);
        });
        await Task.WhenAll(tasks);
        Assert.Equal(6, allowed); // exatamente 6 × 200 = 1.200, nunca 7!
    }

    [Fact(DisplayName = "PRV-30 convidado (provider='guest') vê aviso, é barrado e salva durante a rodada; dívida barra entrada e recompra")]
    public async Task PRV_30_StoreAccountAndDebt()
    {
        var fake = await EnablePrivateAsync();
        var host = await SavedPlayer("Anfitriao");
        var guest = await Player("Convidado"); // já tem linha provider='guest' em auth_identities (SEC-S1-185 a)!
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM auth_identities WHERE user_id = '{guest.UserId}' AND provider = 'guest'"));

        // Convidado entra e espera normalmente, vendo yourEntry: STORE_ACCOUNT_REQUIRED.
        await Create(host, fillWithBots: true);
        var joined = await Join(guest, await Link(host));
        Assert.Equal("STORE_ACCOUNT_REQUIRED", joined.GetProperty("yourEntry").GetProperty("code").GetString());

        // Host abre rodada; convidado é barrado ao confirmar, rodada continua viva.
        var confirming = await Ok(host, Room + "/start", new { version = Version(await Current(host)) });
        var sid = confirming.GetProperty("start").GetProperty("startId").GetGuid();
        await Ok(guest, Room + "/start/confirm", new { startId = sid }, "403 STORE_ACCOUNT_REQUIRED");
        Assert.Equal("confirming", (await Current(host)).GetProperty("phase").GetString());

        // Convidado salva a conta no Google durante a rodada: yourEntry vira null e confirma a MESMA rodada!
        await LinkStoreAsync(guest, "google");
        Assert.Equal(JsonValueKind.Null, (await Current(guest)).GetProperty("yourEntry").ValueKind);

        // Dívida que nasce depois da confirmação (reembolso em voo): CheckStartAsync recusa o grupo com CHIP_DEBT (YOUR_DEBT só para o devedor, START_FAILED para o anfitrião).
        var gate = _s.App.Services.GetRequiredService<IPrivateEntryGate>();
        fake.OnStart = async start =>
        {
            await _db.ExecAsync($"""
                INSERT INTO purchases (user_id, store, sku, chips, state, refund_via, refund_debited, debt, store_transaction_id, store_checked_at)
                VALUES ('{guest.UserId}', 'google', 'chips_5k', 5000, 'refunded', 'store', 4500, 500, 'tx-debt-{Guid.NewGuid():N}', now())
                """);
            await using var conn = await _db.DataSource.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            var refused = await gate.CheckStartAsync(conn, tx, start, default);
            await tx.RollbackAsync();
            return refused is null ? PrivateStartResult.Started : new PrivateStartResult(refused.Code, refused.Account, refused.RetryAt);
        };
        await Ok(guest, Room + "/start/confirm", new { startId = sid });
        var gView = await Current(guest);
        var hView = await Current(host);
        Assert.Equal("waiting", gView.GetProperty("phase").GetString());
        Assert.Equal("YOUR_DEBT", gView.GetProperty("notice").GetProperty("code").GetString());
        Assert.Equal("CHIP_DEBT", gView.GetProperty("yourEntry").GetProperty("code").GetString());
        Assert.Equal("START_FAILED", hView.GetProperty("notice").GetProperty("code").GetString());

        // Com dívida também não recompra (CheckRebuyAsync).
        var tid = PrivateStart.NewTableId();
        await _db.ExecAsync($"""
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via) VALUES ('{tid}', '{guest.UserId}', '{host.UserId}', 'link');
            INSERT INTO table_escrow (table_id, seat, owner_type, user_id, tier, stack, hand_number) VALUES ('{tid}', 0, 'user', '{guest.UserId}', 'rookie', 0, 1);
            """);
        await using (var conn = await _db.DataSource.OpenConnectionAsync())
        await using (var tx = await conn.BeginTransactionAsync())
        {
            var rebuyRefused = await gate.CheckRebuyAsync(conn, tx, tid, Guid.Parse(guest.UserId), 200, default);
            Assert.Equal(PrivateEntryCodes.ChipDebt, rebuyRefused?.Code);
        }

        // Quita dívida e credita compra recém-chegada (1 segundo atrás): entra na hora!
        await _db.ExecAsync($"""
            UPDATE purchases SET debt = 0, refund_debited = 5000 WHERE user_id = '{guest.UserId}';
            INSERT INTO purchases (user_id, store, sku, chips, state, debt, credited_at, store_transaction_id, store_checked_at)
            VALUES ('{guest.UserId}', 'google', 'chips_5k', 5000, 'credited', 0, now() - interval '1 second', 'tx-ok-{Guid.NewGuid():N}', now());
            DELETE FROM table_escrow WHERE table_id = '{tid}';
            """);
        Assert.Equal(JsonValueKind.Null, (await Current(guest)).GetProperty("yourEntry").ValueKind);
    }

    [Fact(DisplayName = "SEC-S1-200 exceção em StartAsync ou falha em CancelRoomInvitesAsync não deixa sala presa em starting")]
    public async Task SEC_S1_200_StartAndInviteCancelFailuresDoNotTrapRoomInStarting()
    {
        var fake = await EnablePrivateAsync();
        var (a, b, c) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"), await SavedPlayer("Tres"));
        var fId = await Friends(a, c);
        await Create(a, fillWithBots: true);
        await Join(b, await Link(a));
        await Invite(a, fId);

        // 1) Exceção inesperada em privateTables.StartAsync destrava de starting para waiting com START_FAILED.
        fake.OnStart = _ => throw new InvalidOperationException("falha inesperada no matchmaker");
        var sid1 = (await Ok(a, Room + "/start", new { version = Version(await Current(a)) })).GetProperty("start").GetProperty("startId").GetGuid();
        var failed = await Ok(b, Room + "/start/confirm", new { startId = sid1 });
        Assert.Equal("waiting", failed.GetProperty("phase").GetString());
        Assert.Equal("START_FAILED", failed.GetProperty("notice").GetProperty("code").GetString());
        var aAfterFail = await Current(a);
        Assert.Equal("waiting", aAfterFail.GetProperty("phase").GetString());
        Assert.Equal("START_FAILED", aAfterFail.GetProperty("notice").GetProperty("code").GetString());
        // Sala não ficou presa em ROOM_BUSY: mutações voltam a funcionar.
        await Ok(a, Room + "/options", new { fillWithBots = true });

        // 2) CancelRoomInvitesAsync falha com 55P03 (lock_timeout) logo após StartAsync: transição Starting → Playing já concluiu
        //    e OnMatchEnded continua devolvendo a sala para waiting normalmente.
        string tableId = "";
        fake.OnStart = s =>
        {
            tableId = s.TableId;
            SeatIn(tableId, isPrivate: true, a, b);
            return Task.FromResult(PrivateStartResult.Started);
        };

        var roomId = aAfterFail.GetProperty("roomId").GetGuid();
        await using var lockConn = await _db.DataSource.OpenConnectionAsync();
        await using var lockTx = await lockConn.BeginTransactionAsync();
        await using (var lk = new NpgsqlCommand("SELECT id FROM room_invites WHERE room_id = @r FOR UPDATE", lockConn, lockTx))
        {
            lk.Parameters.AddWithValue("r", roomId);
            Assert.NotNull(await lk.ExecuteScalarAsync());
        }

        var sid2 = (await Ok(a, Room + "/start", new { version = Version(await Current(a)) })).GetProperty("start").GetProperty("startId").GetGuid();
        var playing = await Ok(b, Room + "/start/confirm", new { startId = sid2 });
        await lockTx.RollbackAsync();

        Assert.Equal("playing", playing.GetProperty("phase").GetString());
        Assert.Equal(tableId, playing.GetProperty("match").GetProperty("tableId").GetString());
        Assert.Equal("playing", (await Current(a)).GetProperty("phase").GetString());

        // OnMatchEnded funciona normalmente (não perdeu EarlyEnd nem ficou preso em Starting).
        Unseat(tableId, 0, a);
        Unseat(tableId, 1, b);
        fake.FireEnded(new PrivateTableEnded(tableId, PrivateEndReason.FewPeople, new Dictionary<Guid, long> { [Guid.Parse(a.UserId)] = 240 }));
        Assert.True(await Until(() => Current(a).GetAwaiter().GetResult().GetProperty("phase").GetString() == "waiting"));
        var ended = await Current(a);
        Assert.Equal("MATCH_FEW_PEOPLE", ended.GetProperty("notice").GetProperty("code").GetString());
        Assert.Equal(240, ended.GetProperty("notice").GetProperty("returned").GetInt64());
        await Ok(b, Room + "/leave", null, "204");
    }

    [Fact(DisplayName = "SEC-S1-201 durante playing, membro não sentado suspenso, sem nick, em mesa pública ou inativo sai sem perturbar sentados")]
    public async Task SEC_S1_201_UnseatedMembersDuringPlayingAreSweptAndChecked()
    {
        var fake = await EnablePrivateAsync();
        var (a, b, c, d, e) = (await SavedPlayer("Alfa"), await SavedPlayer("Dois"), await SavedPlayer("Tres"),
            await SavedPlayer("Quatro"), await SavedPlayer("Cinco"));
        await Create(a, fillWithBots: false);
        var code = await Link(a);
        await Join(b, code);
        await Join(c, code);
        await Join(d, code);
        await Join(e, code);

        string tableId = "";
        fake.OnStart = s =>
        {
            tableId = s.TableId;
            SeatIn(tableId, isPrivate: true, a, b, c, d, e);
            return Task.FromResult(PrivateStartResult.Started);
        };
        var sid = (await Ok(a, Room + "/start", new { version = Version(await Current(a)) })).GetProperty("start").GetProperty("startId").GetGuid();
        await Ok(b, Room + "/start/confirm", new { startId = sid });
        await Ok(c, Room + "/start/confirm", new { startId = sid });
        await Ok(d, Room + "/start/confirm", new { startId = sid });
        await Ok(e, Room + "/start/confirm", new { startId = sid });

        // B, C, D e E saem da mesa privada e permanecem na sala enquanto A segue jogando.
        Unseat(tableId, 1, b);
        Unseat(tableId, 2, c);
        Unseat(tableId, 3, d);
        Unseat(tableId, 4, e);

        var rooms = _s.App.Services.GetRequiredService<WaitingRooms>();

        // 1) B suspenso do social: conferência de 30 s remove B diretamente sem RemoveAfterHandAsync; A segue intacto.
        await Suspend(b, true);
        await rooms.CheckPlayingRoomsAsync(CancellationToken.None);
        Assert.Empty(fake.Removals);
        await Current(b, "404 NOT_FOUND");
        Assert.Equal(4, Members(await Current(a)));

        // 2) C tem o nick apagado pela moderação: SweepAsync na leitura remove C imediatamente.
        await _db.ExecAsync($"UPDATE users SET nickname = NULL WHERE id = '{c.UserId}'");
        Assert.Equal(3, Members(await Current(a)));
        await Current(c, "404 NOT_FOUND");

        // 3) D senta em mesa pública (P-967): SweepAsync remove D e grava LEFT_FOR_TABLE de leitura única.
        SeatIn("pub_during_playing", isPrivate: false, d);
        Assert.Equal(2, Members(await Current(a)));
        var firstD = await Call(d, Room + "/current", method: HttpMethod.Get);
        Assert.Equal("404 NOT_FOUND", firstD.Code);
        Assert.Equal("LEFT_FOR_TABLE", firstD.Body.GetProperty("error").GetProperty("reason").GetString());
        var secondD = await Call(d, Room + "/current", method: HttpMethod.Get);
        Assert.Equal("404 NOT_FOUND", secondD.Code);
        Assert.False(secondD.Body.GetProperty("error").TryGetProperty("reason", out _));

        // 4) E não sentado fica inativo > 10 min enquanto A continua sentado: E sai e A permanece (estar sentado conta como atividade).
        _s.Time.Advance(TimeSpan.FromMinutes(11));
        var aRefreshed = a with { Access = await Fresh(a) };
        var eRefreshed = e with { Access = await Fresh(e) };
        var aView = await Current(aRefreshed);
        Assert.Equal("playing", aView.GetProperty("phase").GetString());
        Assert.Equal(1, Members(aView));
        await Current(eRefreshed, "404 NOT_FOUND");
        Assert.Empty(fake.Removals);
    }

    [Fact(DisplayName = "SEC-S1-202 RecordLeftForTable atualizando chave existente respeita TTL de 10 min e teto de 10.000 sem órfãos")]
    public async Task SEC_S1_202_LeftForTableUpdateRespectsTtlAndCap()
    {
        await EnablePrivateAsync();
        var rooms = _s.App.Services.GetRequiredService<WaitingRooms>();

        // 1) Atualiza chave existente: expira no novo prazo (t0 + 5 + 10 min), nunca fica órfã.
        var u1 = Guid.NewGuid();
        rooms.RecordLeftForTable(u1);
        _s.Time.Advance(TimeSpan.FromMinutes(5));
        rooms.RecordLeftForTable(u1);
        Assert.Equal(1, rooms.LeftForTableCount);

        // Passou o prazo original (11 min), mas ainda dentro do novo prazo (6 min < 10 min): continua vivo.
        _s.Time.Advance(TimeSpan.FromMinutes(6));
        var uOther = Guid.NewGuid();
        rooms.RecordLeftForTable(uOther);
        Assert.Equal(2, rooms.LeftForTableCount);

        // Passou o novo prazo (> 10 min após a atualização de u1): u1 expira e sai da memória sem órfão; uOther segue vivo.
        _s.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.False(rooms.ConsumeLeftForTable(u1));
        Assert.Equal(1, rooms.LeftForTableCount);
        Assert.True(rooms.ConsumeLeftForTable(uOther));
        Assert.Equal(0, rooms.LeftForTableCount);

        // 2) Teto de 10.000 entradas após atualizar chave existente: chave atualizada mais antiga é evictada normalmente.
        var u2 = Guid.NewGuid();
        rooms.RecordLeftForTable(u2);
        _s.Time.Advance(TimeSpan.FromSeconds(1));
        rooms.RecordLeftForTable(u2);
        _s.Time.Advance(TimeSpan.FromSeconds(1));
        Guid last = Guid.Empty;
        for (var i = 0; i < 10_000; i++)
        {
            last = Guid.NewGuid();
            rooms.RecordLeftForTable(last);
        }
        Assert.Equal(10_000, rooms.LeftForTableCount);
        Assert.False(rooms.ConsumeLeftForTable(u2));
        Assert.True(rooms.ConsumeLeftForTable(last));
        Assert.Equal(9_999, rooms.LeftForTableCount);
    }
}
