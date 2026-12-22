using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão pós-merge do Security do #146 (<c>sku</c> malformado e log do <c>503</c> do equipar),
/// <c>docs/reviews/m4-146-147-security-review.md</c> (D-113). Os <c>SEC_R146_01_*</c> cobrem a correção do finding (P-271);
/// os outros são propriedades que o #146 tem de manter. Onde o status importa, o
/// servidor é o Kestrel de verdade: o TestServer repassa a exceção em vez de responder <c>500</c>.
/// </summary>
[Collection("pg")]
public sealed class Review146SecurityTests(PgContainerFixture fx)
{
    private const string Purchase = "/api/shop/purchase", Equip = "/api/cosmetics/equip";

    /// <summary>
    /// Nenhum corpo que o cliente consiga montar vira <c>500</c> nas duas rotas: ausente, <c>null</c>, tipo JSON errado,
    /// surrogate solto, UTF-8 inválido, truncado, aninhado, e <c>type</c> malformado ou enorme no equipar.
    /// </summary>
    [Fact]
    public async Task Malformed_bodies_are_4xx_on_the_real_server_without_effect()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        app.UseKestrel(0);
        app.StartServer();
        const string key = "\"idempotencyKey\":\"5b0c2d0e-6a1f-4a57-9d3b-1f0a4c1f0001\"";
        const string json = "application/json";
        static byte[] U(string s) => Encoding.UTF8.GetBytes(s);
        static string Sku(string value) => $"{{\"type\":\"avatar\",\"sku\":{value},{key}}}";
        static string Type(string value) => $"{{\"type\":{value},\"sku\":\"avatar_owl\"}}";
        var bodies = new (string Name, byte[]? Body, string? ContentType, int Status)[]
        {
            ("sem corpo", null, null, 400),
            ("vazio", [], json, 400),
            ("null", U("null"), json, 400),
            ("array", U("[]"), json, 400),
            ("número", U("1"), json, 400),
            ("objeto vazio", U("{}"), json, 400),
            ("sku null", U(Sku("null")), json, 400),
            ("sku número", U(Sku("1")), json, 400),
            ("sku array", U(Sku("[\"avatar_owl\"]")), json, 400),
            ("sku objeto", U(Sku("{}")), json, 400),
            ("sku surrogate solto", U(Sku("\"\\ud800\"")), json, 400),
            ("sku UTF-8 inválido", [.. "{\"type\":\"avatar\",\"sku\":\""u8, 0xC3, 0x28, .. "\"}"u8], json, 400),
            ("type null", U(Type("null")), json, 400),
            ("type número", U(Type("7")), json, 400),
            ("type surrogate solto", U(Type("\"\\ud800\"")), json, 400),
            ("type U+0000", U(Type("\"avatar\\u0000\"")), json, 400),
            ("type de 1 MB", U(Type($"\"{new string('a', 1 << 20)}\"")), json, 400),
            ("chave número", U("{\"sku\":\"back_waves\",\"idempotencyKey\":1}"), json, 400),
            ("chave surrogate", U("{\"sku\":\"back_waves\",\"idempotencyKey\":\"\\ud800\"}"), json, 400),
            ("truncado", U("{\"sku\":\"back"), json, 400),
            ("aninhado", U("{\"sku\":" + new string('[', 5_000)), json, 400),
            ("text/plain", U("{}"), "text/plain", 415),
        };
        foreach (var route in new[] { Purchase, Equip })
        {
            var (http, userId, _) = await LoginAsync(app); // 30/min por conta
            var before = await StateAsync(db, userId);
            foreach (var (name, body, contentType, status) in bodies)
                Assert.True(status == (int)await SendAsync(http, route, body, contentType), $"{route}: {name}");
            Assert.Equal(before, await StateAsync(db, userId));
        }
    }

    /// <summary>
    /// <b>SEC-R146-01 (Info, anterior ao #146), corrigido (P-271):</b> um <c>charset</c> desconhecido no <c>Content-Type</c>
    /// dava <c>500</c> nas duas rotas da loja e levava o texto do cliente para o log. Agora é <c>415</c> antes de ler o
    /// corpo, nada do cliente vai para o log e nada é gravado. As rotas de auth, que leem o corpo por conta própria,
    /// seguem respondendo <c>400</c>.
    /// </summary>
    [Fact]
    public async Task SEC_R146_01_unknown_charset_is_415_in_the_shop_and_stays_out_of_the_log()
    {
        await using var db = await fx.CreateAsync();
        var logs = new FullLogs();
        await using var root = new RewardsApp(db.ConnectionString, TimeProvider.System);
        await using var app = root.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        app.UseKestrel(0);
        app.StartServer();
        var (http, userId, _) = await LoginAsync(app);
        var before = await StateAsync(db, userId);
        const string charset = "application/json; charset=texto-do-cliente";
        foreach (var route in new[] { "/api/auth/guest", "/api/auth/refresh" })
            Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(http, route, "{}"u8.ToArray(), charset));
        Assert.DoesNotContain(logs.Lines, l => l.Contains("texto-do-cliente"));
        foreach (var route in new[] { Purchase, Equip })
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, await SendAsync(http, route, "{}"u8.ToArray(), charset));
        Assert.DoesNotContain(logs.Lines, l => l.Contains("texto-do-cliente"));
        Assert.Equal(before, await StateAsync(db, userId));
    }

    /// <summary>
    /// SEC-R146-01: todo <c>charset</c> que não seja <c>utf-8</c>, inclusive conhecido, vazio ou repetido, é <c>415</c> sem
    /// corpo nas duas rotas. O corpo é um pedido válido: se fosse lido, teria efeito.
    /// </summary>
    [Fact]
    public async Task SEC_R146_01_any_other_charset_is_415_without_effect()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        app.UseKestrel(0);
        app.StartServer();
        var (http, userId, _) = await LoginAsync(app);
        await db.SetBalanceAsync(userId, 10_000);
        var before = await StateAsync(db, userId);
        string[] contentTypes =
        [
            "application/json; charset=utf-16", "application/json; charset=iso-8859-1", "application/json; charset=us-ascii",
            "application/json; charset=utf8", "application/json; charset=\"x\"", "application/json; charset=\"\"",
            "application/json; charset=", "application/json; charset", "application/json; CHARSET=x",
            "application/json; charset=x; charset=utf-8", "application/json; charset=utf-8; charset=x",
            "application/json; charset=utf-8; charset=", "application/problem+json; charset=x",
        ];
        foreach (var (route, body) in ValidBodies())
            foreach (var contentType in contentTypes)
                Assert.True(HttpStatusCode.UnsupportedMediaType == await SendAsync(http, route, body, contentType),
                    $"{route}: {contentType}");
        Assert.Equal(before, await StateAsync(db, userId));
    }

    /// <summary>Sem <c>charset</c>, ou com <c>utf-8</c> em qualquer caixa e com ou sem aspas, o pedido segue como antes.</summary>
    [Fact]
    public async Task SEC_R146_01_utf8_charset_or_none_is_accepted()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        app.UseKestrel(0);
        app.StartServer();
        var (http, userId, _) = await LoginAsync(app);
        await db.SetBalanceAsync(userId, 10_000);
        string[] contentTypes =
        [
            "application/json", "application/json; charset=utf-8", "application/json; charset=UTF-8",
            "application/json; charset=\"utf-8\"", "application/json; Charset=\"Utf-8\"",
            "application/json; charset=utf-8; charset=UTF-8",
        ];
        foreach (var contentType in contentTypes)
            foreach (var (route, body) in ValidBodies())
            {
                var expected = route == Purchase ? HttpStatusCode.OK : HttpStatusCode.NoContent;
                Assert.True(expected == await SendAsync(http, route, body, contentType), $"{route}: {contentType}");
            }
    }

    /// <summary>SEC-R146-01: a autenticação continua na frente da recusa por <c>charset</c>.</summary>
    [Fact]
    public async Task SEC_R146_01_unauthenticated_request_is_still_401()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        app.UseKestrel(0);
        app.StartServer();
        var http = app.CreateClient();
        foreach (var (route, body) in ValidBodies())
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(http, route, body, "application/json; charset=x"));
    }

    private static (string Route, byte[] Body)[] ValidBodies() =>
    [
        (Purchase, "{\"sku\":\"back_waves\",\"idempotencyKey\":\"5b0c2d0e-6a1f-4a57-9d3b-1f0a4c1f0002\"}"u8.ToArray()),
        (Equip, "{\"type\":\"avatar\",\"sku\":\"avatar_owl\"}"u8.ToArray()),
    ];

    /// <summary>A recusa do <c>sku</c> vem antes do banco: com as tabelas fora do ar ela segue <c>400</c>, e um sku válido não.</summary>
    [Fact]
    public async Task Malformed_sku_is_refused_before_the_database()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        app.UseKestrel(0);
        app.StartServer();
        var (http, _, _) = await LoginAsync(app);
        await db.ExecAsync("ALTER TABLE users RENAME TO users_off; ALTER TABLE wallets RENAME TO wallets_off");

        foreach (var sku in new[] { " ", "back\0waves", "Back_waves", "back_waves\n", "ｂack_waves", "back_waves٣", new string('a', 41) })
        {
            Assert.Equal(HttpStatusCode.BadRequest,
                (await http.PostAsJsonAsync(Purchase, new { sku, idempotencyKey = Guid.NewGuid() })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(Equip, new { type = "avatar", sku })).StatusCode);
        }
        // controle: o mesmo pedido com sku válido chega ao banco
        Assert.Equal(HttpStatusCode.InternalServerError,
            (await http.PostAsJsonAsync(Purchase, new { sku = "back_waves", idempotencyKey = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError,
            (await http.PostAsJsonAsync(Equip, new { type = "avatar", sku = "avatar_owl" })).StatusCode);
    }

    /// <summary>
    /// O <c>LogError</c> do <c>503</c>, com escopos, estado e exceção, e tudo o mais que o pedido loga nos níveis de produção:
    /// nada do jogador (conta, aparelho, token) nem do que o cliente mandou. As outras recusas não logam 4501.
    /// </summary>
    [Fact]
    public async Task Equip_unavailable_log_has_nothing_of_the_player_even_in_scopes()
    {
        await using var db = await fx.CreateAsync();
        var logs = new FullLogs();
        await using var root = new RewardsApp(db.ConnectionString, TimeProvider.System);
        await using var app = root.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (http, userId, device) = await LoginAsync(app);

        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync(Equip, new { type = "avatar", sku = "avatar_owl" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync(Equip, new { type = "card_back", sku = "back_waves" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync(Equip, new { type = "avatar", sku = "avatar_nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(Equip, new { type = "marca_tipo", sku = "avatar_owl" })).StatusCode);
        Assert.DoesNotContain(logs.Lines, l => l.Contains("ShopEquipUnavailable"));

        await db.ExecAsync($"""
            DELETE FROM user_equipped WHERE user_id = '{userId}';
            UPDATE cosmetics SET sku = 'theme_gone' WHERE sku = 'theme_graphite';
            """);
        logs.Clear();
        using var req = new HttpRequestMessage(HttpMethod.Post, Equip + "?marca_query=1")
        {
            Content = JsonContent.Create(new { type = "avatar", sku = "avatar_owl", extra = "marca_corpo" }),
        };
        req.Headers.Add("X-Marca", "marca_header");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.SendAsync(req)).StatusCode);

        Assert.Single(logs.Lines, l => l.Contains("ShopEquipUnavailable") && l.StartsWith("Error"));
        var token = http.DefaultRequestHeaders.Authorization!.Parameter!;
        foreach (var secret in new[] { userId, Guid.Parse(userId).ToString("N"), device, token, "marca_", "avatar_owl" })
            Assert.DoesNotContain(logs.Lines, l => l.Contains(secret, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Idempotência como era: a recusa por formato não gasta a chave, a mesma chave escrita de outra forma é a mesma compra,
    /// oito pedidos juntos debitam uma vez, e carteira e ledger batem.
    /// </summary>
    [Fact]
    public async Task Refused_sku_does_not_burn_the_key_and_one_purchase_debits_once()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var (http, userId, _) = await LoginAsync(app);
        await db.SetBalanceAsync(userId, 10_000);
        var price = await db.ScalarAsync("SELECT price FROM cosmetics WHERE sku = 'back_waves'");
        var key = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.BadRequest,
            (await http.PostAsJsonAsync(Purchase, new { sku = "back_waves ", idempotencyKey = key })).StatusCode);
        string[] forms = [key.ToString("D"), key.ToString("N"), key.ToString("B"), key.ToString("D").ToUpperInvariant()];
        var all = await Task.WhenAll(forms.Concat(forms).Select(k => http.PostAsJsonAsync(Purchase, new { sku = "back_waves", idempotencyKey = k })));

        foreach (var res in all)
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal(10_000 - price, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("balance").GetInt64());
        }
        Assert.Equal(HttpStatusCode.Conflict,
            (await http.PostAsJsonAsync(Purchase, new { sku = "avatar_cat", idempotencyKey = key })).StatusCode);
        Assert.Equal(1, await db.ScalarAsync(
            $"SELECT count(*) FROM chip_ledger WHERE user_id = '{userId}' AND reason = 'shop_purchase' AND delta = -{price} AND ref_id = 'back_waves'"));
        Assert.Equal(await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'"),
            await db.ScalarAsync($"SELECT sum(delta)::bigint FROM chip_ledger WHERE user_id = '{userId}'"));
    }

    private static async Task<(HttpClient Http, string UserId, string Device)> LoginAsync(WebApplicationFactory<Program> app)
    {
        var http = app.CreateClient();
        var device = "dev-" + Guid.NewGuid().ToString("N");
        var res = await http.PostAsJsonAsync("/api/auth/guest", new { deviceId = device, platform = "android", appVersion = "1.0.0" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return (http, (await http.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("userId").GetString()!, device);
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient http, string route, byte[]? body, string? contentType)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, route);
        if (body is not null) req.Content = new ByteArrayContent(body);
        if (contentType is not null) req.Content!.Headers.TryAddWithoutValidation("Content-Type", contentType);
        using var res = await http.SendAsync(req);
        return res.StatusCode;
    }

    /// <summary>Lançamentos, saldo, posse e equipado da conta, num texto só.</summary>
    private static async Task<string> StateAsync(PgDatabase db, string userId)
    {
        await using var cmd = db.DataSource.CreateCommand($"""
            SELECT concat_ws('|',
                (SELECT string_agg(id || ':' || delta, ',' ORDER BY id) FROM chip_ledger WHERE user_id = '{userId}'),
                (SELECT balance FROM wallets WHERE user_id = '{userId}'),
                (SELECT string_agg(cosmetic_id::text, ',' ORDER BY cosmetic_id) FROM user_cosmetics WHERE user_id = '{userId}'),
                (SELECT concat_ws(',', table_theme_id, card_back_id, avatar_id) FROM user_equipped WHERE user_id = '{userId}'))
            """);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>Tudo o que um provider de log real veria: nível, evento, mensagem, estado, exceção e escopos (nos filtros do app).</summary>
    private sealed class FullLogs : ILoggerProvider, ISupportExternalScope
    {
        private readonly ConcurrentQueue<string> _lines = new();
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public IReadOnlyCollection<string> Lines => _lines;
        public void Clear() => _lines.Clear();
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
        public void Dispose() { }

        private static string Text(object? state) => state is IEnumerable<KeyValuePair<string, object?>> pairs
            ? string.Join(" ", pairs.Select(p => $"{p.Key}={p.Value}")) : state?.ToString() ?? "";

        private sealed class Logger(FullLogs owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var line = new StringBuilder($"{logLevel} {category} {eventId.Id}/{eventId.Name} {formatter(state, exception)} {Text(state)} {exception}");
                owner._scopes.ForEachScope((scope, sb) => sb.Append(" scope: ").Append(Text(scope)), line);
                owner._lines.Enqueue(line.ToString());
            }
        }
    }
}
