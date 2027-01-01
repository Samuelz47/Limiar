using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Npgsql;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Api;

/// <summary>
/// S1-T10 (03 §3.10.10): os comandos do PO (<c>docs/release/moderacao/*.sql</c>) pelo psql, como <c>limiar_owner</c>, contra a api de
/// verdade rodando como <c>limiar_app</c> no mesmo banco. O banco é um só para a classe: cada teste usa contas próprias.
/// </summary>
public sealed class ModerationTests(ManualAdjustFixture fx, ITestOutputHelper output) : IClassFixture<ManualAdjustFixture>, IAsyncLifetime
{
    private const string Reason = "motivo=conferido pelo revisor";
    private PgDatabase _db = null!;
    private StoreApp _app = null!;

    public Task InitializeAsync()
    {
        _db = new PgDatabase(fx.SuperuserConnectionString);
        _app = new StoreApp(fx.AppConnectionString, stores: false, new Dictionary<string, string>
        {
            ["Social:Enabled"] = "true", ["Social:RequestsPerMinute"] = "10000", ["Social:SendsPerMinute"] = "10000",
            ["Social:SendsPerIpPerMinute"] = "10000",
        });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    // ------------------------------------------------------------------ atalhos

    private async Task<Phone> Player(string nick)
    {
        var p = await _app.GuestAsync();
        Assert.Equal("200", (await Nick(p, nick)).Code);
        return p;
    }

    private static async Task<(string Code, JsonElement Body)> Nick(Phone p, string? nickname)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, "/api/me/nickname") { Content = JsonContent.Create(new { nickname, rulesAccepted = true }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.Access);
        using var res = await p.Http.SendAsync(req);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return ((res.StatusCode, body).Code(), body);
    }

    private static async Task<string> Post(Phone p, string path, object body) =>
        (await p.Http.PostAsync("/api/friends/" + path, body, p.Access)).Code();

    private static async Task<JsonElement> List(Phone p)
    {
        var r = await p.Http.GetAsync("/api/friends", p.Access);
        Assert.Equal("200", r.Code());
        return r.Body;
    }

    private static async Task<string> Code(Phone p) => (await List(p)).GetProperty("code").GetString()!;
    private static async Task<JsonElement[]> Items(Phone p, string list) => [.. (await List(p)).GetProperty(list).EnumerateArray()];
    private static async Task<Guid> Request(Phone from, Phone to)
    {
        Assert.Equal("202", await Post(from, "requests", new { code = await Code(to) }));
        return (await Items(from, "outgoing"))[^1].GetProperty("requestId").GetGuid();
    }

    private static async Task<Guid> Befriend(Phone a, Phone b)
    {
        Assert.Equal("200", await Post(b, "requests/accept", new { requestId = await Request(a, b) }));
        return (await Items(a, "friends"))[^1].GetProperty("friendId").GetGuid();
    }

    /// <summary>Denúncia feita pela api: devolve o código curto que o PO vê.</summary>
    private async Task<string> Report(Phone by, Phone about, string reason = "offensive_name", Guid? friendId = null)
    {
        Assert.Equal("204", await Post(by, "reports", new { friendId = friendId ?? await Befriend(by, about), reason }));
        return await Text($"SELECT left(id::text, 8) FROM social_reports WHERE reporter = '{by.UserId}' AND subject = '{about.UserId}'");
    }

