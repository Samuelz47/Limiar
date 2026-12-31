using Limiar.Server.Tests.Auth;
using Limiar.Server.Tests.Persistence;
using Npgsql;

namespace Limiar.Server.Tests.Api;

/// <summary>Achados da revisão do Security na S1-T12 (SEC-S1-80 a 88).</summary>
public sealed partial class RoomTests
{
    private const string Rules = "/api/me/nickname";

    /// <summary>Uma conta de loja com sessão em dois aparelhos; devolve a do primeiro e a do segundo.</summary>
    private async Task<(Phone First, Phone Second)> TwoDevices(string player, string first, string second)
    {
        var a = await _s.App.StoreAsync(player, first);
        await Ok(a, Rules, new { nickname = "Dupla", rulesAccepted = true }, method: HttpMethod.Put);
        var b = await _s.App.StoreAsync(player, second);
        Assert.Equal(a.UserId, b.UserId);
        return (a, b);
    }

    /// <summary>Outra transação segura as linhas; <paramref name="during"/> roda com o SQL feito e ainda não confirmado.</summary>
    private async Task<T> Holding<T>(string sql, Func<Task<T>> start, Func<Task> during)
    {
        await using var conn = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand(sql, conn, tx)) await cmd.ExecuteNonQueryAsync();
        var work = Task.Run(start);
        for (var i = 0; i < 200 && await Waiting() == 0; i++) await Task.Delay(10);
        Assert.True(await Waiting() > 0, "ninguém esperou a trava");
        await during();
        await tx.CommitAsync();
        return await work;
    }

    private Task<long> Waiting() => Count("pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'");

    [Theory(DisplayName = "SEC-S1-80 mesmo aparelho pelo cadastro ou por sessão viva, nos dois sentidos")]
    [InlineData("signup", true)]
    [InlineData("signup", false)]
    [InlineData("session", true)]
    [InlineData("session", false)]
    public async Task SEC_S1_80(string shared, bool twinEnters)
    {
        var (device, other) = (Accounts.NewDevice(), Accounts.NewDevice());
        var single = await Player(device: device);
        Phone twin;
        if (shared == "signup")
        {
            (_, twin) = await TwoDevices("dupla", device, other);
            // Só o cadastro liga a conta ao aparelho: a sessão que ela tinha nele acabou.
            await _db.ExecAsync($"""
                UPDATE refresh_tokens t SET revoked_at = now(), revoked_reason = 'ended' FROM users u
                 WHERE u.id = t.user_id AND u.id = '{twin.UserId}' AND t.device_hash = u.device_hash
                """);
        }
        else (twin, _) = await TwoDevices("dupla", other, device);

        var (host, guest) = twinEnters ? (single, twin) : (twin, single);
        await Create(host);
        await Join(guest, await Link(host), "409 SAME_DEVICE");
        Assert.Equal(1, Members(await Current(host)));
        await Current(guest, "404 NOT_FOUND");
    }

    [Fact(DisplayName = "SEC-S1-80 passaram a dividir aparelho já na sala: sai quem chegou depois, leia quem ler")]
    public async Task SEC_S1_80_Later()
    {
        var device = Accounts.NewDevice();
        var host = await Player(device: device);
        var twin = await _s.App.StoreAsync("depois");
        await Ok(twin, Rules, new { nickname = "Depois", rulesAccepted = true }, method: HttpMethod.Put);
        await Create(host);
        await Join(twin, await Link(host));
        await _s.App.StoreAsync("depois", device); // entrou na conta pelo aparelho do anfitrião, sem abrir a sala
        Assert.Equal(1, Members(await Current(host)));
        await Current(twin, "404 NOT_FOUND");
    }

    [Theory(DisplayName = "SEC-S1-81 quem deixa de valer durante uma entrada sai antes dela; se era o anfitrião, o link antigo morre")]
    [InlineData("suspend", true)]
    [InlineData("suspend", false)]
    [InlineData("ban", true)]
    [InlineData("ban", false)]
    [InlineData("delete", true)]
    [InlineData("delete", false)]
    public async Task SEC_S1_81(string how, bool isHost)
    {
        var (host, member, late) = (await Player("Dono"), await Player("Membro"), await Player("Chega"));
        await Create(host);
        var code = await Link(host);
        await Join(member, code);
        var (gone, stays) = isHost ? (host, member) : (member, host);
        var sql = how switch
        {
            "suspend" => $"UPDATE users SET social_suspended_until = 'infinity' WHERE id = '{gone.UserId}'",
            "ban" => $"UPDATE users SET status = 'banned' WHERE id = '{gone.UserId}'",
            _ => $"""
                UPDATE users SET status = 'deleting', deletion_requested_at = now() WHERE id = '{gone.UserId}';
                SELECT limiar_finalize_deletion('{gone.UserId}')
                """,
        };
        var entry = await Holding(sql, () => Call(late, Room + "/join", new { code }), () => Task.CompletedTask);
        Assert.Equal(isHost ? "404 NOT_FOUND" : "200", entry.Code);
        Assert.DoesNotContain(isHost ? "Dono" : "Membro", entry.Text);
        Assert.Equal(0, await Count($"room_encounters WHERE owner = '{late.UserId}' AND peer = '{gone.UserId}' OR owner = '{gone.UserId}' AND peer = '{late.UserId}'"));

        var room = await Current(stays);
        Assert.Equal(isHost ? 1 : 2, Members(room));
        Assert.True(room.GetProperty("youAreHost").GetBoolean());
        var now = room.GetProperty("link").GetProperty("code").GetString()!;
        Assert.Equal(isHost, now != code);
        if (isHost) Assert.Equal(2, Members(await Join(late, now)));
    }

    [Fact(DisplayName = "SEC-S1-81 anfitrião sozinho e suspenso durante a entrada: a sala acaba")]
    public async Task SEC_S1_81_Alone()
    {
        var (host, late) = (await Player(), await Player());
        await Create(host);
        var code = await Link(host);
        var entry = await Holding($"UPDATE users SET social_suspended_until = 'infinity' WHERE id = '{host.UserId}'",
            () => Call(late, Room + "/join", new { code }), () => Task.CompletedTask);
        Assert.Equal("404 NOT_FOUND", entry.Code);
        Assert.Equal(0, await Count("room_encounters"));
        await Create(late); // a vaga de quem tentou entrar não ficou presa
    }

    [Fact(DisplayName = "SEC-S1-82 uma sala presa no banco não atrasa as outras, desiste em 2 s e volta a funcionar")]
    public async Task SEC_S1_82()
    {
        var (a, b, c, d) = (await Player(), await Player(), await Player(), await Player());
        var friendId = await Friends(c, d);
        await Create(a);
        var code = await Link(a);
        await Create(c);
        await Register(d, "aparelho-d");
        var entry = await Holding($"UPDATE users SET nickname = nickname WHERE id = '{a.UserId}'",
            () => Call(b, Room + "/join", new { code }), async () =>
            {
                async Task<bool> Quick(Task work) => await Task.WhenAny(work, Task.Delay(1000)) == work;
                Assert.True(await Quick(Current(c)), "ler outra sala esperou");
                Assert.True(await Quick(Invite(c, friendId)), "convidar em outra sala esperou");
                Assert.True(await Quick(Text()), "a notificação esperou");
            });
        Assert.Equal("200", entry.Code);

        // Presa além do prazo: responde sem mudar nada.
        var e = await Player();
        var stuck = await Holding($"UPDATE users SET nickname = nickname WHERE id = '{a.UserId}'",
            () => Call(e, Room + "/join", new { code }), () => Task.Delay(2500));
        Assert.Equal("503 ROOM_BUSY", stuck.Code);
        Assert.Equal(2, Members(await Current(a)));
        Assert.Equal(3, Members(await Join(e, code)));
    }

    [Fact(DisplayName = "SEC-S1-82 entradas cruzadas não travam, e ninguém fica em duas salas")]
    public async Task SEC_S1_82_Cross()
    {
        for (var round = 0; round < 6; round++)
        {
            var (a, b, c) = (await Player(), await Player(), await Player());
            await Create(a);
            await Create(b);
            var (x, y) = (await Link(a), await Link(b));
            var calls = new[]
            {
                Call(a, Room + "/join", new { code = y }), Call(b, Room + "/join", new { code = x }),
                Call(c, Room + "/join", new { code = x }), Call(c, Room + "/join", new { code = y }), Call(c, Room, new { fillWithBots = false }),
                Call(a, Room + "/current", null, HttpMethod.Get), Call(b, Room + "/current", null, HttpMethod.Get),
            };
            var all = Task.WhenAll(calls);
            Assert.True(await Task.WhenAny(all, Task.Delay(15_000)) == all, "impasse");
            var codes = (await all).Select(r => r.Code).ToArray();
            Assert.Equal(["409 ALREADY_IN_ROOM", "409 ALREADY_IN_ROOM"], codes[..2]);
            Assert.Single(codes[2..5], s => s is "200" or "201");
            Assert.Equal(2, codes[2..5].Count(s => s == "409 ALREADY_IN_ROOM"));
            var mine = You(await Current(c));
            var seen = 0;
            foreach (var p in new[] { a, b, c })
                if ((await Current(p)).GetProperty("members").EnumerateArray().Any(m => m.GetProperty("memberId").GetGuid() == mine)) seen++;
            Assert.InRange(seen, 1, 2); // só na sala dela: sozinha, ou com um dos anfitriões
        }
    }

    [Fact(DisplayName = "SEC-S1-88 push desligado: o convite chega ao app e nada é enfileirado")]
    public async Task Push_off()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Register(b, "aparelho");
        await Create(a);
        _s.Push.Enabled = false;
        await Invite(a, friendId);
        Assert.Single(await Invites(b));
        await Task.Delay(300);
        Assert.Empty(_s.Push.Sent);
    }

    [Fact(DisplayName = "SEC-S1-83 quem divide aparelho com alguém que o bloqueou recebe o 404 de código inválido, sem SAME_DEVICE")]
    public async Task SEC_S1_83()
    {
        var device = Accounts.NewDevice();
        var (host, victim) = (await Player(), await Player(device: device));
        var (prober, sibling) = (await Player(device: device), await Player(device: device));
        var hostFriend = await Friends(host, prober);
        await Ok(victim, "/api/friends/blocks", new { friendId = await Friends(victim, prober) }, "204");
        await Create(host);
        var code = await Link(host);
        await Preview(prober, code); // sem essa pessoa na sala, o link abre
        await Join(victim, code);
        await Invite(host, hostFriend);
        var version = Version(await Current(host));

        var wrong = await Call(prober, Room + "/join", new { code = "AAAAAAAAAA" });
        foreach (var r in new[]
        {
            await Call(prober, Room + "/join", new { code }), await Call(prober, Room + "/join", new { code, confirmBlocked = true }),
            await Call(prober, Room + "/preview", new { code }), await Call(prober, "/api/invites/accept", new { inviteId = await InviteId(prober) }),
        })
            Assert.Equal((wrong.Code, wrong.Text), (r.Code, r.Text));
        Assert.Equal(version, Version(await Current(host)));
        await Join(sibling, code, "409 SAME_DEVICE"); // sem bloqueio, a resposta útil continua
    }

    [Fact(DisplayName = "SEC-S1-84 conta não ativa não recusa convite nem apaga aparelho")]
    public async Task SEC_S1_84()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Register(b, "aparelho");
        await Create(a);
        await Invite(a, friendId);
        var inviteId = await InviteId(b);
        await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.UserId}'");
        await Ok(b, "/api/invites/decline", new { inviteId }, "401 UNAUTHORIZED");
        await Ok(b, "/api/me/push/remove", new { token = "aparelho" }, "401 UNAUTHORIZED");
        Assert.Equal(1, await Count("room_invites WHERE outcome IS NULL"));
        Assert.Equal(1, await Count("push_devices"));
    }

    [Fact(DisplayName = "SEC-S1-84 recusar espera a conta travada, e recusar e aceitar juntos têm um só desfecho")]
    public async Task SEC_S1_84_Race()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        await Create(a);
        await Invite(a, friendId);
        var first = await InviteId(b);
        var banned = await Holding($"UPDATE users SET status = 'banned' WHERE id = '{b.UserId}'",
            () => Call(b, "/api/invites/decline", new { inviteId = first }), () => Task.CompletedTask);
        Assert.Equal("401 UNAUTHORIZED", banned.Code);
        Assert.Equal(0, await Count("room_invites WHERE outcome = 'declined'"));

        for (var round = 0; round < 8; round++)
        {
            var (h, g) = (await Player(), await Player());
            var f = await Friends(h, g);
            await Create(h);
            await Invite(h, f);
            var inviteId = await InviteId(g);
            var accept = Call(g, "/api/invites/accept", new { inviteId });
            await Task.WhenAll(accept, Call(g, "/api/invites/decline", new { inviteId }));
            var entered = (await accept).Code == "200";
            Assert.Equal(entered ? "accepted" : "declined", await ScalarText($"SELECT outcome FROM room_invites WHERE id = '{inviteId}'"));
            Assert.Equal(entered ? 2 : 1, Members(await Current(h)));
        }
    }

    [Fact(DisplayName = "SEC-S1-85 visita não gasta a cota de encontros de quem já estava na sala")]
    public async Task SEC_S1_85_Visitors()
    {
        await Restart(("Rooms:EncountersPerDay", "2"));
        var (victim, friend) = (await Player(), await Player());
        await Create(victim);
        var code = await Link(victim);
        for (var i = 0; i < 3; i++)
        {
            var visitor = await Player();
            await Join(visitor, code);
            await Ok(visitor, Room + "/leave", null, "204");
        }
        await Ok(victim, Room + "/leave", null, "204");
        await Create(friend);
        await Join(victim, await Link(friend));
    }

    [Fact(DisplayName = "SEC-S1-85 tetos de salas na api e de pessoas por sala")]
    public async Task SEC_S1_85_Memory()
    {
        await Restart(("Rooms:MaxRooms", "2"), ("Rooms:PeoplePerRoom", "3"));
        var (a, b, c) = (await Player(), await Player(), await Player());
        await Create(a);
        await Create(b);
        await Ok(c, Room, new { fillWithBots = false }, "503 ROOMS_FULL");
        await Ok(b, Room + "/leave", null, "204");

        var code = await Link(a);
        await Join(c, code);
        var kicked = await Player();
        await Ok(a, Room + "/kick", new { memberId = You(await Join(kicked, code)) }, "204");
        await Ok(c, Room + "/leave", null, "204");
        await Join(b, code, "409 ROOM_FULL"); // seria a quarta pessoa diferente
        await Join(c, code); // quem já esteve volta
        await Join(kicked, code, "404 NOT_FOUND");
        await Create(b);
        Minutes(11); // as duas paradas saem para dar lugar
        var late = await Player();
        await Create(late with { Access = await Fresh(late) });
    }

    [Fact(DisplayName = "SEC-S1-85 salas e links por dia ficam no banco: reiniciar não zera, 24 h depois zera")]
    public async Task SEC_S1_85_Daily()
    {
        (string, string)[] limits = [("Rooms:RoomsPerDay", "2"), ("Rooms:LinksPerDay", "2")];
        await Restart(limits);
        var a = await Player();
        await Create(a);
        await Link(a);
        await Link(a);
        await Ok(a, Room + "/link", null, "429 RATE_LIMITED");
        await Ok(a, Room + "/leave", null, "204");
        await Restart(limits);
        await Create(a);
        await Ok(a, Room + "/link", null, "429 RATE_LIMITED");
        await Ok(a, Room + "/leave", null, "204");
        await Ok(a, Room, new { fillWithBots = false }, "429 RATE_LIMITED");
        await _db.ExecAsync("UPDATE room_quotas SET since = since - interval '24 hours'");
        await Create(a);
        await Link(a);
        Assert.Equal(1, await Count($"room_quotas WHERE user_id = '{a.UserId}' AND rooms = 1 AND links = 1"));
    }

    [Fact(DisplayName = "SEC-S1-88 convite de anfitrião parado some mesmo com outra pessoa ativa na sala")]
    public async Task SEC_S1_88_Idle_host()
    {
        await Restart(("Rooms:IdleMinutes", "5"));
        var (a, b, c) = (await Player(), await Player(), await Player());
        var friendId = await Friends(a, c);
        await Create(a);
        await Join(b, await Link(a));
        await Invite(a, friendId);
        Minutes(4);
        await Current(b);
        Assert.Single(await Invites(c));
        Minutes(2);
        Assert.Empty(await Invites(c));
    }
}
