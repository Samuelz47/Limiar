using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #174 (P-271, SEC-R146-01: <c>415</c> por <c>charset</c> na loja), <c>docs/reviews/m4-174-176-security-review.md</c> (D-139). O que os testes do PR não
/// provam: cabeçalho que o <c>HttpClient</c> não deixa mandar (bytes crus num socket, Kestrel de verdade), a ordem limite de
/// taxa → recusa → corpo, e que a recusa não gasta a chave de idempotência.
/// </summary>
[Collection("pg")]
public sealed class Review174SecurityTests(PgContainerFixture fx)
{
    private const string Purchase = "/api/shop/purchase", Equip = "/api/cosmetics/equip", Marker = "marca-cliente";

    /// <summary>
    /// <c>Content-Type</c> malformado, repetido, com escape, com bytes fora do ASCII ou enorme: sempre <c>4xx</c>, sem efeito e
    /// sem o texto do cliente no log. O corpo é um pedido válido: se fosse lido, teria efeito.
    /// </summary>
    [Fact]
    public async Task SEC_R174_malformed_content_type_is_never_500_and_never_logged()
    {
        await using var db = await fx.CreateAsync();
        var logs = new Logs();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        await using var host = app.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        host.UseKestrel(0);
        host.StartServer();
        const string j = "Content-Type: application/json";
        string[] headers =
        [
            "", // corpo sem Content-Type
            "Content-Type:", "Content-Type: ;", "Content-Type: /", "Content-Type: application/", $"Content-Type: {Marker}",
            $"{j};;charset={Marker}", $"{j}; charset==utf-8", $"{j}; charset=\"{Marker}", $"{j}; charset=\"", $"{j}; charset={Marker}\"",
            $"{j}; charset=\"ut\\f-8\"", $"{j}; charset=\"\\\"utf-8\\\"\"", $"{j}; charset=\" utf-8\"", $"{j}; charset='utf-8'",
            $"{j}; charset = {Marker}", $"{j}, application/json; charset={Marker}",
            $"{j}; charset=utf-8\r\n{j}; charset={Marker}", $"{j}; charset={Marker}\r\n{j}; charset=utf-8",
            $"{j}; charset=ação-{Marker}", $"{j}; charset=\"ＵＴＦ-8\"", $"{j}; charset=utf-7", $"{j}; charset=utf-8-{Marker}",
            $"{j}; x={Marker}; charset=\"\"", $"Content-Type: application/{Marker}+json; charset={Marker}",
            $"{j}; charset={new string('a', 20_000)}{Marker}",
        ];
        foreach (var (route, body) in Bodies(Guid.NewGuid()))
        {
            var (token, userId) = await LoginAsync(host);
            await db.SetBalanceAsync(userId, 10_000);
            var before = await StateAsync(db, userId);
            foreach (var h in headers)
            {
                var status = await RawAsync(host, route, token, h, body);
                Assert.True(status is 400 or 415 or 431, $"{route} [{h[..Math.Min(h.Length, 80)]}]: {status}");
            }
            Assert.Equal(before, await StateAsync(db, userId));
        }
        Assert.DoesNotContain(logs.Lines, l => l.Contains(Marker));
    }