    private async Task<string> Text(string sql)
    {
        await using var conn = await _db.DataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return Convert.ToString(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private Task<long> Count(string from) => _db.ScalarAsync("SELECT count(*) FROM " + from);
    private Task<long> Rows(Phone p) => Count($"social_moderation WHERE subject = '{p.UserId}'");

    private async Task<string> Run(string script, params string[] vars)
    {
        var (exit, text) = await fx.RunAsOwnerAsync(script, vars);
        output.WriteLine($"$ {script} {string.Join(' ', vars)}\n{text}");
        Assert.True(exit == 0, text);
        return text;
    }

    private async Task Refused(string expected, string script, params string[] vars)
    {
        var (exit, text) = await fx.RunAsOwnerAsync(script, vars);
        Assert.NotEqual(0, exit);
        Assert.Contains("RECUSADO: " + expected, text);
        Assert.DoesNotContain("GRAVADO", text);
    }

    private Task<string> Decide(string report, string decision, string? days = null, bool confirm = true) =>
        Run("decidir.sql", [$"denuncia={report}", $"decisao={decision}", "revisor=po", Reason, .. days is null ? [] : new[] { $"dias={days}" },
            .. confirm ? ["confirmar=SIM"] : Array.Empty<string>()]);

    private Task<string> Undo(string report, string decision, bool confirm = true) =>
        Run("desfazer.sql", [$"denuncia={report}", $"decisao={decision}", "revisor=po", Reason, .. confirm ? ["confirmar=SIM"] : Array.Empty<string>()]);

    // ------------------------------------------------------------------ comandos

    [Fact(DisplayName = "MOD-01 a lista mostra prazo, nicks e quantas pessoas, da mais antiga para a mais nova, sem dizer quem denunciou")]
    public async Task MOD_01_List()
    {
        var (bad, x, y) = (await Player("Feio_Um"), await Player("Delator_X"), await Player("Delator_Y"));
        var (first, second) = (await Report(x, bad), await Report(y, bad, "harassment"));
        await _db.ExecAsync($"UPDATE social_reports SET created_at = now() - interval '53 hours', previous_nickname = 'Feio_Zero' WHERE id::text LIKE '{first}%'");
        await _db.ExecAsync($"UPDATE social_reports SET created_at = now() - interval '5 hours' WHERE id::text LIKE '{second}%'");

        var text = await Run("listar.sql");
        Assert.True(text.IndexOf(first, StringComparison.Ordinal) < text.IndexOf(second, StringComparison.Ordinal));
        string Row(string id) => Regex.Match(text, $@"denuncia +\| {id}.*?situacao[^\n]*", RegexOptions.Singleline).Value;
        Assert.Matches(@"prazo +\| VENCIDO ha 5 h\n", Row(first));
        Assert.Matches(@"aberta_ha +\| 2 dia\(s\) e 5 h\n", Row(first));
        Assert.Matches(@"motivo +\| nome ofensivo\nnick_denunciado \| Feio_Um\nnick_anterior +\| Feio_Zero\nnick_agora +\| Feio_Um\n", Row(first));
        Assert.Contains("2 denuncia(s), de 2 pessoa(s)", Row(first));
        Assert.Matches(@"situacao +\| ativa$", Row(first));
        Assert.Matches(@"prazo +\| no prazo: faltam 43 h\n", Row(second));

        foreach (var all in new[] { text, await Run("listar.sql", $"denuncia={first}"), await Run("listar.sql", $"conta={bad.UserId}") })
            foreach (var p in new[] { x, y })
            {
                Assert.DoesNotContain(p.UserId, all);
                Assert.DoesNotContain("Delator", all);
            }
        await Refused("nao ha denuncia", "listar.sql", "denuncia=00000000");
        await Refused("-v denuncia e o codigo", "listar.sql", "denuncia=%");
        foreach (var blank in new[] { "denuncia=", "denuncia=   ", "conta=   " }) // SEC-S1-58
            await Refused("o codigo veio em branco", "listar.sql", blank);
        Assert.NotEqual(0, (await fx.RunAsync("listar.sql")).Exit); // limiar_app
    }

    [Fact(DisplayName = "MOD-02 sem confirmar=SIM nada é gravado, em nenhuma decisão nem ao desfazer")]
    public async Task MOD_02_Rehearsal()
    {
        var bad = await Player("Ensaio");
        var id = await Report(await Player("Outro"), bad);
        var state = $"SELECT to_jsonb(u)::text FROM users u WHERE id = '{bad.UserId}'";
        var before = await Text(state);
        foreach (var (decision, days, expected) in new[] { ("sem-acao", null, "sem-acao"), ("apagar-nick", null, "apagar-nick"), ("suspender-social", "sem-prazo", "suspenso sem prazo") })
        {
            var text = await Decide(id, decision, days, confirm: false);
            Assert.Contains("ENSAIO: nada foi gravado", text);
            Assert.Contains(expected, text);
        }
        Assert.Equal(0, await Rows(bad));
        Assert.Equal(before, await Text(state));

        await Decide(id, "suspender-social", "3");
        before = await Text(state);
        Assert.Contains("ENSAIO: nada foi gravado", await Undo(id, "suspender-social", confirm: false));
        Assert.Equal(1, await Rows(bad));
        Assert.Equal(before, await Text(state));
    }

    [Fact(DisplayName = "MOD-03 sem ação fecha a denúncia e não muda a conta; desfazer a devolve à lista")]
    public async Task MOD_03_No_action()
    {
        var bad = await Player("Inocente");
        var id = await Report(await Player("Outro"), bad);
        await Decide(id, "sem-acao");
        Assert.DoesNotContain(id, await Run("listar.sql"));
        Assert.Equal("200", (await Nick(bad, "Inocente")).Code);
        Assert.Matches(@"sem-acao +\| - +\| nao +\| po +\| conferido pelo revisor", await Run("listar.sql", $"denuncia={id}"));
        await Refused("sem-acao nao combina", "decidir.sql", $"denuncia={id}", "decisao=apagar-nick", "revisor=po", Reason, "confirmar=SIM");

        Assert.Contains("voltou para a lista", await Undo(id, "sem-acao"));
        Assert.Contains(id, await Run("listar.sql"));
        Assert.Contains("JA DESFEITA: nada", await Undo(id, "sem-acao"));
        await Decide(id, "sem-acao"); // decidir de novo depois de desfazer vale
        Assert.Equal(3, await Rows(bad));
    }

    [Fact(DisplayName = "MOD-04 apagar nick tira o atual e o anterior e deixa escolher outro na mesma hora, com o filtro valendo; desfazer devolve o nick")]
    public async Task MOD_04_Erase()
    {
        var (bad, friend) = (await Player("Primeiro"), await Player("Amigo"));
        var id = await Report(friend, bad);
        await _db.ExecAsync($"UPDATE users SET nickname_next_change_at = NULL WHERE id = '{bad.UserId}'");
        await Nick(bad, "Segundo");
        Assert.Equal("429 NICKNAME_COOLDOWN", (await Nick(bad, "Terceiro")).Code); // a espera normal está valendo
        Assert.Contains("o nick mudou depois da denuncia", await Decide(id, "apagar-nick"));

        var seen = Assert.Single(await Items(friend, "friends"));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (seen.GetProperty("nickname").ValueKind, seen.GetProperty("previousNickname").ValueKind));
        var me = await bad.Http.GetAsync("/api/me", bad.Access);
        Assert.Equal(JsonValueKind.Null, me.Body.GetProperty("nicknameNextChangeAt").ValueKind);
        Assert.Equal("409 NICKNAME_REQUIRED", await Post(bad, "requests", new { code = await Code(friend) }));

        await Undo(id, "apagar-nick");
        Assert.Equal("Segundo", (await Items(friend, "friends"))[0].GetProperty("nickname").GetString());

        await Decide(id, "apagar-nick");
        var filtered = await Nick(bad, "Hitler");
        var erased = await Nick(bad, "Segundo");
        Assert.Equal("409 NICKNAME_NOT_ALLOWED", filtered.Code);
        Assert.Equal(filtered.Code, erased.Code);
        Assert.Equal(filtered.Body.GetRawText(), erased.Body.GetRawText());
        Assert.Equal("409 NICKNAME_NOT_ALLOWED", (await Nick(bad, "se_Gundo")).Code);
        await Player("Segundo");
        Assert.Equal("200", (await Nick(bad, "Terceiro")).Code);
        Assert.Equal("429 NICKNAME_COOLDOWN", (await Nick(bad, "Quarto")).Code); // só a troca forçada não espera
        seen = Assert.Single(await Items(friend, "friends"));
        Assert.Equal(("Terceiro", JsonValueKind.Null), (seen.GetProperty("nickname").GetString(), seen.GetProperty("previousNickname").ValueKind));

        // O novo também ofende: repetir avisa, e desfazer e decidir de novo apaga o de agora.
        Assert.Contains("ja escolheu outro nick, \"Terceiro\"", await Decide(id, "apagar-nick"));
        Assert.Contains("ja escolheu outro nick", await Undo(id, "apagar-nick"));
        Assert.Equal("Terceiro", await Text($"SELECT nickname FROM users WHERE id = '{bad.UserId}'"));
        await Decide(id, "apagar-nick");
        Assert.Equal("", await Text($"SELECT nickname FROM users WHERE id = '{bad.UserId}'"));
    }

    [Fact(DisplayName = "MOD-05 social suspenso não envia, aceita nem troca nick; remove, bloqueia e denuncia; pedido dele não é aceito e pedido novo fica oculto")]
    public async Task MOD_05_Suspend()
    {
        var (bad, reporter, f1, f2, asker, asked) = (await Player("Suspenso"), await Player("Delator"), await Player("Fulano"), await Player("Beltrano"),
            await Player("Pede"), await Player("Pedido"));
        var friendId = await Befriend(reporter, bad);
        var id = await Report(reporter, bad, "harassment", friendId);
        var (r1, r2) = (await Befriend(bad, f1), await Befriend(bad, f2));
        var (incoming, sent) = (await Request(asker, bad), await Request(bad, asked));
        var (code, other) = (await Code(bad), await Code(f1));
        await Decide(id, "suspender-social", "sem-prazo");

        const string refusal = "403 SOCIAL_SUSPENDED";
        Assert.Equal(refusal, await Post(bad, "requests", new { code = other }));
        Assert.Equal(refusal, await Post(bad, "requests", new { code = "0000000000" })); // não serve para testar código
        Assert.Equal(refusal, await Post(bad, "requests/accept", new { requestId = incoming }));
        Assert.Equal(refusal, (await Nick(bad, "Novo_Nome")).Code);
        Assert.Equal(refusal, (await Nick(bad, null)).Code);
        Assert.Equal(3, (await Items(bad, "friends")).Length); // a lista dele continua

        // Pedido dele e pedido novo de quem não tem relação: o mesmo que uma conta inativa (SOC-08).
        Assert.Empty(await Items(asked, "incoming"));
        Assert.Equal("404 NOT_FOUND", await Post(asked, "requests/accept", new { requestId = sent }));
        Assert.Single(await Items(asker, "outgoing"));
        var fresh = await Player("Chega");
        await Request(fresh, bad);
        Assert.Equal(0, await Count($"friend_requests WHERE sender = '{fresh.UserId}' AND NOT hidden"));

        Assert.Equal("204", await Post(bad, "reports", new { friendId = r1, reason = "other" }));
        Assert.Equal("204", await Post(bad, "remove", new { friendId = r1 }));
        Assert.Equal("204", await Post(bad, "blocks", new { friendId = r2 }));
        Assert.Equal("204", await Post(bad, "requests/decline", new { requestId = incoming }));
        Assert.Equal(0, await Count($"friendships WHERE '{f1.UserId}' IN (first_user, second_user) OR '{f2.UserId}' IN (first_user, second_user)"));

        await Undo(id, "suspender-social");
        Assert.Single(await Items(reporter, "friends"));
        Assert.Equal("202", await Post(bad, "requests", new { code = other }));
        Assert.Equal(code, await Code(bad));
    }

    [Fact(DisplayName = "MOD-06 repetir não duplica; outro prazo é recusado; o prazo vence sozinho; entradas erradas não gravam")]
    public async Task MOD_06_Repeat_and_refusals()
    {
        var bad = await Player("Repetido");
        var id = await Report(await Player("Outro"), bad);
        await Decide(id, "suspender-social", "7");
        var until = await Text($"SELECT social_suspended_until FROM users WHERE id = '{bad.UserId}'");
        Assert.Contains("JA DECIDIDA assim: nada", await Decide(id, "suspender-social", "7"));
        await Refused("ja decidida assim com outro prazo", "decidir.sql", $"denuncia={id}", "decisao=suspender-social", "dias=30", "revisor=po", Reason, "confirmar=SIM");
        Assert.Equal(until, await Text($"SELECT social_suspended_until FROM users WHERE id = '{bad.UserId}'"));
        await Decide(id, "apagar-nick"); // as duas juntas valem
        Assert.Equal(2, await Rows(bad));

        (string, string[])[] wrong =
        [
            ("-v decisao e", ["decisao=banir"]), ("sem-acao nao leva", ["decisao=sem-acao", "dias=3"]), ("-v dias vai", ["decisao=suspender-social"]),
            ("-v dias vai", ["decisao=suspender-social", "dias=0"]), ("apagar-nick nao leva", ["decisao=apagar-nick", "dias=7"]),
            ("-v dias vai", ["decisao=suspender-social", "dias=366"]),
        ];
        foreach (var (expected, vars) in wrong)
            await Refused(expected, "decidir.sql", [$"denuncia={id}", "revisor=po", Reason, "confirmar=SIM", .. vars]);
        await Refused("falta -v revisor", "decidir.sql", $"denuncia={id}", "decisao=sem-acao", Reason, "confirmar=SIM");
        await Refused("-v motivo", "decidir.sql", $"denuncia={id}", "decisao=sem-acao", "revisor=po", "motivo=curto", "confirmar=SIM");
        await Refused("nao ha denuncia", "decidir.sql", "denuncia=00000000", "decisao=sem-acao", "revisor=po", Reason, "confirmar=SIM");
        await Refused("nao ha decisao", "desfazer.sql", "denuncia=00000000", "decisao=sem-acao", "revisor=po", Reason, "confirmar=SIM");
        await Refused("a denuncia " + id + " nao teve", "desfazer.sql", $"denuncia={id}", "decisao=sem-acao", "revisor=po", Reason, "confirmar=SIM");
        Assert.Equal(2, await Rows(bad));

        Assert.Equal("403 SOCIAL_SUSPENDED", (await Nick(bad, "Volta")).Code);
        await _db.ExecAsync($"UPDATE users SET social_suspended_until = now() - interval '1 minute' WHERE id = '{bad.UserId}'");
        Assert.Equal("200", (await Nick(bad, "Volta")).Code);
    }

    [Fact(DisplayName = "MOD-07 duas denúncias contra a mesma conta: vale o maior prazo, e desfazer uma mantém a outra")]
    public async Task MOD_07_Two_reports()
    {
        var bad = await Player("Dobrado");
        var (a, b) = (await Report(await Player("Uma"), bad), await Report(await Player("Dois"), bad));
        await Decide(a, "suspender-social", "sem-prazo");
        await Decide(b, "suspender-social", "5");
        await Decide(a, "apagar-nick");
        Assert.Contains("ja esta sem nick", await Decide(b, "apagar-nick"));
        Assert.Contains("suspenso sem prazo", await Run("listar.sql", $"conta={bad.UserId}"));

        Assert.Contains("suspenso ate", await Undo(a, "suspender-social"));
        Assert.Contains("outra denuncia tambem apagou", await Undo(a, "apagar-nick"));
        Assert.Equal("403 SOCIAL_SUSPENDED", (await Nick(bad, "Novo")).Code);
        Assert.Contains("normal", await Undo(b, "suspender-social"));
        Assert.Contains("nao ha o que devolver", await Undo(b, "apagar-nick"));
        Assert.Equal(1, await Count($"users WHERE id = '{bad.UserId}' AND social_suspended_until IS NULL AND nickname IS NULL"));

        // Desfazer a remoção mais recente devolve o nick dela e mantém a recusa do anterior.
        Assert.Equal("200", (await Nick(bad, "Novo")).Code);
        await Decide(a, "apagar-nick");
        Assert.Equal("409 NICKNAME_NOT_ALLOWED", (await Nick(bad, "novo")).Code);
        Assert.Equal("200", (await Nick(bad, "Diferente")).Code);
        await Decide(b, "apagar-nick");
        await Undo(b, "apagar-nick");
        Assert.Equal("Diferente", await Text($"SELECT nickname FROM users WHERE id = '{bad.UserId}'"));
        Assert.Equal("409 NICKNAME_NOT_ALLOWED", (await Nick(bad, "Novo")).Code);
    }

    [Theory(DisplayName = "MOD-08 suspender durante pedido ou aceite: o que chega depois já vê a suspensão")]
    [InlineData("sends", "403 SOCIAL_SUSPENDED")]
    [InlineData("accepts", "403 SOCIAL_SUSPENDED")]
    [InlineData("receives", "202")]
    [InlineData("accepted", "404 NOT_FOUND")]
    [InlineData("nickname", "200")]
    public async Task MOD_08_Concurrent(string action, string expected)
    {
        var (bad, other) = (await Player("Corrida"), await Player("Outro"));
        var id = await Report(await Player("Delator"), bad);
        var (mine, theirs) = (await Code(bad), await Code(other));
        var requestId = action switch { "accepts" => await Request(other, bad), "accepted" => await Request(bad, other), _ => Guid.Empty };

        // Segura a linha da conta: a decisão entra na fila primeiro e a api logo atrás.
        await using var conn = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand($"SELECT 1 FROM users WHERE id = '{bad.UserId}' FOR UPDATE", conn, tx)) await cmd.ExecuteNonQueryAsync();
        async Task Waiting(int n)
        {
            for (var i = 0; i < 160 && await Count("pg_stat_activity WHERE wait_event_type = 'Lock'") < n; i++) await Task.Delay(25);
            Assert.Equal(n, await Count("pg_stat_activity WHERE wait_event_type = 'Lock'"));
        }
        var decision = action == "nickname" ? Decide(id, "apagar-nick") : Decide(id, "suspender-social", "7");
        await Waiting(1);
        var call = action switch
        {
            "sends" => Post(bad, "requests", new { code = theirs }),
            "accepts" => Post(bad, "requests/accept", new { requestId }),
            "receives" => Post(other, "requests", new { code = mine }),
            "accepted" => Post(other, "requests/accept", new { requestId }),
            _ => Task.Run(async () => (await Nick(bad, "Depois")).Code),
        };
        await Waiting(2);
        await tx.CommitAsync();

        await decision;
        Assert.Equal(expected, await call);
        Assert.Equal(0, await Count($"friendships WHERE '{other.UserId}' IN (first_user, second_user)"));
        if (action == "receives") Assert.Equal(1, await Count($"friend_requests WHERE sender = '{other.UserId}' AND hidden"));
        if (action == "nickname") Assert.Equal(1, await Count($"users WHERE id = '{bad.UserId}' AND nickname = 'Depois' AND previous_nickname IS NULL"));
    }

