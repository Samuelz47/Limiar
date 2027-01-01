using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Server.Auth;
using Limiar.Server.Push;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Auth;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Api;

/// <summary>INV-S01 a INV-S11, PUSH-01 e PUSH-05 (03 §3.11.5), pela api, com o papel <c>limiar_app</c> no banco e relógio parado.</summary>
[Collection("pg")]
public sealed partial class RoomTests(PgContainerFixture pg) : IAsyncLifetime
{
    private const string Room = "/api/rooms/private";
    private PgDatabase _db = null!;
    private Server _s = null!;

    /// <summary>A api com relógio e push de mentira.</summary>
    private sealed class Server : IAsyncDisposable
    {
        public readonly TimerTimeProvider Time;
        public readonly FakePush Push = new();
        public readonly StoreApp Base;
        public readonly WebApplicationFactory<Program> App;

        public Server(TimerTimeProvider time, StoreApp baseApp, WebApplicationFactory<Program> app) =>
            (Time, Base, App) = (time, baseApp, app);

        public Server(string cs, DateTimeOffset now, params (string Key, string Value)[] options)
        {
            Time = new(now);
            var settings = new Dictionary<string, string>
            {
                ["Social:Enabled"] = "true", ["Social:Rooms:Enabled"] = "true", ["Social:RequestsPerMinute"] = "10000",
                ["Social:SendsPerMinute"] = "10000", ["Social:SendsPerIpPerMinute"] = "10000", ["Social:Rooms:CodesPerMinute"] = "10000",
                ["Social:Rooms:CodesPerIpPerMinute"] = "10000", ["Social:Rooms:PushWritesPerMinute"] = "10000",
            };
            foreach (var (key, value) in options) settings["Social:" + key] = value;
            Base = new StoreApp(cs, stores: true, settings);
            App = Base.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            {
                s.AddSingleton<TimeProvider>(Time);
                s.AddSingleton<IInvitePush>(Push);
            }));
        }

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            await Base.DisposeAsync();
        }
    }

    private sealed class FakePush : IInvitePush
    {
        public readonly ConcurrentQueue<(PushDevice Device, Guid Invite, string Group, DateTimeOffset Expires, string? Text)> Sent = new();
        public PushResult Result = PushResult.Accepted;
        public bool Enabled { get; set; } = true;
        /// <summary>Roda entre o enfileiramento e a leitura do texto.</summary>
        public Func<Task> Before = () => Task.CompletedTask;
        public long Dropped => 0;
        public long Failures(PushPlatform platform, PushFailure code) => 0;
        public async Task<PushResult> EnqueueAsync(PushDevice device, Guid inviteId, string collapseKey, DateTimeOffset expiresAt,
            Func<CancellationToken, Task<string?>> text)
        {
            await Before();
            Sent.Enqueue((device, inviteId, collapseKey, expiresAt, await text(default)));
            return Result;
        }
    }

    public async Task InitializeAsync()
    {
        _db = await pg.CreateAsync();
        _s = new(_db.AppConnectionString, DateTimeOffset.UtcNow);
    }

    public async Task DisposeAsync()
    {
        await _s.DisposeAsync();
        await _db.DisposeAsync();
    }

    private async Task Restart(params (string, string)[] options)
    {
        var now = _s.Time.GetUtcNow();
        await _s.DisposeAsync(); // uma api por banco
        _s = new(_db.AppConnectionString, now, options);
    }

    // ------------------------------------------------------------------ atalhos

    private async Task<(string Code, JsonElement Body, string Text)> Call(Phone p, string path, object? body = null, HttpMethod? method = null)
    {
        using var req = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (body != null) req.Content = JsonContent.Create(body);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.Access);
        using var res = await _s.App.CreateClient().SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        var json = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        if (text.Length > 0 && res.StatusCode != HttpStatusCode.Unauthorized) Assert.True(res.Headers.CacheControl?.NoStore, path);
        return ((res.StatusCode, json).Code(), json, text);
    }

    private async Task<JsonElement> Ok(Phone p, string path, object? body = null, string expected = "200", HttpMethod? method = null)
    {
        var r = await Call(p, path, body, method);
        Assert.Equal(expected, r.Code);
        return r.Body;
    }

    private Task<JsonElement> Get(Phone p, string path, string expected = "200") => Ok(p, path, null, expected, HttpMethod.Get);
    private Task<JsonElement> Current(Phone p, string expected = "200") => Get(p, Room + "/current", expected);

    private async Task<Phone> Player(string? nick = null, string? device = null)
    {
        var p = await _s.App.GuestAsync(device);
        await Ok(p, "/api/me/nickname", new { nickname = nick ?? "Corvo", rulesAccepted = true }, method: HttpMethod.Put);
        return p;
    }

    /// <summary>A amizade como <paramref name="a"/> a vê.</summary>
    private async Task<Guid> Friends(Phone a, Phone b)
    {
        var code = (await Get(b, "/api/friends")).GetProperty("code").GetString();
        await Ok(a, "/api/friends/requests", new { code }, "202");
        var requestId = (await Get(b, "/api/friends")).GetProperty("incoming")[0].GetProperty("requestId").GetGuid();
        await Ok(b, "/api/friends/requests/accept", new { requestId });
        return Guid.Parse(await ScalarText($"""
            SELECT id::text FROM friendships WHERE first_user = least('{a.UserId}'::uuid, '{b.UserId}'::uuid) AND second_user = greatest('{a.UserId}'::uuid, '{b.UserId}'::uuid)
            """));
    }

    private Task<JsonElement> Create(Phone p, bool fillWithBots = false) => Ok(p, Room, new { fillWithBots }, "201");
    private async Task<string> Link(Phone p) => (await Ok(p, Room + "/link")).GetProperty("code").GetString()!;
    private Task<JsonElement> Join(Phone p, string code, string expected = "200", bool confirmBlocked = false) =>
        Ok(p, Room + "/join", new { code, confirmBlocked }, expected);
    private Task<JsonElement> Preview(Phone p, string code, string expected = "200") => Ok(p, Room + "/preview", new { code }, expected);
    private Task<JsonElement> Invite(Phone p, Guid friendId, string expected = "202") => Ok(p, Room + "/invites", new { friendId }, expected);
    private async Task<JsonElement[]> Invites(Phone p) => [.. (await Get(p, "/api/invites")).EnumerateArray()];
    private async Task<Guid> InviteId(Phone p) => Assert.Single(await Invites(p)).GetProperty("inviteId").GetGuid();
    private Task<JsonElement> Accept(Phone p, Guid inviteId, string expected = "200") => Ok(p, "/api/invites/accept", new { inviteId }, expected);
    private static Guid You(JsonElement room) => room.GetProperty("yourMemberId").GetGuid();
    private static int Members(JsonElement room) => room.GetProperty("members").GetArrayLength();
    private static int Version(JsonElement room) => room.GetProperty("version").GetInt32();
    private void Minutes(double n) => _s.Time.Advance(TimeSpan.FromMinutes(n));
    private Task Suspend(Phone p, bool on = true) =>
        _db.ExecAsync($"UPDATE users SET social_suspended_until = {(on ? "'infinity'" : "NULL")} WHERE id = '{p.UserId}'");
    private Task<long> Count(string from) => _db.ScalarAsync("SELECT count(*) FROM " + from);

    private async Task<string> ScalarText(string sql)
    {
        await using var cmd = _db.DataSource.CreateCommand(sql);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private Task<JsonElement> Register(Phone p, string token, string expected = "204", string platform = "android", string environment = "production") =>
        Ok(p, "/api/me/push", new { platform, environment, token }, expected, HttpMethod.Put);

    private async Task<string> Text(int n = 1)
    {
        Assert.True(await Until(() => _s.Push.Sent.Count >= n), $"esperava {n} envios, houve {_s.Push.Sent.Count}");
        return _s.Push.Sent.ToArray()[n - 1].Text!;
    }

    private static async Task<bool> Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(25);
        return done();
    }

    // ------------------------------------------------------------------ chave e contrato

    [Fact(DisplayName = "Sala desligada: 404 sem corpo em todas as rotas e Amigos igual; ligada e sem sala: 404 com NOT_FOUND")]
    public async Task Off()
    {
        var (a, b) = (await Player(), await Player());
        await Friends(a, b);
        Assert.Equal("404 NOT_FOUND", (await Call(a, Room + "/current", method: HttpMethod.Get)).Code);
        Assert.False((await Get(a, "/api/friends")).GetProperty("friends")[0].GetProperty("muted").GetBoolean());

        await Restart(("Rooms:Enabled", "false"));
        Assert.False((await Get(a, "/api/friends")).GetProperty("friends")[0].TryGetProperty("muted", out _));
        foreach (var (method, path) in new (string, string)[]
        {
            ("POST", Room), ("GET", Room + "/current"), ("POST", Room + "/options"), ("POST", Room + "/leave"), ("POST", Room + "/link"),
            ("POST", Room + "/link/cancel"), ("POST", Room + "/preview"), ("POST", Room + "/join"), ("POST", Room + "/kick"),
            ("POST", Room + "/start"), ("POST", Room + "/start/confirm"), ("POST", Room + "/start/cancel"),
            ("POST", Room + "/invites"), ("GET", "/api/invites"), ("POST", "/api/invites/accept"), ("POST", "/api/invites/decline"),
            ("POST", "/api/friends/mute"), ("GET", "/api/me/push"), ("PUT", "/api/me/push"), ("PUT", "/api/me/push/invites"), ("POST", "/api/me/push/remove"),
        })
        {
            var r = await Call(a, path, null, new HttpMethod(method));
            Assert.Equal(("404", ""), (r.Code, r.Text));
        }
    }

    [Fact(DisplayName = "Sala: campos do contrato, link só para o anfitrião, versão que cresce e corpo estrito")]
    public async Task Shape()
    {
        var (a, b) = (await Player("Alfa"), await Player("Bravo"));
        var room = await Create(a);
        Assert.Equal(["roomId", "youAreHost", "fillWithBots", "minHumans", "canStart", "startBlockedReason", "members", "expiresAt", "yourMemberId",
            "version", "refreshAfterMs", "blockedPresent", "link", "tier", "buyIn", "phase", "start", "match", "yourEntry", "notice"],
            room.EnumerateObject().Select(x => x.Name));
        Assert.Equal("waiting", room.GetProperty("phase").GetString());
        Assert.Equal(JsonValueKind.Null, room.GetProperty("start").ValueKind);
        Assert.Equal(JsonValueKind.Null, room.GetProperty("match").ValueKind);
        Assert.Equal(JsonValueKind.Null, room.GetProperty("yourEntry").ValueKind);
        Assert.Equal(JsonValueKind.Null, room.GetProperty("notice").ValueKind);
        Assert.Equal(("rookie", 200), (room.GetProperty("tier").GetString(), room.GetProperty("buyIn").GetInt32()));
        Assert.Equal(JsonValueKind.Null, room.GetProperty("link").ValueKind);
        Assert.Equal(_s.Time.GetUtcNow().AddMinutes(10).ToUnixTimeMilliseconds(), room.GetProperty("expiresAt").GetInt64());

        var code = await Link(a);
        var preview = await Preview(b, code);
        Assert.Equal(["fillWithBots", "members", "expiresAt"], preview.EnumerateObject().Select(x => x.Name));
        var mine = await Join(b, code);
        var hers = await Current(a);
        Assert.Equal(code, hers.GetProperty("link").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("link").ValueKind);
        Assert.True(Version(hers) > Version(room));
        Assert.Equal(Version(hers), Version(mine));
        Assert.Equal(["Alfa", "Bravo"], hers.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("nickname").GetString()));
        Assert.Equal(hers.GetProperty("members").GetRawText(), mine.GetProperty("members").GetRawText());
        Assert.Equal(You(mine), mine.GetProperty("members")[1].GetProperty("memberId").GetGuid());
        Assert.Equal(You(hers), mine.GetProperty("members")[0].GetProperty("memberId").GetGuid());
        foreach (var p in new[] { a, b })
            foreach (var text in new[] { hers.GetRawText(), mine.GetRawText() }) Assert.DoesNotContain(p.UserId, text, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(Version(hers), Version(await Current(a))); // ler não muda a versão
        await Ok(b, Room + "/options", new { fillWithBots = true }, "409 NOT_HOST");
        await Ok(b, Room + "/link", null, "409 NOT_HOST");
        await Ok(b, Room + "/link/cancel", null, "409 NOT_HOST");
        await Ok(b, Room + "/kick", new { memberId = You(hers) }, "409 NOT_HOST");
        await Invite(b, Guid.NewGuid(), "409 NOT_HOST");
        await Ok(a, Room, new { fillWithBots = false }, "409 ALREADY_IN_ROOM");
        await Join(a, code, "409 ALREADY_IN_ROOM");
        foreach (var body in new object[] { new { }, new { fillWithBots = "sim" }, new { fillWithBots = true, tier = "high" } })
            await Ok(a, Room + "/options", body, "400 INVALID_REQUEST");
        await Ok(b, Room + "/leave", null, "204");
        await Ok(b, Room + "/leave", null, "204"); // mesmo sem sala
        await Current(b, "404 NOT_FOUND");
    }

    // ------------------------------------------------------------------ INV

    [Fact(DisplayName = "INV-S01 convite só entre amigos vigentes; inviteId de outro dá 404")]
    public async Task INV_S01()
    {
        var (a, b, c) = (await Player("Alfa"), await Player("Bravo"), await Player("Charlie"));
        var friendId = await Friends(a, b);
        var foreign = await Friends(b, c);
        await Create(a, true);
        await Invite(a, foreign, "404 NOT_FOUND"); // amizade dos outros
        await Invite(a, Guid.Parse(c.UserId), "404 NOT_FOUND");
        var sent = await Invite(a, friendId);
        Assert.Equal("""{"status":"sent"}""", sent.GetRawText());

        var invite = Assert.Single(await Invites(b));
        Assert.Equal(["inviteId", "hostNickname", "avatarSku", "fillWithBots", "expiresAt", "muted"], invite.EnumerateObject().Select(x => x.Name));
        Assert.Equal(("Alfa", true, false), (invite.GetProperty("hostNickname").GetString(), invite.GetProperty("fillWithBots").GetBoolean(), invite.GetProperty("muted").GetBoolean()));
        Assert.Equal(_s.Time.GetUtcNow().AddMinutes(10).ToUnixTimeMilliseconds(), invite.GetProperty("expiresAt").GetInt64());
        var id = invite.GetProperty("inviteId").GetGuid();
        await Accept(c, id, "404 NOT_FOUND");
        await Accept(a, id, "404 NOT_FOUND");
        await Ok(c, "/api/invites/decline", new { inviteId = id }, "204");
        Assert.Empty(await Invites(c));

        Assert.Equal(2, Members(await Accept(b, id)));
        await Accept(b, id, "404 NOT_FOUND"); // já usado
        Assert.Empty(await Invites(b));
    }

    [Fact(DisplayName = "INV-S02 criar, convidar, aceitar e entrar não mudam carteira, escrow, ledger, assento nem fila")]
    public async Task INV_S02()
    {
        var (a, b, c) = (await Player(), await Player(), await Player());
        var friendId = await Friends(a, b);
        async Task<string> Chips() => await ScalarText("""
            SELECT concat_ws('|', (SELECT string_agg(w::text, ',' ORDER BY user_id) FROM wallets w), (SELECT count(*) FROM chip_ledger),
              (SELECT count(*) FROM house_ledger), (SELECT count(*) FROM table_escrow), (SELECT count(*) FROM wallet_operations),
              (SELECT string_agg(h::text, ',' ORDER BY tier) FROM house_accounts h))
            """);
        var before = await Chips();
        await Create(a, true);
        await Invite(a, friendId);
        await Accept(b, await InviteId(b));
        await Join(c, await Link(a));
        await Ok(a, Room + "/leave", null, "204");
        Assert.Equal(before, await Chips());
        var tables = _s.App.Services.GetRequiredService<TableRegistry>();
        Assert.Empty(tables.Tables);
        foreach (var p in new[] { a, b, c }) Assert.False(tables.TryGetSeat(p.UserId, out _));
    }

    [Fact(DisplayName = "Quem está sentado recebe o convite, mas só cria ou entra depois de sair da mesa")]
    public async Task Seated()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        var tables = _s.App.Services.GetRequiredService<TableRegistry>();
        tables.AddTable("t1", "rookie", null!);
        tables.SetSeat("t1", new RegisteredSeat(0, "p", false, b.UserId, "x"));
        await Create(a);
        await Invite(a, friendId);
        var id = await InviteId(b);
        await Accept(b, id, "409 SEATED");
        await Join(b, await Link(a), "409 SEATED");
        await Ok(b, Room, new { fillWithBots = false }, "409 SEATED");
        tables.Unassign(b.UserId, "t1", 0);
        await Accept(b, id);
        tables.RemoveTable("t1");
    }

    [Fact(DisplayName = "INV-S03 recusa, silêncio, limite do par, suspensão e provedor fora: a mesma resposta a quem convida")]
    public async Task INV_S03()
    {
        var a = await Player();
        await Create(a);
        async Task<(string, string)> Try(Guid friendId)
        {
            var r = await Call(a, Room + "/invites", new { friendId });
            return (r.Code, r.Text);
        }
        var phones = new Phone[5];
        var ids = new Guid[5];
        for (var i = 0; i < 5; i++) ids[i] = await Friends(a, phones[i] = await Player());
        var normal = await Try(ids[0]);
        Assert.Equal(("202", """{"status":"sent"}"""), normal);
        Assert.Equal(normal, await Try(ids[0])); // já há um em aberto
        Assert.Single(await Invites(phones[0]));

        await Ok(phones[1], "/api/friends/mute", new { friendId = ids[1], muted = true }, "204");
        await Register(phones[1], "silenciado");
        Assert.Equal(normal, await Try(ids[1]));
        Assert.True(Assert.Single(await Invites(phones[1])).GetProperty("muted").GetBoolean());

        await Suspend(phones[2]);
        Assert.Equal(normal, await Try(ids[2]));
        await Suspend(phones[2], false);
        Assert.Empty(await Invites(phones[2])); // nunca foi convidado: voltar não o revela

        await Register(phones[3], "provedor-fora");
        _s.Push.Result = PushResult.TemporaryFailure;
        Assert.Equal(normal, await Try(ids[3]));
        Assert.Equal("Corvo te chamou para jogar", await Text());

        var before = (await Current(a)).GetRawText();
        await Ok(phones[0], "/api/invites/decline", new { inviteId = await InviteId(phones[0]) }, "204");
        Assert.Equal(before, (await Current(a)).GetRawText());
        Assert.Equal(normal, await Try(ids[0])); // recusou há pouco
        Assert.Empty(await Invites(phones[0]));

        // Tirado da sala: o anfitrião não recebe outra resposta, e nada chega.
        await Invite(a, ids[4]);
        var room = await Accept(phones[4], await InviteId(phones[4]));
        Assert.Equal(normal, await Try(ids[4])); // já está nela
        await Ok(a, Room + "/kick", new { memberId = You(room) }, "204");
        Assert.Equal(normal, await Try(ids[4]));
        Assert.Empty(await Invites(phones[4]));
        Assert.Single(_s.Push.Sent); // o silenciado não gerou push
    }

    [Theory(DisplayName = "INV-S04 bloquear, remover, suspender ou excluir cancela o convite, e refazer a amizade não o devolve")]
    [InlineData("remove")]
    [InlineData("block")]
    [InlineData("suspend-host")]
    [InlineData("suspend-guest")]
    [InlineData("ban")]
    [InlineData("delete")]
    public async Task INV_S04(string how)
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Create(a);
        await Invite(a, friendId);
        var id = await InviteId(b);
        switch (how)
        {
            case "remove": await Ok(b, "/api/friends/remove", new { friendId }, "204"); break;
            case "block": await Ok(b, "/api/friends/blocks", new { friendId }, "204"); break;
            case "suspend-host": await Suspend(a); break;
            case "suspend-guest": await Suspend(b); break;
            case "ban": await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{a.UserId}'"); break;
            case "delete":
                Assert.Equal("200", (await _s.App.CreateClient().PostAsync("/api/me/delete", new { refreshToken = a.Refresh, confirm = "EXCLUIR" }, a.Access)).Code());
                break;
        }
        Assert.Empty(await Invites(b));
        await Accept(b, id, how == "suspend-guest" ? "403 SOCIAL_SUSPENDED" : "404 NOT_FOUND");
        if (how != "remove") return;
        _s.Time.Advance(TimeSpan.FromSeconds(1));
        await Friends(b, a);
        Assert.Empty(await Invites(b));
        await Accept(b, id, "404 NOT_FOUND");
    }

    [Fact(DisplayName = "INV-S04 aceitar ao mesmo tempo que bloquear: ou entrou antes, ou recebe 404")]
    public async Task INV_S04_Race()
    {
        for (var round = 0; round < 8; round++)
        {
            var (a, b) = (await Player(), await Player());
            var friendId = await Friends(a, b);
            await Create(a);
            await Invite(a, friendId);
            var id = await InviteId(b);
            var accept = Call(b, "/api/invites/accept", new { inviteId = id });
            var block = Call(a, "/api/friends/blocks", new { friendId });
            await Task.WhenAll(accept, block);
            Assert.Equal("204", (await block).Code);
            Assert.Contains((await accept).Code, new[] { "200", "404 NOT_FOUND" });
            Assert.Equal((await accept).Code == "200" ? 2 : 1, Members(await Current(a)));
            Assert.Empty(await Invites(b));
        }
    }

    [Fact(DisplayName = "INV-S05 limites por par e por anfitrião e vencimento pelo relógio do servidor")]
    public async Task INV_S05()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Create(a);
        await Invite(a, friendId);
        var id = await InviteId(b);
        Minutes(9);
        await Current(a);
        Assert.Equal(id, await InviteId(b));
        Minutes(1);
        Assert.Empty(await Invites(b));
        await Accept(b, id, "404 NOT_FOUND");
        await Invite(a, friendId); // vencido há menos de 10 min
        Assert.Empty(await Invites(b));
        (a, b) = (a with { Access = await Fresh(a) }, b with { Access = await Fresh(b) });
        Minutes(9);
        await Current(a);
        Minutes(1);
        await Invite(a, friendId);
        await Ok(b, "/api/invites/decline", new { inviteId = await InviteId(b) }, "204");
        await _db.ExecAsync("UPDATE room_invites SET closed_at = closed_at - interval '11 minutes' WHERE outcome = 'declined'");
        await Invite(a, friendId); // o 3º do dia
        await Ok(b, "/api/invites/decline", new { inviteId = await InviteId(b) }, "204");
        await _db.ExecAsync("UPDATE room_invites SET closed_at = closed_at - interval '11 minutes' WHERE outcome = 'declined'");
        await Invite(a, friendId);
        Assert.Empty(await Invites(b));
        // O sentido contrário tem conta própria.
        await Ok(a, Room + "/leave", null, "204");
        await Create(b);
        await Invite(b, friendId);
        Assert.Single(await Invites(a));
    }

    [Fact(DisplayName = "INV-S05 vinte por hora, contados antes do destino e mesmo quando dão 404; refazer a amizade não zera o par")]
    public async Task INV_S05_Hour()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Create(a);
        await Invite(a, friendId);
        await Ok(a, "/api/friends/remove", new { friendId }, "204");
        _s.Time.Advance(TimeSpan.FromSeconds(1));
        friendId = await Friends(a, b);
        await Invite(a, friendId);
        Assert.Empty(await Invites(b));
        for (var i = 0; i < 18; i++) await Invite(a, Guid.NewGuid(), "404 NOT_FOUND");
        await Invite(a, Guid.NewGuid(), "429 RATE_LIMITED");
        await Invite(a, friendId, "429 RATE_LIMITED");
        Assert.Equal(20, await Count($"room_invites WHERE host = '{a.UserId}'"));
        await _db.ExecAsync("UPDATE room_invites SET created_at = created_at - interval '1 hour'");
        await Invite(a, friendId);
    }

    [Fact(DisplayName = "INV-S06 fillWithBots só do anfitrião, minHumans 4 ou 2 e canStart sempre false")]
    public async Task INV_S06()
    {
        var a = await Player();
        await Ok(a, Room, new { }, "400 INVALID_REQUEST");
        void Check(JsonElement room, bool bots)
        {
            Assert.Equal(bots, room.GetProperty("fillWithBots").GetBoolean());
            Assert.Equal(bots ? 2 : 4, room.GetProperty("minHumans").GetInt32());
            Assert.False(room.GetProperty("canStart").GetBoolean());
            Assert.Equal("NOT_AVAILABLE", room.GetProperty("startBlockedReason").GetString());
        }
        Check(await Create(a), false);
        Check(await Ok(a, Room + "/options", new { fillWithBots = true }), true);
        var code = await Link(a);
        Phone last = null!;
        for (var i = 0; i < 5; i++) await Join(last = await Player(), code);
        Check(await Current(last), true);
        Check(await Ok(a, Room + "/options", new { fillWithBots = false }), false);
        Check(await Current(last), false);
    }

    [Fact(DisplayName = "INV-S07 reinício: a sala some, o convite e o link acabaram e o limite do par continua")]
    public async Task INV_S07()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Create(a);
        var code = await Link(a);
        await Invite(a, friendId);
        var id = await InviteId(b);
        await Restart();
        await Current(a, "404 NOT_FOUND");
        Assert.Empty(await Invites(b));
        await Accept(b, id, "404 NOT_FOUND");
        await Join(b, code, "404 NOT_FOUND");
        await Create(a);
        await Invite(a, friendId);
        Assert.Empty(await Invites(b));
    }

    [Fact(DisplayName = "INV-S08 bloqueado presente: só quem bloqueou é avisado, antes de entrar e quando o outro entra")]
    public async Task INV_S08_Notice()
    {
        var (host, blocker, blocked) = (await Player("Dono"), await Player("Bloqueia"), await Player("Bloqueado"));
        await Ok(blocker, "/api/friends/blocks", new { friendId = await Friends(blocker, blocked) }, "204");
        await Create(host);
        var code = await Link(host);

        // Quem foi bloqueado entra sem perceber; quem bloqueou recebe o aviso e decide.
        Assert.Equal(0, (await Join(blocked, code)).GetProperty("blockedPresent").GetInt32());
        var refused = await Call(blocker, Room + "/join", new { code });
        Assert.Equal("409 BLOCKED_PRESENT", refused.Code);
        Assert.DoesNotContain("Bloqueado", refused.Text);
        Assert.Equal(1, (await Join(blocker, code, confirmBlocked: true)).GetProperty("blockedPresent").GetInt32());
        foreach (var other in new[] { host, blocked }) Assert.Equal(0, (await Current(other)).GetProperty("blockedPresent").GetInt32());

        // Agora o bloqueado sai e volta: só quem bloqueou vê.
        await Ok(blocked, Room + "/leave", null, "204");
        Assert.Equal(0, (await Current(blocker)).GetProperty("blockedPresent").GetInt32());
        var again = await Join(blocked, code);
        Assert.Equal(1, (await Current(blocker)).GetProperty("blockedPresent").GetInt32());
        Assert.Equal(0, again.GetProperty("blockedPresent").GetInt32());

        // Bloquear alguém já na sala: ninguém sai e só quem bloqueou vê.
        await Ok(blocked, "/api/friends/blocks", new { memberId = (await Current(host)).GetProperty("yourMemberId").GetGuid() }, "204");
        Assert.Equal(1, (await Current(blocked)).GetProperty("blockedPresent").GetInt32());
        var hosts = await Current(host);
        Assert.Equal((3, 0), (Members(hosts), hosts.GetProperty("blockedPresent").GetInt32()));
    }

    [Fact(DisplayName = "INV-S08 memberId bloqueia e denuncia por 30 dias, também depois de sair e de reiniciar; de quem nunca esteve comigo dá 404")]
    public async Task INV_S08_Member()
    {
        var (a, b, c) = (await Player("Alfa"), await Player("Bravo"), await Player("Charlie"));
        await Create(a);
        var code = await Link(a);
        var room = await Join(b, code);
        var (idA, idB) = (room.GetProperty("members")[0].GetProperty("memberId").GetGuid(), You(room));
        await Ok(b, Room + "/leave", null, "204");
        Assert.Equal(idB, You(await Join(b, code))); // o mesmo id na mesma sala
        await Ok(b, Room + "/leave", null, "204");
        await Join(c, code);
        await Restart();

        const string blocks = "/api/friends/blocks", reports = "/api/friends/reports";
        await Ok(c, blocks, new { memberId = idB }, "404 NOT_FOUND"); // nunca estiveram juntos
        await Ok(c, reports, new { memberId = idB, reason = "other" }, "404 NOT_FOUND");
        await Ok(b, blocks, new { memberId = idB }, "404 NOT_FOUND"); // eu mesmo
        foreach (var path in new[] { "remove", "mute" })
            await Ok(a, "/api/friends/" + path, path == "mute" ? new { friendId = idB, muted = true } : new { friendId = idB }, "404 NOT_FOUND");
        await Ok(a, reports, new { memberId = idB, reason = "harassment" }, "204");
        Assert.Equal(1, await Count($"social_reports WHERE reporter = '{a.UserId}' AND subject = '{b.UserId}' AND nickname = 'Bravo'"));
        await Ok(a, blocks, new { memberId = idB, report = "offensive_name" }, "204");
        Assert.Equal("Bravo", (await Get(a, "/api/friends")).GetProperty("blocked")[0].GetProperty("nickname").GetString());

        await _db.ExecAsync($"UPDATE room_encounters SET expires_at = '{_s.Time.GetUtcNow().AddSeconds(-1):O}' WHERE owner = '{b.UserId}'");
        await Ok(b, blocks, new { memberId = idA }, "404 NOT_FOUND");
    }

    [Fact(DisplayName = "INV-S09 suspensão direto no banco: some da sala, não cria, não entra, não convida nem é convidado, sem sinal aos outros")]
    public async Task INV_S09()
    {
        var (a, b, c) = (await Player("Alfa"), await Player("Bravo"), await Player("Charlie"));
        var friendId = await Friends(a, b);
        await Create(a);
        var code = await Link(a);
        await Join(b, code);
        await Join(c, code);
        await Suspend(a);
        // O próximo na ordem assume, com outro link; o antigo morreu.
        var room = await Current(b);
        Assert.Equal((2, true), (Members(room), room.GetProperty("youAreHost").GetBoolean()));
        Assert.NotEqual(code, room.GetProperty("link").GetProperty("code").GetString());
        var fresh = room.GetProperty("link").GetProperty("code").GetString()!;
        await Preview(c, code, "404 NOT_FOUND");
        foreach (var (path, body) in new (string, object?)[]
        {
            ("", new { fillWithBots = false }), ("/join", new { code = fresh }), ("/join", new { code }), ("/preview", new { code = fresh }),
            ("/invites", new { friendId }), ("/options", new { fillWithBots = true }), ("/link", null), ("/link/cancel", null),
            ("/kick", new { memberId = Guid.NewGuid() }),
        })
            await Ok(a, Room + path, body, "403 SOCIAL_SUSPENDED");
        await Current(a, "404 NOT_FOUND");
        await Ok(a, Room + "/leave", null, "204");
        Assert.Empty(await Invites(a));
        await Ok(b, Room + "/invites", new { friendId }, "202");
        Assert.Equal(0, await Count("room_invites WHERE delivered"));

        await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.UserId}'");
        Assert.Equal(1, Members(await Current(c)));
        await Ok(b, Room, new { fillWithBots = false }, "401 UNAUTHORIZED");
    }

    [Theory(DisplayName = "INV-S09 convite cancelado depois de enfileirado não gera push")]
    [InlineData("suspend")]
    [InlineData("remove")]
    [InlineData("mute")]
    [InlineData("leave")]
    [InlineData("device")]
    public async Task INV_S09_Push(string how)
    {
        var (a, b, c) = (await Player(), await Player(), await Player());
        var friendId = await Friends(a, b);
        await Register(b, "aparelho");
        await Create(a);
        _s.Push.Before = async () =>
        {
            if (how == "suspend") await Suspend(a);
            if (how == "remove") await Ok(b, "/api/friends/remove", new { friendId }, "204");
            if (how == "mute") await Ok(b, "/api/me/push/invites", new { invitesEnabled = false, showNickname = true }, "204", HttpMethod.Put);
            if (how == "leave") await Ok(a, Room + "/leave", null, "204");
            if (how == "device") await Register(c, "aparelho");
        };
        await Invite(a, friendId);
        Assert.Null(await Text());
    }

    [Fact(DisplayName = "INV-S10 link: confirmação, nick e regras; errado, trocado, cancelado, vencido e bloqueado dão o mesmo 404")]
    public async Task INV_S10()
    {
        var (a, b) = (await Player(), await Player());
        await Create(a);
        var first = await Link(a);
        var nameless = await _s.App.GuestAsync();
        await Join(nameless, first, "409 NICKNAME_REQUIRED");
        await Ok(nameless, Room, new { fillWithBots = false }, "409 NICKNAME_REQUIRED");
        await _db.ExecAsync($"UPDATE users SET nickname = 'Semregra' WHERE id = '{nameless.UserId}'");
        await Join(nameless, first, "409 RULES_REQUIRED");
        await Preview(b, first);
        await Current(b, "404 NOT_FOUND"); // ver não entra

        var texts = new HashSet<string>();
        async Task Dead(Phone p, string code)
        {
            foreach (var path in new[] { "/preview", "/join" })
            {
                var r = await Call(p, Room + path, new { code });
                Assert.Equal("404 NOT_FOUND", r.Code);
                texts.Add(r.Text);
            }
        }
        await Dead(b, "AAAAAAAAAA");
        await Dead(b, "x");
        await Dead(b, (await Get(a, "/api/friends")).GetProperty("code").GetString()!); // código de amizade não abre sala
        var second = await Link(a);
        await Dead(b, first);
        await Ok(a, Room + "/link/cancel", null, "204");
        await Dead(b, second);

        var third = await Link(a);
        var blocked = await Player();
        await Ok(a, "/api/friends/blocks", new { friendId = await Friends(a, blocked) }, "204");
        await Dead(blocked, third);
        for (var i = 0; i < 5; i++) await Join(await Player(), third.ToLowerInvariant());
        await Join(b, third, "409 ROOM_FULL");
        await Dead(blocked, third); // o 404 vem antes da lotação
        await Dead(nameless, "AAAAAAAAAA");
        for (var i = 0; i < 7; i++)
        {
            Minutes(9);
            a = a with { Access = await Fresh(a) };
            b = b with { Access = await Fresh(b) };
            await Current(a);
        }
        await Dead(b, third);
        Assert.Equal(JsonValueKind.Null, (await Current(a)).GetProperty("link").ValueKind);
        Assert.Single(texts);
    }

    /// <summary>Um access novo para o relógio adiantado, sem girar o refresh (a janela dele usa a hora do banco).</summary>
    private Task<string> Fresh(Phone p)
    {
        var old = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(p.Access);
        var now = _s.Time.GetUtcNow().UtcDateTime;
        var key = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(AuthApp.JwtKey));
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(old.Issuer, old.Audiences.First(),
            old.Claims.Where(c => c.Type is not ("nbf" or "exp" or "iat" or "iss" or "aud")), now, now.AddMinutes(30),
            new(key, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256));
        return Task.FromResult(new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(token));
    }

    [Fact(DisplayName = "INV-S10 dez entradas ao mesmo tempo: nunca passam de 6 na sala")]
    public async Task INV_S10_Race()
    {
        var a = await Player();
        await Create(a);
        var code = await Link(a);
        var phones = new List<Phone>();
        for (var i = 0; i < 10; i++) phones.Add(await Player());
        var codes = await Task.WhenAll(phones.Select(async p => (await Call(p, Room + "/join", new { code })).Code));
        Assert.Equal(5, codes.Count(c => c == "200"));
        Assert.Equal(5, codes.Count(c => c == "409 ROOM_FULL"));
        Assert.Equal(6, Members(await Current(a)));
        Assert.Equal(30, await Count("room_encounters")); // 6 pessoas, dos dois lados
    }

    [Fact(DisplayName = "INV-S11 tirado não volta por link nem convite; mesmo aparelho não fica junto; mesma rede fica")]
    public async Task INV_S11()
    {
        var device = Accounts.NewDevice();
        var (a, b) = (await Player(device: device), await Player());
        var friendId = await Friends(a, b);
        var room = await Create(a);
        var code = await Link(a);
        await Ok(a, Room + "/kick", new { memberId = You(room) }, "404 NOT_FOUND"); // a si mesmo
        var idB = You(await Join(b, code)); // todos os testes saem do mesmo endereço
        await Ok(a, Room + "/kick", new { memberId = idB }, "204");
        await Ok(a, Room + "/kick", new { memberId = idB }, "404 NOT_FOUND");
        await Current(b, "404 NOT_FOUND");
        await Preview(b, code, "404 NOT_FOUND");
        await Join(b, code, "404 NOT_FOUND");
        await Join(b, await Link(a), "404 NOT_FOUND");
        await Invite(a, friendId);
        Assert.Empty(await Invites(b));

        var twin = await Player(device: device);
        var twinFriend = await Friends(a, twin);
        code = await Link(a);
        await Join(twin, code, "409 SAME_DEVICE");
        await Invite(a, twinFriend);
        await Accept(twin, await InviteId(twin), "409 SAME_DEVICE");

        // Entra por outro aparelho e depois volta pelo aparelho do anfitrião: sai da sala.
        var elsewhere = await _s.App.StoreAsync("gemeo");
        await Ok(elsewhere, "/api/me/nickname", new { nickname = "Gemeo", rulesAccepted = true }, method: HttpMethod.Put);
        await Join(elsewhere, code);
        var same = await _s.App.StoreAsync("gemeo", device);
        Assert.Equal(elsewhere.UserId, same.UserId);
        await Current(same, "404 NOT_FOUND");
        Assert.Equal(1, Members(await Current(a)));
    }

    [Fact(DisplayName = "Anfitrião sai: convites dele cancelados sem espera, a sala passa ao mais antigo com link novo, e a última saída a encerra")]
    public async Task Host_leaves()
    {
        var (a, b, c, d) = (await Player(), await Player(), await Player(), await Player());
        var friendId = await Friends(a, d);
        await Create(a);
        var code = await Link(a);
        await Join(b, code);
        await Join(c, code);
        await Invite(a, friendId);
        var id = await InviteId(d);
        await Ok(a, Room + "/leave", null, "204");
        Assert.Empty(await Invites(d));
        await Accept(d, id, "404 NOT_FOUND");
        await Join(d, code, "404 NOT_FOUND");
        var room = await Current(b);
        Assert.True(room.GetProperty("youAreHost").GetBoolean());
        Assert.False((await Current(c)).GetProperty("youAreHost").GetBoolean());
        await Join(d, room.GetProperty("link").GetProperty("code").GetString()!);
        await Ok(d, Room + "/leave", null, "204");

        await Create(a); // cancelar não abre espera
        await Invite(a, friendId);
        Assert.Single(await Invites(d));
        await Ok(b, Room + "/leave", null, "204");
        code = (await Current(c)).GetProperty("link").GetProperty("code").GetString()!;
        await Ok(c, Room + "/leave", null, "204");
        await Preview(d, code, "404 NOT_FOUND");
    }

    [Fact(DisplayName = "Dez minutos sem pedido: a pessoa sai, a vez de anfitrião passa, e a sala parada acaba")]
    public async Task Idle()
    {
        var (a, b) = (await Player(), await Player());
        await Create(a);
        await Join(b, await Link(a));
        Minutes(9);
        await Current(b);
        Minutes(1);
        var room = await Current(b);
        Assert.Equal((1, true), (Members(room), room.GetProperty("youAreHost").GetBoolean()));
        await Current(a, "404 NOT_FOUND");
        var code = room.GetProperty("link").GetProperty("code").GetString()!;
        Minutes(10);
        (a, b) = (a with { Access = await Fresh(a) }, b with { Access = await Fresh(b) });
        await Join(a, code, "404 NOT_FOUND");
        await Current(b, "404 NOT_FOUND");
    }

    [Fact(DisplayName = "Teto de encontros por dia; código testado demais dá 429")]
    public async Task Ceilings()
    {
        await Restart(("Rooms:EncountersPerDay", "2"), ("Rooms:CodesPerMinute", "6"));
        var (a, b) = (await Player(), await Player());
        for (var i = 0; i < 2; i++)
        {
            await Create(a);
            await Join(b, await Link(a));
            await Ok(b, Room + "/leave", null, "204");
            await Ok(a, Room + "/leave", null, "204");
        }
        await Create(a);
        var code = await Link(a);
        await Join(b, code, "429 RATE_LIMITED");
        Assert.Equal(1, Members(await Current(a)));
        for (var i = 0; i < 3; i++) await Preview(b, code); // preview e join somam
        await Preview(b, code, "429 RATE_LIMITED");
        await Join(b, code, "429 RATE_LIMITED");
    }

    // ------------------------------------------------------------------ push

    [Fact(DisplayName = "PUSH-01 texto com o nick lido no envio, genérico quando quem recebe escondeu ou não há nick")]
    public async Task PUSH_01_Text()
    {
        var (a, b) = (await Player("Antigo"), await Player());
        var friendId = await Friends(a, b);
        await Register(b, "token-b");
        Assert.Equal("""{"invitesEnabled":true,"showNickname":true}""", (await Get(b, "/api/me/push")).GetRawText());
        await Create(a);
        _s.Push.Before = () => _db.ExecAsync($"UPDATE users SET nickname = 'Corvo_Azul' WHERE id = '{a.UserId}'");
        await Invite(a, friendId);
        Assert.Equal("Corvo_Azul te chamou para jogar", await Text());
        var sent = _s.Push.Sent.Single();
        Assert.Equal((PushPlatform.Android, "token-b", PushEnvironment.Production), (sent.Device.Platform, sent.Device.Token, sent.Device.Environment));
        Assert.Equal(await InviteId(b), sent.Invite);
        Assert.Equal(_s.Time.GetUtcNow().AddMinutes(10).ToUnixTimeMilliseconds(), sent.Expires.ToUnixTimeMilliseconds());
        Assert.NotEqual((await Current(a)).GetProperty("roomId").GetGuid().ToString("N"), sent.Group);

        async Task<string> Again(int n)
        {
            await _db.ExecAsync("UPDATE room_invites SET outcome = 'canceled', closed_at = now() WHERE outcome IS NULL");
            await Invite(a, friendId);
            return await Text(n);
        }
        await Ok(b, "/api/me/push/invites", new { invitesEnabled = true, showNickname = false }, "204", HttpMethod.Put);
        Assert.Equal("Um amigo te chamou para jogar", await Again(2));
        await Ok(b, "/api/me/push/invites", new { invitesEnabled = true, showNickname = true }, "204", HttpMethod.Put);
        _s.Push.Before = () => _db.ExecAsync($"UPDATE users SET nickname = NULL WHERE id = '{a.UserId}'");
        Assert.Equal("Um amigo te chamou para jogar", await Again(3));
    }

    [Fact(DisplayName = "PUSH-05 ambiente e token validados, teto de 5, dono único, remove alheio não apaga e sai no prazo")]
    public async Task PUSH_05_Devices()
    {
        var (a, b) = (await Player(), await Player());
        var hex = new string('a', 64);
        foreach (var (platform, environment, token) in new[]
        {
            ("android", "sandbox", "t"), ("windows", "production", "t"), ("ios", "teste", hex), ("ios", "production", "curto"), ("ios", "production", hex + "a"),
            ("ios", "production", new string('z', 64)), ("android", "production", ""), ("android", "production", "com espaço"), ("android", "production", new string('t', 4097)),
        })
            await Register(a, token, "400 INVALID_REQUEST", platform, environment);
        Assert.Equal(0, await Count("push_devices"));
        await Register(a, hex, platform: "ios", environment: "sandbox");
        await Register(a, new string('t', 4096));
        for (var i = 0; i < 4; i++)
        {
            _s.Time.Advance(TimeSpan.FromSeconds(1));
            await Register(a, "t" + i);
        }
        Assert.Equal(5, await Count($"push_devices WHERE user_id = '{a.UserId}'"));
        Assert.Equal(4, await Count("push_devices WHERE token LIKE 't_'")); // os dois mais antigos disputavam a última vaga

        await Ok(b, "/api/me/push/remove", new { token = "t0" }, "204");
        Assert.Equal(1, await Count($"push_devices WHERE token = 't0' AND user_id = '{a.UserId}'"));
        await Register(b, "t0");
        Assert.Equal(1, await Count("push_devices WHERE token = 't0'"));
        Assert.Equal(1, await Count($"push_devices WHERE token = 't0' AND user_id = '{b.UserId}'"));
        await Ok(a, "/api/me/push/remove", new { token = "t0" }, "204");
        Assert.Equal(1, await Count("push_devices WHERE token = 't0'"));
        await Ok(b, "/api/me/push/remove", new { token = "t0" }, "204");
        Assert.Equal(0, await Count("push_devices WHERE token = 't0'"));

        await _db.ExecAsync("UPDATE push_devices SET last_used_at = now() - interval '61 days' WHERE token = 't1'");
        await _s.App.Services.GetRequiredService<AccountRetentionService>().RunOnceAsync();
        Assert.Equal(0, await Count("push_devices WHERE token = 't1'"));
        Assert.Equal(1, await Count("push_devices WHERE token = 't2'"));
    }

    [Theory(DisplayName = "PUSH-05 token recusado pela loja só apaga o registro usado no envio")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PUSH_05_Invalid(bool registeredAgain)
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Register(b, "aparelho");
        await Create(a);
        _s.Push.Result = PushResult.InvalidToken;
        _s.Push.Before = async () =>
        {
            if (!registeredAgain) return;
            _s.Time.Advance(TimeSpan.FromSeconds(1));
            await Register(b, "aparelho");
        };
        await Invite(a, friendId);
        await Text();
        if (registeredAgain) await Task.Delay(500);
        else
            for (var i = 0; i < 200 && await Count("push_devices") > 0; i++) await Task.Delay(25);
        Assert.Equal(registeredAgain ? 1 : 0, await Count("push_devices"));
    }

    [Fact(DisplayName = "PUSH-05 o aparelho sai quando a sessão dele termina: troca de conta, reuso de refresh; sessão encerrada não registra")]
    public async Task PUSH_05_Session()
    {
        var saved = await _s.App.StoreAsync("dona");
        var phone = await _s.App.GuestAsync();
        await Register(phone, "celular");
        await Register(saved, "tablet");
        var conflict = await phone.LinkAsync(FakeStores.GoogleProof("dona"));
        Assert.Equal("409 LINK_CONFLICT", conflict.Code());
        var moved = await phone.Http.PostAsync("/api/auth/switch", new { ticket = conflict.Body.GetProperty("ticket").GetString(), refreshToken = phone.Refresh }, phone.Access);
        Assert.Equal("200", moved.Code());
        Assert.Equal(0, await Count("push_devices WHERE token = 'celular'"));
        Assert.Equal(1, await Count("push_devices WHERE token = 'tablet'"));
        await Register(phone, "celular", "401 UNAUTHORIZED"); // o JWT da sessão encerrada ainda vale alguns minutos
        await Register(Accounts.PhoneOf(phone.Http, phone.DeviceId, moved.Body), "celular");
        Assert.Equal(2, await Count($"push_devices WHERE user_id = '{saved.UserId}'"));

        Assert.Equal("200", (await saved.RefreshAsync()).Code());
        Assert.Equal(2, await Count($"push_devices WHERE user_id = '{saved.UserId}'")); // girar a chave não tira
        await _db.ExecAsync("UPDATE refresh_tokens SET revoked_at = now() - interval '2 minutes' WHERE revoked_reason = 'rotated'");
        Assert.Equal("401 INVALID_REFRESH", (await saved.RefreshAsync()).Code());
        Assert.Equal(0, await Count("push_devices"));
    }

    // ------------------------------------------------------------------ guarda

    [Theory(DisplayName = "Exclusão apaga encontros, convites, silêncio, preferências e aparelhos, também com a sala desligada")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deletion(bool rooms)
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Create(b);
        await Ok(b, Room + "/leave", null, "204");
        Assert.Equal(1, await Count($"room_quotas WHERE user_id = '{b.UserId}'"));
        await Create(a);
        await Invite(a, friendId);
        await Accept(b, await InviteId(b));
        await Ok(a, "/api/friends/mute", new { friendId, muted = true }, "204");
        await Ok(b, "/api/friends/mute", new { friendId, muted = true }, "204");
        await Ok(b, "/api/me/push/invites", new { invitesEnabled = false, showNickname = false }, "204", HttpMethod.Put);
        await Register(b, "aparelho");
        if (!rooms) await Restart(("Rooms:Enabled", "false"));
        Assert.Equal("200", (await _s.App.CreateClient().PostAsync("/api/me/delete", new { refreshToken = b.Refresh, confirm = "EXCLUIR" }, b.Access)).Code());
        foreach (var table in new[] { $"room_quotas WHERE user_id = '{b.UserId}'", "room_encounters", "room_invites", "social_mutes", "push_preferences", "push_devices" })
            Assert.True(await Count(table) == 0, table);
        if (rooms) Assert.Equal(1, Members(await Current(a)));
    }

    [Fact(DisplayName = "Limpeza diária: encontro vencido e convite de mais de 24 h saem em lotes; o resto fica")]
    public async Task Retention()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Create(a);
        await Invite(a, friendId);
        await Accept(b, await InviteId(b));
        await Invite(a, friendId);
        await _db.ExecAsync($"""
            UPDATE room_encounters SET expires_at = now() WHERE owner = '{a.UserId}';
            UPDATE room_invites SET created_at = now() - interval '25 hours' WHERE outcome = 'accepted';
            UPDATE room_quotas SET since = now() - interval '25 hours'
            """);
        await _s.App.Services.GetRequiredService<AccountRetentionService>().RunOnceAsync();
        Assert.Equal(1, await Count("room_encounters"));
        Assert.Equal(1, await Count("room_invites"));
        Assert.Equal(0, await Count("room_quotas"));
    }

    [Fact(DisplayName = "PUSH-04 nenhum log leva nick, código, token ou id de sala, convite ou membro")]
    public async Task Logs()
    {
        var (a, b) = (await Player("Zebrado_Um"), await Player("Zebrado_Dois"));
        var friendId = await Friends(a, b);
        await Register(b, "token-zebrado");
        var room = await Create(a);
        var code = await Link(a);
        await Preview(b, code);
        await Invite(a, friendId);
        await Text();
        var invite = await InviteId(b);
        var memberId = You(await Accept(b, invite));
        await Ok(a, "/api/friends/reports", new { memberId, reason = "other" }, "204");
        await Ok(a, Room + "/kick", new { memberId }, "204");
        await Join(b, code, "404 NOT_FOUND");
        _s.Push.Before = () => throw new InvalidOperationException("token-zebrado Zebrado_Um");
        await _db.ExecAsync("UPDATE room_invites SET created_at = now() - interval '2 days'");
        await Ok(a, Room + "/leave", null, "204");
        await Create(a);
        await Invite(a, friendId);
        Assert.True(await Until(() => _s.Base.Logs.Any(l => l.Contains(" 4751 "))));
        var log = string.Join('\n', _s.Base.Logs);
        foreach (var secret in new[] { "zebrado", code, room.GetProperty("roomId").GetString()!, invite.ToString(), memberId.ToString(), friendId.ToString() })
            Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase);
    }
}