    /// <summary>
    /// 20.000 <c>Content-Type</c> sorteados (semente fixa) direto no delegate dos dois endpoints, com corpo que não é JSON
    /// de objeto: o delegate nunca lança, e só responde <c>400</c> (corpo lido) ou <c>415</c>.
    /// </summary>
    [Fact]
    public async Task SEC_R174_random_content_types_never_throw()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is Purchase or Equip).ToArray();
        Assert.Equal(2, endpoints.Length);
        string[] parts =
        [
            "application/json", "application/x+json", "; ", ";", "charset", "CharSet", "=", "utf-8", "UTF-8", "\"utf-8\"", "\"", "\\",
            "utf-16", "x", "\"\"", " ", ",", "\"a;b\"", "\"\\u\"", "foo=\"b\\\"c\"", "; charset=", "; charset=utf-8", "; charset=\"utf-8\"", "é", "*", "q=0.5",
        ];
        var random = new Random(174);
        var seen = new HashSet<int>();
        for (var i = 0; i < 20_000; i++)
        {
            var contentType = "application/json" + string.Concat(Enumerable.Range(0, random.Next(1, 8)).Select(_ => parts[random.Next(parts.Length)]));
            await using var scope = app.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString())], "test"));
            http.Request.Method = "POST";
            http.Request.ContentType = contentType;
            http.Request.Body = new MemoryStream("[]"u8.ToArray());
            http.Request.ContentLength = 2;
            http.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new HasBody());
            var error = await Record.ExceptionAsync(() => endpoints[i % 2].RequestDelegate!(http));
            Assert.True(error is null, $"[{contentType}]: {error}");
            Assert.True(http.Response.StatusCode is 400 or 415, $"[{contentType}]: {http.Response.StatusCode}");
            seen.Add(http.Response.StatusCode);
        }
        Assert.Equal(2, seen.Count); // os dois caminhos foram exercitados
    }

    /// <summary>
    /// A recusa sai com o corpo ainda por chegar (e sem <c>100 Continue</c>), conta no limite de 30/min da conta, e o
    /// <c>429</c> e o <c>401</c> vêm antes dela.
    /// </summary>
    [Fact]
    public async Task SEC_R174_auth_then_rate_limit_then_refusal_and_the_body_is_never_read()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        app.UseKestrel(0);
        app.StartServer();
        const string bad = "Content-Type: application/json; charset=x\r\nExpect: 100-continue";
        foreach (var route in new[] { Purchase, Equip })
        {
            var (token, _) = await LoginAsync(app);
            Assert.Equal(401, await RawAsync(app, route, null, bad, [], declaredLength: 1_000));
            var statuses = new List<int>();
            for (var i = 0; i < 61; i++) // a janela fixa pode virar uma vez no meio
                statuses.Add(await RawAsync(app, route, token, bad, [], declaredLength: 1_000));
            Assert.Equal(Enumerable.Repeat(415, 30), statuses.Take(30));
            Assert.Contains(429, statuses);
            Assert.All(statuses, s => Assert.True(s is 415 or 429, $"{s}"));
        }
    }

    /// <summary>
    /// A compra recusada pelo <c>charset</c> não gasta a chave; depois, a mesma chave mandada com as formas aceitas do
    /// cabeçalho (inclusive a reescrita, <c>"utf-8"</c> entre aspas) é uma compra só, e carteira e ledger batem.
    /// </summary>
    [Fact]
    public async Task SEC_R174_refusal_does_not_burn_the_key_and_rewritten_header_debits_once()
    {
        await using var db = await fx.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        app.UseKestrel(0);
        app.StartServer();
        var (token, userId) = await LoginAsync(app);
        await db.SetBalanceAsync(userId, 10_000);
        var price = await db.ScalarAsync("SELECT price FROM cosmetics WHERE sku = 'back_waves'");
        var (route, body) = Bodies(Guid.NewGuid())[0];

        Assert.Equal(415, await RawAsync(app, route, token, "Content-Type: application/json; charset=x", body));
        string[] ok =
        [
            "Content-Type: application/json; charset=\"utf-8\"", "Content-Type: application/json;charset=utf-8",
            "Content-Type: application/json; a=\"b;c\\\"d\"; charset=\"UTF-8\"; e=f", "Content-Type: application/json",
        ];
        Assert.All(await Task.WhenAll(ok.Concat(ok).Select(h => RawAsync(app, route, token, h, body))), s => Assert.Equal(200, s));
        Assert.Equal(1, await db.ScalarAsync(
            $"SELECT count(*) FROM chip_ledger WHERE user_id = '{userId}' AND reason = 'shop_purchase' AND delta = -{price}"));
        Assert.Equal(10_000 - price, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{userId}'"));
        Assert.Equal(10_000 - price, await db.ScalarAsync($"SELECT sum(delta)::bigint FROM chip_ledger WHERE user_id = '{userId}'"));
    }

    private static (string Route, byte[] Body)[] Bodies(Guid key) =>
    [
        (Purchase, Encoding.UTF8.GetBytes($"{{\"sku\":\"back_waves\",\"idempotencyKey\":\"{key}\"}}")),
        (Equip, "{\"type\":\"avatar\",\"sku\":\"avatar_owl\"}"u8.ToArray()),
    ];

    private static async Task<(string Token, string UserId)> LoginAsync(WebApplicationFactory<Program> app)
    {
        var http = app.CreateClient();
        var res = await http.PostAsJsonAsync("/api/auth/guest",
            new { deviceId = "dev-" + Guid.NewGuid().ToString("N"), platform = "android", appVersion = "1.0.0" });
        res.EnsureSuccessStatusCode();
        var token = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (token, (await http.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("userId").GetString()!);
    }

    /// <summary>Pedido em bytes crus; devolve o status da primeira linha. <paramref name="declaredLength"/> maior que o corpo = corpo que não chega.</summary>
    private static async Task<int> RawAsync(
        WebApplicationFactory<Program> app, string route, string? token, string headers, byte[] body, int? declaredLength = null)
    {
        var address = app.ClientOptions.BaseAddress;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, address.Port);
        var auth = token is null ? "" : $"Authorization: Bearer {token}\r\n";
        var extra = headers.Length == 0 ? "" : headers + "\r\n";
        var head = $"POST {route} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n{auth}{extra}Content-Length: {declaredLength ?? body.Length}\r\n\r\n";
        var stream = tcp.GetStream();
        await stream.WriteAsync((byte[])[.. Encoding.UTF8.GetBytes(head), .. body]);
        using var reader = new StreamReader(stream, Encoding.Latin1);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
        return int.Parse(line!.Split(' ')[1]);
    }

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

    private sealed class HasBody : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    /// <summary>Mensagem, estado, exceção e escopos, nos filtros de log do app.</summary>
    private sealed class Logs : ILoggerProvider, ISupportExternalScope, ILogger
    {
        private readonly ConcurrentQueue<string> _lines = new();
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public IReadOnlyCollection<string> Lines => _lines;
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => _scopes.Push(state);
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = new StringBuilder($"{logLevel} {eventId.Id} {formatter(state, exception)} {Text(state)} {exception}");
            _scopes.ForEachScope((scope, sb) => sb.Append(' ').Append(Text(scope)), line);
            _lines.Enqueue(line.ToString());
        }

        private static string Text(object? state) => state is IEnumerable<KeyValuePair<string, object?>> pairs
            ? string.Join(" ", pairs.Select(p => $"{p.Key}={p.Value}")) : state?.ToString() ?? "";
    }
}