    [Fact(DisplayName = "SEC-S1-153 decidir recusa denúncia que saiu na limpeza")]
    public async Task Decision_requires_existing_report()
    {
        var subject = await Player("Pinheiro");
        var id = await Report(await Player("Ipe"), subject);
        await _db.ExecAsync($"UPDATE social_reports SET created_at = now() - interval '181 days' WHERE starts_with(id::text, '{id}')");

        await using var conn = await _db.DataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand($"SELECT 1 FROM users WHERE id = '{subject.UserId}' FOR NO KEY UPDATE", conn, tx))
            await cmd.ExecuteNonQueryAsync();

        var decision = Refused("nao ha denuncia", "decidir.sql", $"denuncia={id}", "decisao=apagar-nick", "revisor=po", Reason, "confirmar=SIM");
        for (var i = 0; i < 160 && await Count("pg_stat_activity WHERE wait_event_type = 'Lock'") == 0; i++)
            await Task.Delay(25);
        Assert.Equal(1, await Count("pg_stat_activity WHERE wait_event_type = 'Lock'"));
        await Purge();
        await tx.CommitAsync();

        await decision;
        Assert.Equal(0, await Rows(subject));
        Assert.Equal("Pinheiro", await Text($"SELECT nickname FROM users WHERE id = '{subject.UserId}'"));
    }

    [Fact(DisplayName = "MOD-08 a mesma decisão duas vezes ao mesmo tempo grava uma linha só, e desfazer também")]
    public async Task MOD_08_Twice()
    {
        var bad = await Player("Gemeo");
        var id = await Report(await Player("Outro"), bad);
        var both = await Task.WhenAll(Decide(id, "suspender-social", "7"), Decide(id, "suspender-social", "7"));
        Assert.Single(both, t => t.Contains("JA DECIDIDA assim: nada", StringComparison.Ordinal));
        both = await Task.WhenAll(Undo(id, "suspender-social"), Undo(id, "suspender-social"));
        Assert.Single(both, t => t.Contains("JA DESFEITA: nada", StringComparison.Ordinal));
        Assert.Equal(2, await Rows(bad));
    }

    [Fact(DisplayName = "MOD-09 excluir a conta tira nick e suspensão; a denúncia e a decisão ficam até o prazo e só cabe sem ação")]
    public async Task MOD_09_Deleted_account()
    {
        var bad = await Player("Fugitivo");
        var (a, b) = (await Report(await Player("Uma"), bad), await Report(await Player("Dois"), bad));
        await Decide(a, "apagar-nick");
        await Decide(a, "suspender-social", "sem-prazo");
        Assert.Equal("200", (await bad.DeleteAsync()).Code());
        Assert.Equal(1, await Count($"""
            users WHERE id = '{bad.UserId}' AND status = 'deleted' AND nickname IS NULL AND social_suspended_until IS NULL
            """));
        Assert.Equal(2, await Count($"social_moderation WHERE subject = '{bad.UserId}' AND nickname IS NULL"));
        Assert.Equal(2, await Count($"social_reports WHERE subject = '{bad.UserId}' AND nickname IS NULL"));

        Assert.Matches(@"situacao +\| excluida", await Run("listar.sql"));
        await Refused("a conta foi excluida", "decidir.sql", $"denuncia={b}", "decisao=apagar-nick", "revisor=po", Reason, "confirmar=SIM");
        await Decide(b, "sem-acao");
        await Undo(a, "suspender-social");
        await Undo(a, "apagar-nick");
        Assert.Equal(1, await Count($"users WHERE id = '{bad.UserId}' AND status = 'deleted' AND nickname IS NULL"));
    }

    /// <summary>O registro não se edita: só o superusuário do teste, com o gatilho desligado, muda a data.</summary>
    private Task Age(string where, string age) => _db.ExecAsync($"""
        ALTER TABLE social_moderation DISABLE TRIGGER USER;
        UPDATE social_moderation SET created_at = now() - interval '{age}' WHERE {where};
        ALTER TABLE social_moderation ENABLE TRIGGER USER
        """);

    private async Task Purge(int batch = 1000)
    {
        await using var app = new PgDatabase(fx.AppConnectionString);
        await app.ExecAsync($"SELECT marks FROM limiar_purge_personal_data({batch})");
    }

    private async Task<(long Decisions, long Reports)> Kept(Phone p) => (await Rows(p), await Count($"social_reports WHERE subject = '{p.UserId}'"));

    [Fact(DisplayName = "MOD-09 a decisão e a denúncia dela saem juntas depois de 40 dias; antes disso, ficam")]
    public async Task MOD_09_Purge()
    {
        foreach (var (decision, days) in new[] { ("sem-acao", null), ("apagar-nick", null), ("suspender-social", "3") })
        {
            var p = await Player("Prazo");
            await Decide(await Report(await Player("Outro"), p), decision, days);
            await Age($"subject = '{p.UserId}'", "39 days 23 hours");
            await _db.ExecAsync($"""
                UPDATE social_reports SET created_at = now() - interval '41 days' WHERE subject = '{p.UserId}';
                ALTER TABLE social_moderation DISABLE TRIGGER USER;
                UPDATE social_moderation SET until = now() - interval '1 day' WHERE subject = '{p.UserId}' AND until IS NOT NULL;
                ALTER TABLE social_moderation ENABLE TRIGGER USER
                """);
            await Purge();
            Assert.Equal((1, 1), await Kept(p));
            if (decision == "apagar-nick")
                Assert.Equal("409 NICKNAME_NOT_ALLOWED", (await Nick(p, "Prazo")).Code);
            await Age($"subject = '{p.UserId}'", "40 days 1 hour");
            await Purge();
            Assert.Equal((0, 0), await Kept(p));
            if (decision == "apagar-nick")
                Assert.Equal("200", (await Nick(p, "Prazo")).Code);
        }
    }

    [Fact(DisplayName = "MOD-09 a decisão fica enquanto a suspensão durar, só a dela; a denúncia sai no máximo aos 180 dias")]
    public async Task MOD_09_Purge_while_suspended()
    {
        var held = await Player("Preso");
        var (a, b) = (await Report(await Player("Uma"), held), await Report(await Player("Dois"), held));
        await Decide(a, "suspender-social", "sem-prazo");
        await Decide(b, "sem-acao");
        await Age($"subject = '{held.UserId}'", "100 days");
        await Purge();
        Assert.Equal((1, 1), await Kept(held)); // a outra decisão não esperou a suspensão
        Assert.DoesNotContain(a, await Run("listar.sql"));

        await _db.ExecAsync($"UPDATE social_reports SET created_at = now() - interval '181 days' WHERE subject = '{held.UserId}'");
        await Age($"subject = '{held.UserId}'", "181 days");
        await Purge();
        Assert.Equal((1, 0), await Kept(held));
        await Undo(a, "suspender-social"); // a denúncia já saiu; a decisão ainda se desfaz
        Assert.Equal("200", (await Nick(held, "Preso")).Code);
        await Purge();
        Assert.Equal((2, 0), await Kept(held)); // o "desfazer" também fica 40 dias, com a decisão
        await Age($"subject = '{held.UserId}'", "41 days");
        await Purge();
        Assert.Equal((0, 0), await Kept(held));

        // Conta excluída não tem mais suspensão: só os 40 dias.
        var gone = await Player("Fugiu");
        await Decide(await Report(await Player("Outro"), gone), "suspender-social", "sem-prazo");
        await Age($"subject = '{gone.UserId}'", "41 days");
        await Purge();
        Assert.Equal((1, 1), await Kept(gone));
        Assert.Equal("200", (await gone.DeleteAsync()).Code());
        await Purge();
        Assert.Equal((0, 0), await Kept(gone));
    }

    [Fact(DisplayName = "MOD-09 denúncia sem decisão, ou com a decisão desfeita, fica até 180 dias e continua na lista")]
    public async Task MOD_09_Purge_open_reports()
    {
        var bad = await Player("Aberto");
        var (never, undone) = (await Report(await Player("Uma"), bad), await Report(await Player("Dois"), bad));
        await Decide(undone, "sem-acao");
        await Undo(undone, "sem-acao");
        await Age($"subject = '{bad.UserId}'", "41 days");
        await _db.ExecAsync($"UPDATE social_reports SET created_at = now() - interval '179 days' WHERE subject = '{bad.UserId}'");
        await Purge();
        Assert.Equal((0, 2), await Kept(bad));
        var list = await Run("listar.sql");
        Assert.Contains(never, list);
        Assert.Contains(undone, list);
        await _db.ExecAsync($"UPDATE social_reports SET created_at = now() - interval '181 days' WHERE subject = '{bad.UserId}'");
        await Purge();
        Assert.Equal((0, 0), await Kept(bad));
    }

    [Fact(DisplayName = "MOD-14 SEC-S1-54 a vítima vê o suspenso como conta comum e remove, bloqueia, desbloqueia e denuncia; o pedido dele dá 404 (SEC-S1-59)")]
    public async Task MOD_14_Victim()
    {
        var bad = await Player("Agressor");
        var (remover, blocker, reporter, decliner) = (await Player("Remove"), await Player("Bloqueia"), await Player("Denuncia"), await Player("Recusa"));
        var (former, holder, stranger) = (await Player("Antigo"), await Player("Segura"), await Player("Estranho"));
        var (f1, f2, f3) = (await Befriend(remover, bad), await Befriend(blocker, bad), await Befriend(reporter, bad));
        var old = await Befriend(former, bad);
        Assert.Equal("204", await Post(former, "remove", new { friendId = old }));
        Assert.Equal("204", await Post(holder, "blocks", new { friendId = await Befriend(holder, bad) }));
        var requestId = await Request(bad, decliner);
        var later = await Player("Depois");
        var laterId = await Request(bad, later);
        var code = await Code(bad);
        var (friends, blocked) = ((await List(remover)).GetProperty("friends").GetRawText(), (await List(holder)).GetProperty("blocked").GetRawText());
        await Decide(await Report(await Player("Delator"), bad, "harassment"), "suspender-social", "sem-prazo");

        // Nenhum sinal: as listas ficam byte a byte como antes.
        Assert.Equal(friends, (await List(remover)).GetProperty("friends").GetRawText());
        Assert.Equal(blocked, (await List(holder)).GetProperty("blocked").GetRawText());
        Assert.Equal("409 ALREADY_FRIENDS", await Post(remover, "requests", new { code }));
        Assert.Equal("409 BLOCKED_BY_YOU", await Post(holder, "requests", new { code }));
        Assert.Equal("202", await Post(stranger, "requests", new { code }));
        Assert.Equal(1, await Count($"friend_requests WHERE sender = '{stranger.UserId}' AND hidden"));
        Assert.Empty(await Items(decliner, "incoming"));

        Assert.Equal("204", await Post(reporter, "reports", new { friendId = f3, reason = "harassment" }));
        Assert.Equal("204", await Post(former, "reports", new { friendId = old, reason = "harassment" }));
        Assert.Equal("204", await Post(former, "blocks", new { friendId = old }));
        Assert.Equal("204", await Post(remover, "remove", new { friendId = f1 }));
        Assert.Equal("204", await Post(blocker, "blocks", new { friendId = f2, report = "harassment" }));
        Assert.Equal("404 NOT_FOUND", await Post(decliner, "requests/accept", new { requestId }));
        Assert.Equal("404 NOT_FOUND", await Post(decliner, "requests/decline", new { requestId }));
        Assert.Equal("404 NOT_FOUND", await Post(later, "requests/decline", new { requestId = laterId }));
        Assert.Equal("204", await Post(decliner, "reports", new { requestId, reason = "harassment" }));
        Assert.Equal("204", await Post(decliner, "blocks", new { requestId }));
        Assert.Equal("204", await Post(holder, "blocks/remove", new { blockId = (await Items(holder, "blocked"))[0].GetProperty("blockId").GetGuid() }));
        Assert.Empty(await Items(holder, "blocked"));
        Assert.Empty(await Items(remover, "friends"));
        Assert.Empty(await Items(blocker, "friends"));
        Assert.Equal(3, await Count($"user_blocks WHERE blocked = '{bad.UserId}'"));
        Assert.Equal(5, await Count($"social_reports WHERE subject = '{bad.UserId}'"));

        // Fim do prazo: quem agiu não o vê de volta.
        await _db.ExecAsync($"UPDATE users SET social_suspended_until = now() - interval '1 minute' WHERE id = '{bad.UserId}'");
        Assert.Empty(await Items(remover, "friends"));
        Assert.Empty(await Items(decliner, "incoming"));
        Assert.Equal(laterId, Assert.Single(await Items(later, "incoming")).GetProperty("requestId").GetGuid()); // o pedido volta e pode ser recusado
        Assert.Equal("204", await Post(later, "requests/decline", new { requestId = laterId }));
        Assert.Empty(await Items(later, "incoming"));
    }

    [Theory(DisplayName = "MOD-15 SEC-S1-56 o fim da amizade apaga o pedido feito ao amigo inativo, igual ao remover e ao bloquear, e dá para readicionar")]
    [InlineData("remove")]
    [InlineData("blocks")]
    public async Task MOD_15_Leftover_request(string end)
    {
        var (a, b) = (await Player("Pediu"), await Player("Inativo"));
        var friendId = await Befriend(a, b);
        var code = await Code(b);
        await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{b.UserId}'");
        Assert.Equal("202", await Post(a, "requests", new { code }));
        await _db.ExecAsync($"UPDATE users SET status = 'active' WHERE id = '{b.UserId}'");

        Assert.Equal("204", await Post(b, end, new { friendId }));
        Assert.Empty(await Items(a, "outgoing"));
        // O outro lado, removido ou bloqueado, recebe a mesma resposta e continua sem chegar a ninguém.
        Assert.Equal("202", await Post(a, "requests", new { code }));
        Assert.Single(await Items(a, "outgoing"));
        Assert.Empty(await Items(b, "incoming"));

        // Quem encerrou a amizade tinha o pedido sobrando: agora consegue readicionar.
        var (c, d) = (await Player("Volta"), await Player("Voltou"));
        friendId = await Befriend(c, d);
        code = await Code(d);
        await _db.ExecAsync($"UPDATE users SET status = 'banned' WHERE id = '{d.UserId}'");
        Assert.Equal("202", await Post(c, "requests", new { code }));
        await _db.ExecAsync($"UPDATE users SET status = 'active' WHERE id = '{d.UserId}'");
        Assert.Equal("204", await Post(c, end, new { friendId }));
        if (end == "blocks")
            Assert.Equal("204", await Post(c, "blocks/remove", new { blockId = (await Items(c, "blocked"))[0].GetProperty("blockId").GetGuid() }));
        Assert.Equal("202", await Post(c, "requests", new { code }));
        Assert.Single(await Items(d, "incoming"));
    }

    [Fact(DisplayName = "MOD-16 SEC-S1-57 a limpeza em lotes de um, com linhas presas, não reabre denúncia nem faz valer decisão desfeita")]
    public async Task MOD_16_Purge_batches()
    {
        var (x, y) = (await Player("Lote_Um"), await Player("Lote_Dois"));
        var (rx, ry) = (await Report(await Player("Outro"), x), await Report(await Player("Outro"), y));
        await Decide(ry, "sem-acao");
        await Decide(rx, "suspender-social", "sem-prazo");
        await Undo(rx, "suspender-social");
        await Decide(rx, "sem-acao");
        var ours = $"subject IN ('{x.UserId}', '{y.UserId}')";
        await Age(ours, "41 days");
        // Decisão recente no mesmo caso: ele espera inteiro, senão a antiga sairia sem o "desfazer" ou o contrário.
        await Age($"{ours} AND action = 'undo'", "1 day");
        async Task Step(int batch)
        {
            await Purge(batch);
            Assert.Equal(0, await Count($"social_reports_open WHERE {ours}"));
            Assert.Equal(0, await Count($"social_moderation_active WHERE {ours} AND action = 'suspend_social'"));
        }
        await Step(1000);
        Assert.Equal(((3, 1), (0, 0)), (await Kept(x), await Kept(y)));

        await Age(ours, "41 days");
        // Presa por outra transação (decidir e excluir travam a conta; a exclusão de quem denunciou trava a denúncia): fica para depois, sem esperar.
        foreach (var held in new[] { $"users WHERE id = '{x.UserId}'", $"social_reports WHERE subject = '{x.UserId}'" })
        {
            await using var conn = await _db.DataSource.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await using var cmd = new NpgsqlCommand($"SELECT 1 FROM {held} FOR UPDATE", conn, tx);
            await cmd.ExecuteNonQueryAsync();
            await Step(1000);
            Assert.Equal((3, 1), await Kept(x));
        }
        for (var i = 0; i < 6; i++) await Step(1);
        Assert.Equal((0, 0), await Kept(x));
    }

    [Fact(DisplayName = "SEC-S1-152 a api é o único papel com EXECUTE concedido na consulta de nick removido")]
    public async Task Erased_nickname_query_has_restricted_execute()
    {
        Assert.Equal(1, await Count("""
            pg_proc p WHERE p.oid = 'public.limiar_nickname_was_erased(uuid,text)'::regprocedure
              AND has_function_privilege('limiar_app', p.oid, 'EXECUTE')
              AND NOT has_function_privilege('public', p.oid, 'EXECUTE')
              AND NOT EXISTS (
                SELECT 1 FROM aclexplode(p.proacl) acl
                 WHERE acl.privilege_type = 'EXECUTE' AND acl.grantee NOT IN (p.proowner, 'limiar_app'::regrole)
              )
            """));
    }

    [Theory(DisplayName = "MOD-10 nem o dono do banco edita ou apaga o registro de decisões")]
    [InlineData("UPDATE social_moderation SET reason = 'outro motivo qualquer'")]
    [InlineData("UPDATE social_moderation SET nickname = 'Troca'")]
    [InlineData("DELETE FROM social_moderation")]
    [InlineData("TRUNCATE social_moderation")]
    public async Task MOD_10_Append_only(string sql)
    {
        await Decide(await Report(await Player("Outro"), await Player("Registro")), "apagar-nick");
        var ex = await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync(sql));
        Assert.Contains("nao se edita", ex.MessageText);
    }

    [Fact(DisplayName = "MOD-13 suspender o social e apagar o nick não tocam fichas, itens, sessão nem status da conta")]
    public async Task MOD_13_Nothing_else()
    {
        var bad = await Player("Joga");
        var id = await Report(await Player("Outro"), bad);
        var snapshot = $"""
            SELECT concat_ws('|', u.status, u.display_name, w.balance, (SELECT count(*) FROM chip_ledger WHERE user_id = u.id),
              (SELECT count(*) FROM refresh_tokens WHERE user_id = u.id AND revoked_at IS NULL), (SELECT count(*) FROM user_cosmetics WHERE user_id = u.id),
              (SELECT count(*) FROM security_flags WHERE user_id = u.id)) FROM users u JOIN wallets w ON w.user_id = u.id WHERE u.id = '{bad.UserId}'
            """;
        var before = await Text(snapshot);
        await Decide(id, "suspender-social", "sem-prazo");
        await Decide(id, "apagar-nick");
        Assert.Equal(before, await Text(snapshot));
        Assert.Equal("200", (await bad.Http.GetAsync("/api/wallet", bad.Access)).Code());
        Assert.Equal("200", (await bad.Http.GetAsync("/api/me", bad.Access)).Code());
        Assert.Equal("200", (await bad.Http.PostAsync("/api/auth/refresh", new { refreshToken = bad.Refresh })).Code());
    }
}
