using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Server.Auth;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #201 (P-119: SEC-M4L2-05 c, SEC-M4L2-08, SEC-R141-03), <c>docs/reviews/m4-200-201-202-security-review.md</c>
/// (D-165): o saldo em cache nunca volta no tempo, nenhum débito depende dele, e o limite do lobby é da conta.
/// </summary>
[Collection("pg")]
public sealed class Review201SecurityTests(PgContainerFixture pg)
{
    /// <summary>
    /// Modelo do cache com a ordem toda sorteada: início, efeito no banco e chegada da resposta de cada operação são passos
    /// separados, inclusive os das releituras. O saldo gravado é o número da versão, então "valor velho por cima de um novo"
    /// é o cache diminuir. Quando tudo chega, o cache é o banco.
    /// </summary>
    [Fact]
    public Task SEC_R201_the_cached_balance_never_goes_back_in_any_interleaving() =>
        Task.Run(NeverGoesBack); // fora do contexto do xunit, as continuações rodam na mesma thread e o sorteio é determinístico

    private static void NeverGoesBack()
    {
        var (rereads, crossed) = (0, 0);
        for (var seed = 0; seed < 4_000; seed++)
        {
            var random = new Random(seed);
            var account = Guid.NewGuid();
            long version = 1;
            var steps = new List<Action>(); // passos prontos para acontecer, em qualquer ordem
            var running = new List<Task>();
            var cache = new BalanceCache(_ =>
            {
                rereads++;
                var answer = new TaskCompletionSource<long>();
                steps.Add(() => { var seen = version; steps.Add(() => answer.SetResult(seen)); });
                return answer.Task;
            });

            for (var i = random.Next(2, 9); i > 0; i--)
            {
                var kind = random.Next(4);
                steps.Add(() =>
                {
                    var start = kind == 0 ? 0 : cache.Begin(); // 0: o login diário não tira marca
                    steps.Add(() =>
                    {
                        var seen = kind == 1 ? version : ++version; // 1: leitura
                        steps.Add(() =>
                        {
                            if (kind == 1) { cache.Observed(account, start, seen); return; }
                            var done = cache.Changed(account, start, seen);
                            if (!done.IsCompleted) crossed++;
                            running.Add(done);
                        });
                    });
                });
            }

            long last = 0;
            while (steps.Count > 0)
            {
                var next = random.Next(steps.Count);
                var step = steps[next];
                steps.RemoveAt(next);
                step();
                if (!cache.TryGet(account, out var now)) continue;
                Assert.True(now >= last, $"semente {seed}: o cache voltou de {last} para {now}");
                last = now;
            }
            Assert.All(running, r => Assert.True(r.IsCompletedSuccessfully));
            Assert.True(cache.TryGet(account, out var final) || version == 1);
            if (version > 1) Assert.Equal(version, final);
        }
        Assert.True(crossed > 1_000 && rereads > crossed, $"sorteio vazio: {crossed} cruzamentos, {rereads} releituras");
    }

    /// <summary>Pela API e pela carteira, no PostgreSQL: compra (com repetição), login diário, leitura, buy-in, recompra, estorno e cash-out da mesma conta ao mesmo tempo.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SEC_R201_every_kind_of_movement_crossing_ends_with_the_balance_of_the_database(int seed)
    {
        await using var db = await pg.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var wallet = app.Services.GetRequiredService<PgWalletService>();
        var accounts = await Task.WhenAll(Enumerable.Range(0, 10).Select(async i =>
        {
            var random = new Random((seed * 100) + i);
            var user = await db.NewUserAsync(20_000);
            var http = Client(app, user);
            var table = $"r201-{i}";
            var key = Guid.NewGuid();
            var calls = new List<Func<Task>>
            {
                () => BuyAsync(http, "back_waves", key),
                () => BuyAsync(http, "back_waves", key),
                () => BuyAsync(http, "back_diamonds", Guid.NewGuid()),
                () => BuyAsync(http, "avatar_wolf", Guid.NewGuid()),
                () => http.PostAsync("/api/rewards/daily-login/claim", null),
                () => http.GetAsync("/api/wallet"),
                () => http.GetAsync("/api/wallet"),
                async () =>
                {
                    Assert.True((await wallet.BuyInAsync(new BuyInRequest(table, 0, "rookie", EscrowOwner.User(user), 300, table + ":b"))).Ok);
                    var topUp = new TopUpRequest(table, 0, 200, table + ":t");
                    Assert.True((await wallet.TopUpAsync(topUp)).Ok);
                    Assert.True((await wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)).Ok);
                    Assert.True((await wallet.CashOutAsync(new CashOutRequest(table, 0, 250, table + ":c"))).Ok);
                },
            };
            await Task.WhenAll(calls.OrderBy(_ => random.Next()).Select(call => call()));
            return user;
        }));

