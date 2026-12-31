using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Limiar.Server.Auth;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Limiar.Server.Tests.Api;

/// <summary>SOC-04 (concorrência) a SOC-22 (03 §3.10.9), com o papel <c>limiar_app</c> no banco.</summary>
public sealed partial class SocialTests
{
    private const string Pending = """{"status":"pending"}""";

    private Task<long> Count(string from) => _db.ScalarAsync("SELECT count(*) FROM " + from);

    private static async Task<(string Code, string Body)> Call(Phone p, string path, object? body)
    {
        var r = await p.Http.PostAsync(Root + "/" + path, body, p.Access);
        return (r.Code(), r.Body.ValueKind == JsonValueKind.Undefined ? "" : r.Body.GetRawText());
    }

    private static async Task<HttpResponseMessage> Raw(Phone p, HttpMethod method, string path, string? json = null, string charset = "utf-8")
    {
        var req = new HttpRequestMessage(method, path);
        if (json != null)
        {
            req.Content = new StringContent(json, Encoding.UTF8);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = charset };
        }
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.Access);
        return await p.Http.SendAsync(req);
    }

    private static async Task<(string Code, string Body)> Put(Phone p, object body)
    {
        using var res = await Raw(p, HttpMethod.Put, "/api/me/nickname", JsonSerializer.Serialize(body));
        var text = await res.Content.ReadAsStringAsync();
        var json = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        return ((res.StatusCode, json).Code(), text);
    }

    private static string[] Fields(JsonElement e) => [.. e.EnumerateObject().Select(x => x.Name)];

    [Fact(DisplayName = "SOC-04 pedido cruzado e aceite duplo ao mesmo tempo dão uma amizade")]
    public async Task SOC_04_Concurrent()
    {
        for (var round = 0; round < 5; round++)
        {
            var (a, b) = (await Player(), await Player());
            var (codeA, codeB) = (await Code(a), await Code(b));
            var crossed = await Task.WhenAll(Call(a, "requests", new { code = codeB }), Call(b, "requests", new { code = codeA }));
            Assert.Equal(["200", "202"], crossed.Select(x => x.Code).Order());
            Assert.Single(await Items(a, "friends"));
            Assert.Empty(await Items(a, "outgoing"));
            Assert.Empty(await Items(b, "outgoing"));

            var (c, d) = (await Player(), await Player());
            var requestId = await Send(c, d);
            var accepted = await Task.WhenAll(Call(d, "requests/accept", new { requestId }), Call(d, "requests/accept", new { requestId }));
            Assert.Equal(["200", "404 NOT_FOUND"], accepted.Select(x => x.Code).Order());
            Assert.Single(await Items(c, "friends"));
        }
        Assert.Equal(10, await Count("friendships"));
        Assert.Equal(0, await Count("friend_requests"));
    }

    [Fact(DisplayName = "SOC-05 quem foi bloqueado recebe a mesma resposta no POST e no GET")]
    public async Task SOC_05_Blocked()
    {
        var (a, b, normal) = (await Player(), await Player(), await Player());
        var friendId = await Friends(b, a);
        await Post(b, "blocks", new { friendId });
        var blocked = await Call(a, "requests", new { code = await Code(b) });
        var plain = await Call(a, "requests", new { code = await Code(normal) });
        Assert.Equal(("202", Pending), blocked);
        Assert.Equal(blocked, plain);
        Assert.Equal(blocked, await Call(a, "requests", new { code = await Code(b) })); // repetir não cria outro
        var outgoing = await Items(a, "outgoing");
        Assert.Equal(2, outgoing.Length);
        Assert.All(outgoing, x => Assert.Equal(["requestId", "createdAt", "expiresAt"], Fields(x)));
        Assert.Empty(await Items(a, "friends"));
        Assert.Empty(await Items(b, "incoming"));
        await Post(b, "requests", new { code = await Code(a) }, "409 BLOCKED_BY_YOU");

        // O pedido que o bloqueado já tinha enviado segue visível para ele.
        var (c, d) = (await Player(), await Player());
        var requestId = await Send(c, d);
        await Post(d, "blocks", new { requestId });
        Assert.Equal(requestId, await Id(c, "outgoing"));
        Assert.Empty(await Items(d, "incoming"));
    }

    [Fact(DisplayName = "SOC-06 nenhuma resposta leva userId nem display_name de outra conta; id alheio é o mesmo 404")]
    public async Task SOC_06_NoIdentity()
    {
        var (a, b, c) = (await Player("Alfa"), await Player("Bravo"), await Player("Charlie"));
        var names = new Dictionary<Phone, string>();
        foreach (var p in new[] { a, b, c })
            names[p] = (await p.Http.GetAsync("/api/me", p.Access)).Body.GetProperty("displayName").GetString()!;
        var (d, e) = (await Player("Delta"), await Player("Echo"));
        var friendId = await Friends(a, b);
        var requestId = await Send(c, a);
        await Post(a, "blocks", new { friendId = await Friends(a, d) });
        await Send(a, e);

        var bodies = new List<(Phone Owner, string Text)>();
        foreach (var p in new[] { a, b, c, d, e }) bodies.Add((p, (await List(p)).GetRawText()));
        foreach (var (owner, text) in bodies)
            foreach (var other in new[] { a, b, c, d, e }.Where(x => x != owner))
            {
                Assert.DoesNotContain(other.UserId, text, StringComparison.OrdinalIgnoreCase);
                if (names.TryGetValue(other, out var name)) Assert.DoesNotContain(name, text);
            }

        var blockId = await Id(a, "blocked");
        var none = await Call(e, "remove", new { friendId = Guid.NewGuid() });
        Assert.Equal("404 NOT_FOUND", none.Code);
        foreach (var (path, body) in new (string, object)[]
        {
            ("remove", new { friendId }), ("blocks", new { friendId }), ("blocks", new { requestId }),
            ("blocks/remove", new { blockId }), ("requests/accept", new { requestId }), ("requests/decline", new { requestId }),
            ("requests/cancel", new { requestId }), ("reports", new { friendId, reason = "other" }),
            ("reports", new { requestId, reason = "other" }), ("reports", new { blockId, reason = "other" }),
        })
            Assert.Equal(none, await Call(e, path, body));
        // O userId de alguém não vale como id de relação.
        Assert.Equal(none, await Call(e, "remove", new { friendId = Guid.Parse(a.UserId) }));
        Assert.Equal(0, await Count("social_reports"));

        foreach (var json in new[] { "{}", $$"""{"friendId":"{{friendId}}","extra":"1"}""", """{"friendId":7}""", """{"friendId":"x"}""" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Raw(a, HttpMethod.Post, Root + "/remove", json)).StatusCode);
        var bad = await Raw(a, HttpMethod.Post, Root + "/remove", $$"""{"friendId":"{{friendId}}"}""", "utf-16");
        Assert.InRange((int)bad.StatusCode, 400, 499);
        Assert.Single(await Items(a, "friends"));
    }

    [Fact(DisplayName = "SOC-07 tetos: o meu aparece, o do outro não vaza")]
    public async Task SOC_07_Caps()
    {
        await _app.DisposeAsync();
        _app = App(("Friends", "2"), ("Outgoing", "2"), ("Incoming", "1"), ("Blocks", "1"));
        var (a, b, c, d) = (await Player(), await Player(), await Player(), await Player());

        // Teto de recebidos do outro: resposta igual, pedido oculto.
        await Send(a, d);
        Assert.Equal(("202", Pending), await Call(b, "requests", new { code = await Code(d) }));
        Assert.Single(await Items(d, "incoming"));
        Assert.Single(await Items(b, "outgoing"));

        // Meu teto de enviados.
        await Post(b, "requests", new { code = await Code(c) }, "202");
        await Post(b, "requests", new { code = await Code(a) }, "409 FRIENDS_FULL");

        // Teto de amigos do outro (cheio): mesma resposta.
        var (full, x, y) = (await Player(), await Player(), await Player());
        await Friends(full, x);
        await Friends(full, y);
        var late = await Player();
        Assert.Equal(("202", Pending), await Call(late, "requests", new { code = await Code(full) }));
        Assert.Empty(await Items(full, "incoming"));
        await Post(full, "requests", new { code = await Code(late) }, "409 FRIENDS_FULL");

        // Bloqueios.
        var ids = await Items(full, "friends");
        await Post(full, "blocks", new { friendId = ids[0].GetProperty("friendId").GetGuid() });
        await Post(full, "blocks", new { friendId = ids[1].GetProperty("friendId").GetGuid() }, "409 FRIENDS_FULL");
        Assert.Single(await Items(full, "friends"));
    }

    [Theory(DisplayName = "SOC-07 taxa por conta e por rede")]
    [InlineData("RequestsPerMinute")]
    [InlineData("SendsPerMinute")]
    [InlineData("SendsPerIpPerMinute")]
    public async Task SOC_07_Rate(string key)
    {
        await _app.DisposeAsync();
        _app = App((key, "2"));
        var (a, b) = (await _app.GuestAsync(), await _app.GuestAsync());
        var send = new { code = "0000000000" };
        for (var i = 0; i < 2; i++) Assert.StartsWith("409", (await Call(a, "requests", send)).Code);
        Assert.Equal("429 RATE_LIMITED", (await Call(a, "requests", send)).Code);
        // Só o balde de rede é comum às duas contas.
        Assert.Equal(key == "SendsPerIpPerMinute" ? "429 RATE_LIMITED" : "409 NICKNAME_REQUIRED", (await Call(b, "requests", send)).Code);
    }

    [Theory(DisplayName = "SOC-08 conta suspensa, saindo ou excluída some e não age")]
    [InlineData("status = 'banned'")]
    [InlineData("status = 'deleting', deletion_requested_at = now(), deletion_source = 'app'")]
    [InlineData("delete")]
    public async Task SOC_08_Inactive(string change)
    {
        var (a, friend, asker, blocked, target) = (await Player(), await Player("Bravo"), await Player(), await Player(), await Player());
        await Friends(a, friend);
        var requestId = await Send(asker, a);
        var (ca, cf) = (await Code(a), await Code(friend));
        await Post(a, "blocks", new { friendId = await Friends(a, blocked) });
        var outRequest = await Send(target, friend);

        foreach (var p in new[] { friend, asker, blocked })
            if (change == "delete") Assert.Equal("200", (await p.DeleteAsync()).Code());
            else await _db.ExecAsync($"UPDATE users SET {change} WHERE id = '{p.UserId}'");

        Assert.Empty(await Items(a, "friends"));
        Assert.Empty(await Items(a, "incoming"));
        Assert.Empty(await Items(a, "blocked"));
        await Post(a, "requests/accept", new { requestId }, "404 NOT_FOUND");
        foreach (var (path, body) in new (string, object)[] { ("requests", new { code = ca }), ("code/rotate", null!), ("requests/cancel", new { requestId = outRequest }) })
            Assert.StartsWith("401", (await Call(friend, path, body)).Code);
        Assert.StartsWith("401", (await friend.Http.GetAsync(Root, friend.Access)).Code());
        Assert.StartsWith("401", (await Put(friend, new { nickname = "Novo" })).Code);
        // Suspenso ou saindo responde como qualquer um; só o código de conta excluída não é de ninguém.
        var sent = await Call(await Player(), "requests", new { code = cf });
        Assert.Equal(change == "delete" ? "404 FRIEND_CODE_INVALID" : "202", sent.Code);
        Assert.Equal(outRequest, await Id(target, "outgoing")); // o enviado continua até o prazo
    }

    [Fact(DisplayName = "SOC-08 pedido a conta suspensa guarda o destinatário, e a limpeza do par o acha")]
    public async Task SOC_08_Request_to_suspended()
    {
        var (a, b, c) = (await Player(), await Player(), await Player());
        var codes = (await Code(b), await Code(c));
        await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id IN ('{b.UserId}', '{c.UserId}')");
        foreach (var code in new[] { codes.Item1, codes.Item2 })
            Assert.Equal(("202", Pending), await Call(a, "requests", new { code }));
        Assert.Equal(2, await Count("friend_requests WHERE recipient IS NOT NULL AND hidden"));
        Assert.Equal(0, await Count("social_history"));

        await _db.ExecAsync($"UPDATE users SET status = 'active' WHERE id IN ('{b.UserId}', '{c.UserId}')");
        Assert.Empty(await Items(b, "incoming"));
        await Friends(b, a);
        Assert.Single(await Items(a, "outgoing")); // o pedido a b saiu com a amizade
        Assert.Equal("200", (await c.DeleteAsync()).Code());
        Assert.Equal(1, await Count("friend_requests WHERE recipient IS NULL AND hidden"));
        Assert.Single(await Items(a, "outgoing")); // o de c fica para quem pediu, sem apontar a conta
    }

    [Theory(DisplayName = "SOC-04 a denúncia guarda o nick anterior só enquanto ele vale")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SOC_04_Report_previous(bool valid)
    {
        var (a, b) = (await Player(), await Player("Antigo"));
        var friendId = await Friends(a, b);
        await _db.ExecAsync($"UPDATE users SET nickname_next_change_at = NULL WHERE id = '{b.UserId}'");
        await Nick(b, new { nickname = "Recente" });
        if (!valid) await _db.ExecAsync($"UPDATE users SET previous_nickname_until = now() - interval '1 minute' WHERE id = '{b.UserId}'");
        await Post(a, "blocks", new { friendId, report = "offensive_name" });
        Assert.Equal(1, await Count("social_reports WHERE nickname = 'Recente' AND previous_nickname "
            + (valid ? "= 'Antigo'" : "IS NULL")));
        Assert.Equal("200", (await b.DeleteAsync()).Code());
        Assert.Equal(1, await Count("social_reports WHERE nickname IS NULL AND previous_nickname IS NULL"));
    }

    [Fact(DisplayName = "SOC-19 pedir e cancelar em série: acima do teto do par em 24 h nada aparece, com a mesma resposta")]
    public async Task SOC_19_Pair_cap()
    {
        var (a, b, other) = (await Player(), await Player(), await Player());
        for (var i = 0; i < 5; i++)
        {
            // Trocar o código não zera a conta: ela é do par.
            if (i == 2) await Post(b, "code/rotate", null, "200");
            Assert.Equal(("202", Pending), await Call(a, "requests", new { code = await Code(b) }));
            Assert.Equal(["requestId", "createdAt", "expiresAt"], Fields(Assert.Single(await Items(a, "outgoing"))));
            Assert.Equal(i < 3 ? 1 : 0, (await Items(b, "incoming")).Length);
            await Post(a, "requests/cancel", new { requestId = await Id(a, "outgoing") });
        }
        Assert.Equal(3, await Count("social_history"));
        await Send(other, b);
        Assert.Single(await Items(b, "incoming")); // o teto é só daquele par

        await _db.ExecAsync("UPDATE social_history SET created_at = now() - interval '25 hours'");
        await Send(a, b);
        Assert.Equal(2, (await Items(b, "incoming")).Length);
    }

    [Theory(DisplayName = "SOC-13 o código novo reabre só o pedido que a troca ocultou, sem diferença para quem pediu")]
    [InlineData("rotated")]
    [InlineData("declined")]
    [InlineData("blocked")]
    [InlineData("suspended")]
    public async Task SOC_13_Reopen(string cause)
    {
        var (a, b) = (await Player(), await Player());
        var code = await Code(b);
        if (cause == "suspended") await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.UserId}'");
        Assert.Equal(("202", Pending), await Call(a, "requests", new { code }));
        var requestId = await Id(a, "outgoing");
        if (cause == "suspended") await _db.ExecAsync($"UPDATE users SET status = 'active' WHERE id = '{b.UserId}'");
        if (cause == "declined") await Post(b, "requests/decline", new { requestId });
        await Post(b, "code/rotate", null, "200");
        if (cause == "blocked")
        {
            await Post(b, "blocks", new { requestId });
            await Post(b, "blocks/remove", new { blockId = await Id(b, "blocked") });
        }
        Assert.Empty(await Items(b, "incoming"));
        var before = Assert.Single(await Items(a, "outgoing")).GetRawText();

        await Post(a, "requests", new { code }, "404 FRIEND_CODE_INVALID");
        Assert.Equal(("202", Pending), await Call(a, "requests", new { code = await Code(b) }));
        Assert.Equal(before, Assert.Single(await Items(a, "outgoing")).GetRawText());
        if (cause != "rotated")
        {
            Assert.Empty(await Items(b, "incoming"));
            return;
        }
        Assert.Equal(requestId, await Id(b, "incoming"));
        await Post(b, "reports", new { requestId, reason = "other" });
        await Post(b, "requests/accept", new { requestId }, "200");
        Assert.Single(await Items(a, "friends"));
    }

    private async Task<Phone> Tangled()
    {
        var (gone, friend, asker, asked, blocker, blocked) =
            (await Player("Sumido"), await Player(), await Player(), await Player(), await Player(), await Player());
        await Friends(gone, friend);
        await Send(asker, gone);
        await Send(gone, asked);
        var b1 = await Friends(gone, blocked);
        await Post(gone, "blocks", new { friendId = b1, report = "other" });
        var b2 = await Friends(blocker, gone);
        await Post(blocker, "blocks", new { friendId = b2, report = "harassment" });
        return gone;
    }

    private async Task AssertErased(string id)
    {
        foreach (var from in new[]
        {
            $"friend_codes WHERE user_id = '{id}'", $"friendships WHERE '{id}' IN (first_user, second_user)",
            $"friend_requests WHERE sender = '{id}' OR recipient = '{id}'", $"social_history WHERE owner = '{id}' OR peer = '{id}'",
            $"user_blocks WHERE blocker = '{id}' OR blocked = '{id}'", $"social_reports WHERE reporter = '{id}'",
            $"social_reports WHERE subject = '{id}' AND (nickname IS NOT NULL OR previous_nickname IS NOT NULL)",
            $"users WHERE id = '{id}' AND (nickname IS NOT NULL OR previous_nickname IS NOT NULL OR rules_accepted_at IS NOT NULL)",
        })
            Assert.True(await Count(from) == 0, from);
        Assert.Equal(1, await Count($"users WHERE id = '{id}' AND status = 'deleted'"));
        Assert.Equal(1, await Count($"social_reports WHERE subject = '{id}'")); // a denúncia contra ela fica
        Assert.Equal(1, await Count($"social_reports WHERE reporter IS NULL"));
        Assert.Equal(0, await _db.ScalarAsync($"SELECT coalesce(sum(delta), 0)::bigint FROM chip_ledger WHERE user_id = '{id}'"));
        Assert.Equal(await _db.ScalarAsync("SELECT coalesce(sum(balance), 0)::bigint FROM wallets"),
            await _db.ScalarAsync("SELECT coalesce(sum(delta), 0)::bigint FROM chip_ledger"));
    }

    [Fact(DisplayName = "SOC-09 exclusão apaga tudo do social e o ledger segue fechando")]
    public async Task SOC_09_Deletion()
    {
        var gone = await Tangled();
        Assert.Equal("200", (await gone.DeleteAsync()).Code());
        await AssertErased(gone.UserId);
    }

    [Fact(DisplayName = "SOC-11 nenhum log leva nick, código ou id de relação")]
    public async Task SOC_11_Logs()
    {
        var (a, b) = (await Player("Zebrado_Um"), await Player("Zebrado_Dois"));
        var (ca, cb) = (await Code(a), await Code(b));
        var requestId = await Send(a, b);
        await Post(b, "requests/accept", new { requestId }, "200");
        var friendId = await Id(a, "friends");
        await Post(a, "reports", new { friendId, reason = "other" });
        await Post(a, "blocks", new { friendId });
        var blockId = await Id(a, "blocked");
        await Post(a, "blocks/remove", new { blockId });
        await Put(a, new { nickname = "Zebrado_Tres" }); // 429
        await Put(a, new { nickname = "Zebrado__" });
        await Raw(a, HttpMethod.Post, Root + "/requests", $$"""{"code":"{{cb}}",""");
        await Post(a, "remove", new { friendId }, "404 NOT_FOUND");

        var log = string.Join('\n', _app.Logs);
        Assert.NotEmpty(log);
        foreach (var secret in new[] { "Zebrado", ca, cb, requestId.ToString(), friendId.ToString(), blockId.ToString() })
            Assert.DoesNotContain(secret, log, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "SOC-12 duas trocas de nick ao mesmo tempo: uma vale e a espera fica")]
    public async Task SOC_12_Nickname_race()
    {
        for (var round = 0; round < 5; round++)
        {
            var a = await _app.GuestAsync();
            var r = await Task.WhenAll(Put(a, new { nickname = "Primeiro", rulesAccepted = true }),
                Put(a, new { nickname = "Segundo", rulesAccepted = true }));
            Assert.Equal(["200", "429 NICKNAME_COOLDOWN"], r.Select(x => x.Code).Order());
            var won = JsonDocument.Parse(r.Single(x => x.Code == "200").Body).RootElement.GetProperty("nickname").GetString();
            var me = (await a.Http.GetAsync("/api/me", a.Access)).Body;
            Assert.Equal(won, me.GetProperty("nickname").GetString());
            Assert.True(me.GetProperty("nicknameNextChangeAt").GetInt64() > DateTimeOffset.UtcNow.AddHours(23).ToUnixTimeMilliseconds());
        }
    }

    [Fact(DisplayName = "SOC-13 primeira leitura dupla e pedido durante a troca: um código ativo")]
    public async Task SOC_13_Code_race()
    {
        for (var round = 0; round < 8; round++)
        {
            var (a, b) = (await Player(), await Player());
            var first = await Task.WhenAll(Code(a), Code(a));
            Assert.Equal(first[0], first[1]);

            var send = Call(b, "requests", new { code = first[0] });
            var rotate = Call(a, "code/rotate", null);
            var (sent, rotated) = (await send, await rotate);
            Assert.Equal("200", rotated.Code);
            Assert.Contains(sent.Code, new[] { "202", "404 FRIEND_CODE_INVALID" });
            Assert.Empty(await Items(a, "incoming"));
            Assert.NotEqual(first[0], await Code(a));
            Assert.Equal(1, await Count($"friend_codes WHERE user_id = '{a.UserId}'"));
            await Post(b, "requests", new { code = first[0] }, "404 FRIEND_CODE_INVALID");
        }
    }

    [Theory(DisplayName = "SOC-14 aceitar junto de cancelar, recusar ou bloquear: um estado final")]
    [InlineData("requests/cancel")]
    [InlineData("requests/decline")]
    [InlineData("blocks")]
    public async Task SOC_14_Accept_race(string path)
    {
        for (var round = 0; round < 8; round++)
        {
            var (a, b) = (await Player(), await Player());
            var requestId = await Send(a, b);
            var accept = Call(b, "requests/accept", new { requestId });
            var rival = Call(path == "requests/cancel" ? a : b, path, new { requestId });
            var (accepted, other) = (await accept, await rival);
            var friends = (await Items(a, "friends")).Length;
            Assert.Empty(await Items(b, "incoming"));
            if (path == "blocks")
            {
                Assert.Equal("204", other.Code);
                Assert.Contains(accepted.Code, new[] { "200", "404 NOT_FOUND" });
                Assert.Equal(0, friends);
                Assert.Single(await Items(b, "blocked"));
            }
            else
            {
                var won = accepted.Code == "200";
                Assert.Equal(won ? "404 NOT_FOUND" : "204", other.Code);
                Assert.Equal(won ? "200" : "404 NOT_FOUND", accepted.Code);
                Assert.Equal(won ? 1 : 0, friends);
            }
        }
    }

    [Fact(DisplayName = "SOC-15 bloqueio dos dois lados: desbloquear um não solta o outro")]
    public async Task SOC_15_Mutual_block()
    {
        var (a, b) = (await Player(), await Player());
        var friendId = await Friends(a, b);
        var both = await Task.WhenAll(Call(a, "blocks", new { friendId }), Call(b, "blocks", new { friendId }));
        Assert.All(both, x => Assert.Equal("204", x.Code));
        await Post(a, "blocks/remove", new { blockId = await Id(a, "blocked") });
        Assert.Single(await Items(b, "blocked"));
        await Post(b, "requests", new { code = await Code(a) }, "409 BLOCKED_BY_YOU");
        await Send(a, b);
        Assert.Empty(await Items(b, "incoming"));
        Assert.Empty(await Items(a, "friends"));
    }

    [Fact(DisplayName = "SOC-16 vários aceites pela última vaga não estouram teto")]
    public async Task SOC_16_Last_slot()
    {
        await _app.DisposeAsync();
        _app = App(("Friends", "1"));
        var a = await Player();
        for (var i = 0; i < 6; i++) await Send(await Player(), a);
        var ids = (await Items(a, "incoming")).Select(x => x.GetProperty("requestId").GetGuid()).ToArray();
        var r = await Task.WhenAll(ids.Select(requestId => Call(a, "requests/accept", new { requestId })));
        Assert.Single(r, x => x.Code == "200");
        Assert.Equal(5, r.Count(x => x.Code == "409 FRIENDS_FULL"));
        Assert.Equal(1, await Count("friendships"));
    }

    [Theory(DisplayName = "SOC-17 suspender durante pedido, aceite, denúncia ou nick: nada é gravado depois")]
    [InlineData("request")]
    [InlineData("accept")]
    [InlineData("report")]
    [InlineData("nickname")]
    public async Task SOC_17_Suspended_midway(string action)
    {
        var (a, b) = (await Player(), await Player());
        var code = await Code(b);
        var requestId = action == "accept" ? await Send(b, a) : Guid.Empty;
        var friendId = action == "report" ? await Friends(a, b) : Guid.Empty;
        await _db.ExecAsync($"UPDATE users SET nickname_next_change_at = NULL WHERE id = '{a.UserId}'");

        // Outra transação segura a linha; a api espera a trava e só então lê o status.
        await using var conn = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand($"UPDATE users SET status = 'banned' WHERE id = '{a.UserId}'", conn, tx))
            await cmd.ExecuteNonQueryAsync();
        var call = action switch
        {
            "request" => Call(a, "requests", new { code }),
            "accept" => Call(a, "requests/accept", new { requestId }),
            "report" => Call(a, "reports", new { friendId, reason = "other" }),
            _ => Put(a, new { nickname = "Depois" }),
        };
        for (var i = 0; i < 200 && await Count("pg_locks WHERE NOT granted") == 0; i++) await Task.Delay(25);
        Assert.False(call.IsCompleted);
        await tx.CommitAsync();

        Assert.StartsWith("401", (await call).Code);
        Assert.Equal(0, await Count("social_reports"));
        Assert.Equal(action == "report" ? 1 : 0, await Count("friendships"));
        Assert.Equal(action == "accept" ? 1 : 0, await Count("friend_requests"));
        Assert.Equal(0, await Count($"users WHERE nickname = 'Depois'"));
    }

    [Fact(DisplayName = "SOC-17 falha no meio da exclusão desfaz tudo, e a repetição conclui")]
    public async Task SOC_17_Deletion_rollback()
    {
        var gone = await Tangled();
        var social = $"friendships WHERE '{gone.UserId}' IN (first_user, second_user)";
        await _db.ExecAsync("""
            CREATE FUNCTION soc17_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'soc17'; END $$;
            CREATE TRIGGER soc17 BEFORE UPDATE ON social_reports FOR EACH ROW EXECUTE FUNCTION soc17_fail()
            """);
        await gone.DeleteAsync();
        Assert.Equal(1, await Count(social));
        Assert.Equal(1, await Count($"friend_codes WHERE user_id = '{gone.UserId}'"));
        Assert.Equal(1, await Count($"users WHERE id = '{gone.UserId}' AND status = 'deleting' AND nickname = 'Sumido'"));

        await _db.ExecAsync("DROP TRIGGER soc17 ON social_reports");
        await _app.Services.GetRequiredService<AccountDeletionService>().RunOnceAsync();
        await AssertErased(gone.UserId);
    }

    [Fact(DisplayName = "SOC-18 id antigo não age sobre a relação nova; só bloqueia e denuncia por 30 dias")]
    public async Task SOC_18_Old_ids()
    {
        var (a, b) = (await Player(), await Player());
        var requestId = await Send(a, b);
        await Post(b, "requests/accept", new { requestId }, "200");
        var old = await Id(a, "friends");
        await Post(a, "remove", new { friendId = old });
        var fresh = await Friends(a, b);
        Assert.NotEqual(old, fresh);

        await Post(a, "remove", new { friendId = old }, "404 NOT_FOUND");
        await Post(b, "requests/accept", new { requestId }, "404 NOT_FOUND");
        await Post(a, "requests/cancel", new { requestId }, "404 NOT_FOUND");
        Assert.Equal(fresh, await Id(a, "friends"));
        await Post(b, "reports", new { friendId = old, reason = "other" });
        await Post(b, "reports", new { requestId, reason = "other" }); // repetição em 24 h
        Assert.Equal(1, await Count("social_reports"));

        await _db.ExecAsync("UPDATE social_history SET expires_at = now() - interval '1 minute'");
        await Post(b, "reports", new { friendId = old, reason = "other" }, "404 NOT_FOUND");
        await Post(b, "blocks", new { requestId }, "404 NOT_FOUND");
        Assert.Equal(fresh, await Id(a, "friends"));
    }

    [Theory(DisplayName = "SOC-19 recusado ou removido que cancela e repete não avisa; quem recusou pode pedir")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SOC_19_Refused(bool removed)
    {
        var (a, b) = (await Player(), await Player());
        if (removed) await Post(b, "remove", new { friendId = await Friends(a, b) });
        else await Post(b, "requests/decline", new { requestId = await Send(a, b) });

        for (var i = 0; i < 2; i++)
        {
            foreach (var x in await Items(a, "outgoing"))
                await Post(a, "requests/cancel", new { requestId = x.GetProperty("requestId").GetGuid() });
            Assert.Equal(("202", Pending), await Call(a, "requests", new { code = await Code(b) }));
            Assert.Single(await Items(a, "outgoing"));
            Assert.Empty(await Items(b, "incoming"));
        }
        var requestId = await Send(b, a);
        Assert.Equal(requestId, await Id(a, "incoming"));
        await Post(a, "requests/accept", new { requestId }, "200");
        Assert.Single(await Items(b, "friends"));
        Assert.Equal(0, await Count("friend_requests"));
    }

    [Fact(DisplayName = "SOC-20 bloquear ou denunciar pedido enviado dá 404 e não mostra nada do outro")]
    public async Task SOC_20_Outgoing()
    {
        var (a, b) = (await Player(), await Player("Segredo"));
        var requestId = await Send(a, b);
        var none = await Call(a, "blocks", new { requestId = Guid.NewGuid() });
        Assert.Equal("404 NOT_FOUND", none.Code);
        Assert.Equal(none, await Call(a, "blocks", new { requestId }));
        Assert.Equal(none, await Call(a, "blocks", new { requestId, report = "other" }));
        Assert.Equal(none, await Call(a, "reports", new { requestId, reason = "other" }));
        Assert.DoesNotContain("Segredo", (await List(a)).GetRawText());
        Assert.Equal(0, await Count("user_blocks"));
        Assert.Equal(0, await Count("social_reports"));
    }

    [Fact(DisplayName = "SOC-21 chave desligada com dados gravados: exclusão e limpeza rodam")]
    public async Task SOC_21_Off_with_data()
    {
        var gone = await Tangled();
        var (c, d) = (await Player(), await Player());
        await Send(c, d);
        await _db.ExecAsync($"""
            UPDATE friend_requests SET created_at = now() - interval '31 days', expires_at = now() - interval '1 day' WHERE sender = '{c.UserId}';
            UPDATE social_history SET expires_at = now() WHERE owner = '{d.UserId}';
            INSERT INTO social_reports(reporter, subject, reason, created_at) VALUES ('{c.UserId}', '{d.UserId}', 'other', now() - interval '181 days')
            """);

        await _app.DisposeAsync(); // uma api por banco
        await using var off = new StoreApp(_db.AppConnectionString, stores: false);
        var http = off.CreateClient();
        var r = await http.PostAsync("/api/me/delete", new { refreshToken = gone.Refresh, confirm = "EXCLUIR" }, gone.Access);
        Assert.Equal("200", r.Code());
        await AssertErased(gone.UserId);
        await off.Services.GetRequiredService<AccountRetentionService>().RunOnceAsync();
        Assert.Equal(0, await Count($"friend_requests WHERE sender = '{c.UserId}'"));
        Assert.Equal(0, await Count($"social_history WHERE owner = '{d.UserId}'"));
        Assert.Equal(0, await Count($"social_reports WHERE reporter = '{c.UserId}'"));
    }

    [Fact(DisplayName = "SOC-22 muitas contas em ordens cruzadas: sem deadlock que sobre nem duplicação")]
    public async Task SOC_22_Crossed()
    {
        const int n = 8;
        var players = new Phone[n];
        var codes = new string[n];
        for (var i = 0; i < n; i++)
        {
            players[i] = await Player();
            codes[i] = await Code(players[i]);
        }
        var pairs = (from i in Enumerable.Range(0, n) from j in Enumerable.Range(0, n) where i != j select (i, j)).ToArray();
        Random.Shared.Shuffle(pairs);
        // Rajadas de 16: o papel limiar_app tem teto de conexões.
        var sent = new List<(string Code, string Body)>();
        foreach (var batch in pairs.Chunk(16))
            sent.AddRange(await Task.WhenAll(batch.Select(p => Call(players[p.i], "requests", new { code = codes[p.j] }))));
        Assert.All(sent, x => Assert.Contains(x.Code, new[] { "200", "202" }));
        Assert.Equal(n * (n - 1) / 2, await Count("friendships"));
        Assert.Equal(0, await Count("friend_requests"));

        var calls = new List<Func<Task<(string Code, string Body)>>>();
        foreach (var p in players)
        {
            var friends = await Items(p, "friends");
            calls.AddRange(friends.Take(3).Select((f, i) =>
                (Func<Task<(string Code, string Body)>>)(() => Call(p, i == 0 ? "blocks" : "remove", new { friendId = f.GetProperty("friendId").GetGuid() }))));
        }
        calls.AddRange(players.Select(p => (Func<Task<(string Code, string Body)>>)(() => Call(p, "code/rotate", null))));
        calls.AddRange(pairs.Take(20).Select(p => (Func<Task<(string Code, string Body)>>)(() => Call(players[p.i], "requests", new { code = codes[p.j] }))));
        var mixed = calls.ToArray();
        Random.Shared.Shuffle(mixed);
        var deletions = players.Take(2).Select(p => p.DeleteAsync()).ToArray();
        var done = new List<(string Code, string Body)>();
        foreach (var batch in mixed.Chunk(12)) done.AddRange(await Task.WhenAll(batch.Select(c => c())));
        foreach (var r in await Task.WhenAll(deletions)) Assert.InRange((int)r.Status, 200, 299);
        Assert.All(done, x => Assert.DoesNotContain(x.Code[..1], "5"));
        await _app.Services.GetRequiredService<AccountDeletionService>().RunOnceAsync();
        foreach (var p in players.Take(2))
            Assert.Equal(0, await Count($"friendships WHERE '{p.UserId}' IN (first_user, second_user)"));
        Assert.Equal(0, await Count("(SELECT first_user, second_user FROM friendships GROUP BY 1, 2 HAVING count(*) > 1) d"));
        Assert.Equal(0, await Count("friendships f JOIN user_blocks b ON least(b.blocker, b.blocked) = f.first_user AND greatest(b.blocker, b.blocked) = f.second_user"));
    }
}
