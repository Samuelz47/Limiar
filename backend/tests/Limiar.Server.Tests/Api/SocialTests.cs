using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Matchmaking;
using Limiar.Server.Security.Jobs;
using Limiar.Server.Social;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;

namespace Limiar.Server.Tests.Api;

[Collection("pg")]
public sealed partial class SocialTests(PgContainerFixture pg) : IAsyncLifetime
{
    private PgDatabase _db = null!;
    private StoreApp _app = null!;
    private const string Root = "/api/friends";

    public async Task InitializeAsync()
    {
        _db = await pg.CreateAsync();
        _app = App();
    }

    private StoreApp App(params (string Key, string Value)[] options)
    {
        var settings = new Dictionary<string, string>
        {
            ["Social:Enabled"] = "true", ["Social:RequestsPerMinute"] = "10000", ["Social:SendsPerMinute"] = "10000",
            ["Social:SendsPerIpPerMinute"] = "10000",
        };
        foreach (var (key, value) in options) settings["Social:" + key] = value;
        return new StoreApp(_db.AppConnectionString, stores: false, settings);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    private async Task<Phone> Player(string nick = "Corvo")
    {
        var p = await _app.GuestAsync();
        await Nick(p, new { nickname = nick, rulesAccepted = true });
        return p;
    }

    private static async Task<JsonElement> Nick(Phone p, object body, string expected = "200")
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, "/api/me/nickname") { Content = JsonContent.Create(body) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.Access);
        using var res = await p.Http.SendAsync(req);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected, (res.StatusCode, json).Code());
        Assert.True(res.Headers.CacheControl?.NoStore);
        return json;
    }

    private static async Task<JsonElement> List(Phone p)
    {
        var res = await p.Http.GetAsync(Root, p.Access);
        Assert.Equal("200", res.Code());
        return res.Body;
    }

    private static async Task<string> Code(Phone p) => (await List(p)).GetProperty("code").GetString()!;
    private static async Task<JsonElement[]> Items(Phone p, string list) => [.. (await List(p)).GetProperty(list).EnumerateArray()];
    private static async Task<Guid> Id(Phone p, string list) =>
        Assert.Single(await Items(p, list)).GetProperty(list switch { "friends" => "friendId", "blocked" => "blockId", _ => "requestId" }).GetGuid();

    private static async Task<JsonElement> Post(Phone p, string path, object? body, string expected = "204")
    {
        var r = await p.Http.PostAsync(Root + "/" + path, body, p.Access);
        Assert.Equal(expected, r.Code());
        return r.Body;
    }

    private static async Task<Guid[]> Ids(Phone p, string list, string field) =>
        [.. (await Items(p, list)).Select(x => x.GetProperty(field).GetGuid())];

    private static async Task<Guid> Send(Phone a, Phone b)
    {
        var before = await Ids(a, "outgoing", "requestId");
        var r = await Post(a, "requests", new { code = await Code(b) }, "202");
        Assert.Equal("""{"status":"pending"}""", r.GetRawText());
        return Assert.Single((await Ids(a, "outgoing", "requestId")).Except(before));
    }

    private static async Task<Guid> Friends(Phone a, Phone b)
    {
        var before = await Ids(a, "friends", "friendId");
        var requestId = await Send(a, b);
        var r = await Post(b, "requests/accept", new { requestId }, "200");
        Assert.Equal("friends", r.GetProperty("status").GetString());
        return Assert.Single((await Ids(a, "friends", "friendId")).Except(before));
    }

    [Fact(DisplayName = "SOC-01 desligado preserva o lobby e não registra as rotas")]
    public async Task SOC_01_Off()
    {
        await using var app = new StoreApp(_db.AppConnectionString, false);
        var p = await app.GuestAsync();
        var me = await p.Http.GetAsync("/api/me", p.Access);
        Assert.Equal(new[] { "userId", "displayName", "equipped", "seatedTableId", "links", "deletion" },
            me.Body.EnumerateObject().Select(x => x.Name));
        Assert.Equal(HttpStatusCode.NotFound, (await p.Http.GetAsync(Root, p.Access)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await p.Http.PutAsJsonAsync("/api/me/nickname", new { })).StatusCode);
        foreach (var route in new[] { "code/rotate", "requests", "requests/accept", "requests/decline", "requests/cancel",
            "remove", "blocks", "blocks/remove", "reports" })
            Assert.Equal(HttpStatusCode.NotFound, (await p.Http.PostAsync(Root + "/" + route, null, p.Access)).Status);

        var config = new ConfigurationBuilder().AddInMemoryCollection([]).Build();
        config["Social:PrivateTables:Enabled"] = "true";
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddSocial(config, ""));
        config["Social:PrivateTables:Enabled"] = "false";
        config["Social:Enabled"] = "true";
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddSocial(config, ""));
    }

    [Fact(DisplayName = "SOC-02 formato, lista, consentimento, imitação e espera")]
    public async Task SOC_02_Nickname()
    {
        var a = await _app.GuestAsync();
        var b = await Player("Botelho");
        await Post(a, "requests", new { code = await Code(b) }, "409 NICKNAME_REQUIRED");
        await Nick(a, new { nickname = "Abc" }, "409 RULES_REQUIRED");
        await Nick(a, new { rulesAccepted = true }, "400 INVALID_REQUEST");
        foreach (var nickname in new[] { "a", "1Abc", " a_X", "Cão", "A__B", "Letra_", "Foo\n", "abcdefghijklmnopq" })
            await Nick(a, new { nickname, rulesAccepted = true }, "400 NICKNAME_INVALID");
        foreach (var nickname in new[] { "Admin", "B_0_t", "L1m1ar", "SuP0rt3", "M4_c4c0", "Corvo_Puta99", "Feliz_Lobo_123" })
            await Nick(a, new { nickname, rulesAccepted = true }, "409 NICKNAME_NOT_ALLOWED");
        var req = await Send(b, a);
        await Post(a, "requests/accept", new { requestId = req }, "409 NICKNAME_REQUIRED");
        // Nome fixo: o sorteado pode passar das 16 letras do nick.
        var g = await _app.GuestAsync();
        await _db.ExecAsync($"UPDATE users SET display_name = 'Calmo_Urso_456' WHERE id = '{g.UserId}'");
        await Nick(await _app.GuestAsync(), new { nickname = "Calmo_Urso_456", rulesAccepted = true }, "409 NICKNAME_NOT_ALLOWED");
        await Nick(g, new { nickname = "Calmo_Urso_456", rulesAccepted = true });
        var nick = await Nick(a, new { nickname = "Corvo_Azul", rulesAccepted = true });
        var next = nick.GetProperty("nextChangeAt").GetInt64();
        Assert.Equal(next, (await Nick(a, new { nickname = "Corvo_Azul" })).GetProperty("nextChangeAt").GetInt64());
        await Post(a, "requests/accept", new { requestId = req }, "200");
        var c = await Player("C0rv0Azul");
        await Send(c, b);
        Assert.True(Assert.Single(await Items(b, "incoming")).GetProperty("similarToFriend").GetBoolean());
        await Nick(a, new { nickname = (string?)null });
        Assert.Equal(next, (await Nick(a, new { nickname = "Outro" }, "429 NICKNAME_COOLDOWN")).GetProperty("nextChangeAt").GetInt64());
        Assert.Equal(JsonValueKind.Null, Assert.Single(await Items(b, "friends")).GetProperty("nickname").ValueKind);
        await _db.ExecAsync($"UPDATE users SET nickname_next_change_at = now() - interval '1 minute' WHERE id = '{a.UserId}'");
        await Nick(a, new { nickname = "Botelho" });
        Assert.Equal("Corvo_Azul", Assert.Single(await Items(b, "friends")).GetProperty("previousNickname").GetString());
        Assert.Equal(1, await _db.ScalarAsync($"SELECT count(*) FROM users WHERE id = '{a.UserId}' AND rules_accepted_at IS NOT NULL"));
        await _db.ExecAsync($"UPDATE users SET previous_nickname_until = now() - interval '1 minute' WHERE id = '{a.UserId}'");
        Assert.Equal(JsonValueKind.Null, Assert.Single(await Items(b, "friends")).GetProperty("previousNickname").ValueKind);
    }

    [Fact(DisplayName = "SOC-03 JWT renovado, evento e snapshot só com o nome gerado")]
    public async Task SOC_03_PublicTable()
    {
        await using var host = new AppHost(seed: 3, settings: new Dictionary<string, string?>
        {
            ["ConnectionStrings:Limiar"] = _db.AppConnectionString, ["Auth:DevicePepper"] = ServerFactory.TestPepper,
            ["Social:Enabled"] = "true",
        });
        var a = await host.GuestAsync();
        var b = await host.GuestAsync();
        var generated = (await a.Http.GetAsync("/api/me", a.Access)).Body.GetProperty("displayName").GetString()!;
        await Nick(a, new { nickname = "Nebulosa", rulesAccepted = true });
        var token = (await a.RefreshAsync()).Body.GetProperty("accessToken").GetString()!;
        var me = (await a.Http.GetAsync("/api/me", token)).Body;
        Assert.Equal(generated, me.GetProperty("displayName").GetString());
        Assert.Equal("Nebulosa", me.GetProperty("nickname").GetString());
        var claims = System.Text.Encoding.UTF8.GetString(Microsoft.IdentityModel.Tokens.Base64UrlEncoder.DecodeBytes(token.Split('.')[1]));
        Assert.Contains(generated, claims);
        Assert.DoesNotContain("Nebulosa", claims);
        var observer = await host.ConnectAsync(b.UserId, accessToken: b.Access);
        Assert.True((await observer.JoinAsync()).Ok);
        var self = await host.ConnectAsync(a.UserId, accessToken: token);
        Assert.True((await self.JoinAsync()).Ok);
        await host.RunUntilAsync(() => observer.Received.Any(f => GameClient.Type(f) == "SeatChanged" && f.GetRawText().Contains(generated)));
        var snapshot = (await observer.ResyncAsync()).Payload.GetRawText();
        Assert.Contains(generated, snapshot);
        Assert.DoesNotContain("Nebulosa", snapshot);
        Assert.All(observer.Received, frame => Assert.DoesNotContain("Nebulosa", frame.GetRawText()));
    }

    [Fact(DisplayName = "SOC-04 pedido, aceite, remoção, recusa e cancelamento")]
    public async Task SOC_04_Lifecycle()
    {
        var a = await Player();
        var b = await Player();
        var friendId = await Friends(a, b);
        Assert.Equal(friendId, await Id(b, "friends"));
        await Post(a, "remove", new { friendId });
        Assert.Empty(await Items(b, "friends"));
        var requestId = await Send(a, b);
        await Post(b, "requests/decline", new { requestId });
        Assert.Empty(await Items(b, "incoming"));
        Assert.Equal(requestId, await Id(a, "outgoing"));
        await Post(a, "requests/cancel", new { requestId });
        Assert.Empty(await Items(a, "outgoing"));
    }

    [Fact(DisplayName = "PRV-26 trava de boot fail-closed da partida privada")]
    public void PRV_26_PrivateTables_BootGuard()
    {
        static Dictionary<string, string?> Valid() => new()
        {
            ["ConnectionStrings:Limiar"] = "Host=localhost;Database=limiar",
            ["Social:Enabled"] = "true",
            ["Social:Rooms:Enabled"] = "true",
            ["Social:PrivateTables:Enabled"] = "true",
            ["SecurityJobs:Private:Pair24hChips"] = "1000",
            ["SecurityJobs:Private:Pair7dChips"] = "3000",
            ["SecurityJobs:Private:AllInCount24h"] = "3",
            ["SecurityJobs:Private:AllInChips24h"] = "500",
            ["SecurityJobs:Private:Split24hChips"] = "1500",
            ["SecurityJobs:Private:Chain24hChips"] = "800",
            ["SecurityJobs:Private:BotBridge24hChips"] = "600",
            ["SecurityJobs:Private:BotGain24hChips"] = "2000",
            ["SecurityJobs:Private:BotGain7dChips"] = "5000",
            ["SecurityJobs:Private:PurchaseLossChips"] = "1000",
            ["SecurityJobs:Private:PurchaseLossShare"] = "0.5",
            ["SecurityJobs:Private:BankDailyLossAlert"] = "5000",
        };
        static IConfiguration Cfg(Dictionary<string, string?> d) => new ConfigurationBuilder().AddInMemoryCollection(d).Build();
        static HostingEnvironment Env(string name) => new() { EnvironmentName = name };

        // Ligada: sobe em Development e Staging, registrando PrivateTableOptions, IPrivateEntryGate e PrivateSignalOptions.
        foreach (var envName in new[] { "Development", "Staging" })
        {
            var services = new ServiceCollection();
            services.AddPrivateTables(Cfg(Valid()), Env(envName));
            Assert.Contains(services, d => d.ServiceType == typeof(PrivateTableOptions));
            Assert.Contains(services, d => d.ServiceType == typeof(IPrivateEntryGate));
            Assert.Contains(services, d => d.ServiceType == typeof(PrivateSignalOptions));
        }

        // Ligada em Production ou ambiente desconhecido: recusa.
        foreach (var badEnv in new[] { "Production", "Prod", "QA", "" })
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPrivateTables(Cfg(Valid()), Env(badEnv)));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPrivateTables(Cfg(Valid()), env: null));

        // Com qualquer chave de compra real preenchida (Google ou Apple): recusa.
        foreach (var key in new[]
        {
            "Purchases:Google:PackageName", "Purchases:Google:ServiceAccountJson",
            "Purchases:Apple:BundleId", "Purchases:Apple:PrivateKey",
        })
        {
            var d = Valid();
            d[key] = "valor-teste";
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPrivateTables(Cfg(d), Env("Staging")));
        }

        // Chaves vazias do compose (ex.: `${VAR:-}`) NÃO bloqueiam.
        {
            var d = Valid();
            d["Purchases:Google:PackageName"] = "";
            d["Purchases:Apple:BundleId"] = "   ";
            new ServiceCollection().AddPrivateTables(Cfg(d), Env("Staging"));
        }

        // Sem Social:Enabled, sem Rooms:Enabled, sem SecurityJobs:Enabled (SEC-S1-203), sem ConnectionStrings:Limiar: recusa.
        foreach (var (key, val) in new (string, string?)[]
        {
            ("Social:Enabled", "false"), ("Social:Rooms:Enabled", "false"), ("SecurityJobs:Enabled", "false"),
            ("ConnectionStrings:Limiar", ""),
            ("Social:PrivateTables:MaxBotReplacements", "-1"), ("Social:PrivateTables:MaxBotReplacements", "5"),
            ("Social:PrivateTables:DailyLossLimit", "199"), ("Social:PrivateTables:DailyLossLimit", "10001"),
            ("Social:PrivateTables:DailyLossLimit", "0"),
        })
        {
            var d = Valid();
            d[key] = val;
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPrivateTables(Cfg(d), Env("Staging")));
        }

        // SecurityJobs:Enabled explícito em true sobe normalmente.
        {
            var d = Valid();
            d["SecurityJobs:Enabled"] = "true";
            new ServiceCollection().AddPrivateTables(Cfg(d), Env("Staging"));
        }

        // MaxBotReplacements 0 e 4 aceitos.
        foreach (var okBots in new[] { "0", "2", "4" })
        {
            var d = Valid();
            d["Social:PrivateTables:MaxBotReplacements"] = okBots;
            new ServiceCollection().AddPrivateTables(Cfg(d), Env("Staging"));
        }

        // Falta qualquer um dos 12 limites de SecurityJobs:Private:* (ou valor <= 0 / fração > 1): recusa.
        var signalKeys = Valid().Keys.Where(k => k.StartsWith("SecurityJobs:Private:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(12, signalKeys.Length);
        foreach (var missing in signalKeys)
        {
            var d = Valid();
            d.Remove(missing);
            var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPrivateTables(Cfg(d), Env("Staging")));
            Assert.Contains(missing, ex.Message);
        }
        {
            var d = Valid();
            d["SecurityJobs:Private:PurchaseLossShare"] = "1.1";
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPrivateTables(Cfg(d), Env("Staging")));
        }

        // Desligada: sobe normalmente em Production, com compras configuradas, SecurityJobs desligado e sem SecurityJobs:Private:*, e não registra nada privado.
        var off = new Dictionary<string, string?>
        {
            ["Social:PrivateTables:Enabled"] = "false",
            ["SecurityJobs:Enabled"] = "false",
            ["Purchases:Google:PackageName"] = "com.example.limiar",
        };
        var offServices = new ServiceCollection();
        offServices.AddPrivateTables(Cfg(off), Env("Production"));
        Assert.DoesNotContain(offServices, d => d.ServiceType == typeof(PrivateTableOptions));
        Assert.DoesNotContain(offServices, d => d.ServiceType == typeof(IPrivateEntryGate));
        Assert.DoesNotContain(offServices, d => d.ServiceType == typeof(PrivateSignalOptions));
    }
}