        foreach (var user in accounts)
        {
            var real = await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'");
            Assert.Equal(real, await db.ScalarAsync($"SELECT SUM(delta)::bigint FROM chip_ledger WHERE user_id = '{user}'"));
            Assert.InRange(real, 1, 19_999);
            var deadline = DateTime.UtcNow.AddSeconds(10); // a releitura é em segundo plano
            while (Cached(wallet, user) != real && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.Equal(real, Cached(wallet, user));
        }
    }

    /// <summary>
    /// Toda operação tira a marca <b>antes</b> de ir ao banco. Ela fica parada na trava da carteira, outro valor entra no cache e ela
    /// segue: como se cruzaram, vale o saldo relido, não o que ela devolveu. Os dois diferem porque um gatilho do teste tira 7 fichas
    /// no COMMIT (no lugar de outra movimentação logo depois). Com a marca tirada depois do banco, o cache ficaria com o velho.
    /// </summary>
    [Theory]
    [InlineData("compra")]
    [InlineData("buy-in")]
    [InlineData("recompra")]
    [InlineData("estorno da recompra")]
    [InlineData("estorno do buy-in")]
    [InlineData("devolução do órfão")]
    [InlineData("cash-out")]
    public async Task SEC_R201_an_operation_crossed_while_it_waits_for_the_database_never_applies_its_own_result(string operation)
    {
        await using var db = await pg.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var wallet = app.Services.GetRequiredService<PgWalletService>();
        var user = await db.NewUserAsync(5_000);
        var account = Guid.Parse(user);
        var buyIn = new BuyInRequest("r201", 0, "rookie", EscrowOwner.User(user), 300, "r201:b");
        var topUp = new TopUpRequest("r201", 0, 200, "r201:t");
        if (operation is not ("compra" or "buy-in")) Assert.True((await wallet.BuyInAsync(buyIn)).Ok);
        if (operation is "estorno da recompra") Assert.True((await wallet.TopUpAsync(topUp)).Ok);
        await db.ExecAsync("""
            CREATE FUNCTION r201_later() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN UPDATE wallets SET balance = balance - 7 WHERE user_id = NEW.user_id; RETURN NULL; END $$;
            CREATE CONSTRAINT TRIGGER r201_later AFTER UPDATE ON wallets DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW WHEN (pg_trigger_depth() = 0) EXECUTE FUNCTION r201_later();
            """);

        await using var holder = await db.DataSource.OpenConnectionAsync();
        await using var hold = await holder.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand($"SELECT 1 FROM wallets WHERE user_id = '{user}' FOR UPDATE", holder, hold))
            await cmd.ExecuteScalarAsync();
        var running = operation switch
        {
            "compra" => PurchaseBalanceAsync(Client(app, user)),
            "buy-in" => BalanceOf(wallet.BuyInAsync(buyIn)),
            "recompra" => BalanceOf(wallet.TopUpAsync(topUp)),
            "estorno da recompra" => BalanceOf(wallet.RevertTopUpAsync(topUp, ErrorCodes.WrongPhase)),
            "estorno do buy-in" => BalanceOf(wallet.CashOutAsync(CashOutRequest.RevertOf(buyIn))),
            "devolução do órfão" => BalanceOf(wallet.CashOutAsync(CashOutRequest.RefundOf(
                new EscrowEntry("r201", 0, "rookie", EscrowOwner.User(user), 300, 0)))),
            _ => BalanceOf(wallet.CashOutAsync(new CashOutRequest("r201", 0, 300, "r201:c"))),
        };
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (await db.ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "a operação não chegou à trava da carteira");
            await Task.Delay(10);
        }
        wallet.NotifyBalance(account, 1, wallet.BeginBalanceChange()); // entrou enquanto ela esperava
        Assert.Equal(1, Cached(wallet, user));
        await hold.RollbackAsync();

        var answered = await running;
        var real = await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{user}'");
        Assert.Equal(answered - 7, real);
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (Cached(wallet, user) == 1 && DateTime.UtcNow < deadline) await Task.Delay(5);
        Assert.Equal(real, Cached(wallet, user));
    }

    private static async Task<long> BalanceOf(ValueTask<WalletResult> operation)
    {
        var result = await operation;
        Assert.True(result.Ok, result.Code);
        return result.Balance;
    }

    private static async Task<long> PurchaseBalanceAsync(HttpClient http)
    {
        var response = await BuyAsync(http, "back_waves", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("balance").GetInt64();
    }

    /// <summary>Cache errado para mais e para menos: quem decide buy-in, recompra e compra é o banco.</summary>
    [Fact]
    public async Task SEC_R201_no_debit_depends_on_the_cached_balance()
    {
        await using var db = await pg.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var wallet = app.Services.GetRequiredService<PgWalletService>();

        var poor = await db.NewUserAsync(300);
        wallet.NotifyBalance(Guid.Parse(poor), 1_000_000);
        Assert.Equal(1_000_000, Cached(wallet, poor));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await BuyAsync(Client(app, poor), "back_waves", Guid.NewGuid())).StatusCode);
        Assert.Equal(1_000_000, Cached(wallet, poor)); // a recusa não mexe no cache: a próxima também parte dele errado
        var refused = await wallet.BuyInAsync(new BuyInRequest("r201", 0, "rookie", EscrowOwner.User(poor), 400, "r201:poor"));
        Assert.Equal((false, ErrorCodes.InsufficientBalance, 300), (refused.Ok, refused.Code, refused.Balance));
        Assert.Equal(300, await db.ScalarAsync($"SELECT balance FROM wallets WHERE user_id = '{poor}'"));

        var rich = await db.NewUserAsync(5_000);
        wallet.NotifyBalance(Guid.Parse(rich), 0);
        Assert.Equal(0, Cached(wallet, rich));
        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(Client(app, rich), "back_waves", Guid.NewGuid())).StatusCode);
        Assert.Equal(2_500, Cached(wallet, rich));
    }

    /// <summary>O único leitor do cache é o <c>RebuyOffer.walletBalance</c>. Outro leitor precisa passar por esta revisão.</summary>
    [Fact]
    public void SEC_R201_only_the_rebuy_offer_reads_the_cached_balance()
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var readers = typeof(PgWalletService).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All)))
            .Where(m => m.GetMethodBody()?.GetILAsByteArray() is { } il && ArchitectureSecurityTests.Operands(m, il)
                .Any(o => o.Name == nameof(PgWalletService.TryGetCachedBalance) || (o.DeclaringType == typeof(BalanceCache) && o.Name == nameof(BalanceCache.TryGet))))
            .Select(m => m.DeclaringType!.Name + "." + m.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["PgWalletBalanceReader.GetBalance", "PgWalletService.TryGetCachedBalance"], readers);
    }

    /// <summary>
    /// O balde do lobby é da conta: outro token, outro aparelho ou outro <c>X-Forwarded-For</c> não dão um balde novo. Pedido sem
    /// JWT não gasta o de ninguém, e o lobby esgotado não fecha loja nem recompensas.
    /// </summary>
    [Fact]
    public async Task SEC_R201_the_lobby_limit_belongs_to_the_account()
    {
        await using var db = await pg.CreateAsync();
        await using var app = new RewardsApp(db.ConnectionString, TimeProvider.System);
        var user = await db.NewUserAsync(0);
        var anonymous = app.CreateClient();
        for (var i = 0; i < 130; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/me")).StatusCode);

        var paths = new[] { "/api/me", "/api/wallet", "/api/rooms" };
        var answers = await Task.WhenAll(Enumerable.Range(0, 150).Select(async i =>
        {
            var http = Client(app, user, device: i.ToString("x64"));
            http.DefaultRequestHeaders.Add("X-Forwarded-For", $"203.0.113.{i}");
            return (await http.GetAsync(paths[i % 3])).StatusCode;
        }));
        Assert.Equal(120, answers.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(30, answers.Count(s => s == HttpStatusCode.TooManyRequests));

        var same = Client(app, user);
        Assert.Equal(HttpStatusCode.OK, (await same.GetAsync("/api/shop/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await same.GetAsync("/api/rewards/status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client(app, await db.NewUserAsync(0)).GetAsync("/api/me")).StatusCode);
    }

    private static HttpClient Client(RewardsApp app, string user, string? device = null)
    {
        var http = app.CreateClient();
        var token = app.Services.GetRequiredService<ITokenIssuer>().Issue(user, "r201", device).AccessToken;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static Task<HttpResponseMessage> BuyAsync(HttpClient http, string sku, Guid key) =>
        http.PostAsJsonAsync("/api/shop/purchase", new { sku, idempotencyKey = key });

    private static long Cached(PgWalletService wallet, string user)
    {
        Assert.True(wallet.TryGetCachedBalance(user, out var balance));
        return balance;
    }
}
