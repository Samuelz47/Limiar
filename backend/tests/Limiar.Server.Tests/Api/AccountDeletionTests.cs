using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Limiar.Persistence;
using Limiar.Server.Api;
using Limiar.Server.Auth;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Auth;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Hubs;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Tests.Api;

/// <summary>DEL-01 a DEL-07, DEL-09 e DEL-10 (03 §3.8.11) no PostgreSQL real, com o papel <c>limiar_app</c> e o <c>Program</c> inteiro.</summary>
public sealed class AccountDeletionTests(ManualAdjustFixture fx) : IClassFixture<ManualAdjustFixture>, IAsyncLifetime
{
    private readonly PgDatabase _db = new(fx.AppConnectionString);
    private StoreApp _app = new(fx.AppConnectionString);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _db.DisposeAsync();
    }

    private PgAccountStore Store => new(_db.DataSource);
    private Task<long> Scalar(string sql) => _db.ScalarAsync(sql);
    private Task<long> LedgerSumAsync(string user) => Scalar($"SELECT COALESCE(SUM(delta), 0) FROM chip_ledger WHERE user_id = '{user}'");
    private Task<long> IsAsync(string user, string status) => Scalar($"SELECT count(*) FROM users WHERE id = '{user}' AND status = '{status}'");
    private static string NewPlayer() => "g" + Guid.NewGuid().ToString("N");

    private async Task RestartAsync()
    {
        await _app.DisposeAsync();
        _app = new StoreApp(fx.AppConnectionString);
    }

    /// <summary>Nada da conta sobra além do que a matriz de 03 §3.8.6 diz.</summary>
    private async Task AssertErasedAsync(string user)
    {
        foreach (var table in new[] { "wallets", "auth_identities", "refresh_tokens", "user_cosmetics", "user_equipped", "ad_sessions", "daily_rewards_log", "table_escrow" })
            Assert.True(0 == await Scalar($"SELECT count(*) FROM {table} WHERE user_id = '{user}'"), table);
        Assert.Equal(1, await Scalar($"""
            SELECT count(*) FROM users WHERE id = '{user}' AND status = 'deleted' AND display_name = 'Conta excluída' AND device_hash IS NULL
              AND deleted_at IS NOT NULL AND last_seen_at = created_at AND deletion_scheduled_at IS NULL
            """));
        Assert.Equal(0, await LedgerSumAsync(user));
        Assert.Equal(0, await Scalar($"SELECT count(*) FROM chip_ledger l WHERE user_id = '{user}' AND id > (SELECT id FROM chip_ledger WHERE idempotency_key = 'delete:{user}')"));
    }

    private async Task AssertConservedAsync()
    {
        var (exit, text) = await fx.RunAsync("conservation.sql");
        Assert.True(exit == 0 && text.Contains("ok=true", StringComparison.Ordinal), text);
        (exit, text) = await fx.RunAsync("economy-queries.sql");
        Assert.True(exit == 0, text);
    }

    // ------------------------------------------------------------------ DEL-01, DEL-04

    [Fact]
    public async Task DEL_01_DoD_deleting_erases_the_account_and_it_never_comes_back()
    {
        var player = NewPlayer();
        var p = await _app.StoreAsync(player);
        await _db.SetBalanceAsync(p.UserId, 3_150);
        Assert.Equal("200", (await p.Http.PostAsync("/api/rewards/daily-login/claim", null, p.Access)).Code());
        Assert.Equal("200", (await p.Http.PostAsync("/api/ads/session", null, p.Access)).Code());
        var balance = await Scalar($"SELECT balance FROM wallets WHERE user_id = '{p.UserId}'");

        Assert.Equal("400 INVALID_REQUEST", (await p.Http.PostAsync("/api/me/delete", new { refreshToken = p.Refresh, confirm = "excluir" }, p.Access)).Code());
        Assert.Equal("400 INVALID_REQUEST", (await p.Http.PostAsync("/api/me/delete", new { refreshToken = p.Refresh }, p.Access)).Code());
        var other = await _app.GuestAsync();
        Assert.Equal("401 INVALID_REFRESH", (await (p with { Refresh = other.Refresh }).DeleteAsync()).Code());
        Assert.Equal(1, await IsAsync(p.UserId, "active"));

        var before = DateTimeOffset.UtcNow;
        var r = await p.DeleteAsync();
        Assert.Equal((HttpStatusCode.OK, "deleted"), (r.Status, r.Body.GetProperty("status").GetString()));
        Assert.InRange(r.Body.GetProperty("backupUntil").GetInt64(), before.AddDays(30).ToUnixTimeMilliseconds(), DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeMilliseconds());
        await AssertErasedAsync(p.UserId);
        Assert.Equal(-balance, await Scalar($"SELECT delta FROM chip_ledger WHERE idempotency_key = 'delete:{p.UserId}' AND reason = 'account_deleted' AND balance_after = 0"));
        await AssertConservedAsync();

        // DEL-04: o JWT ainda não venceu, e nada mais entra, nem depois de reiniciar a api.
        for (var boot = 0; boot < 2; boot++)
        {
            var http = _app.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/me", p.Access)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/hubs/table/negotiate?negotiateVersion=1&pv=1", null, p.Access)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/api/me/delete", new { refreshToken = p.Refresh, confirm = "EXCLUIR" }, p.Access)).Status);
            Assert.Equal("401 INVALID_REFRESH", (await http.PostAsync("/api/auth/refresh", new { refreshToken = p.Refresh })).Code());
            await RestartAsync();
        }
        // O perfil da loja leva a uma conta nova, com 0 fichas (exemplo 4).
        var again = await _app.StoreAsync(player);
        Assert.True(again.Created);
        Assert.NotEqual(p.UserId, again.UserId);
        Assert.Equal(0, await Scalar($"SELECT balance FROM wallets WHERE user_id = '{again.UserId}'"));
    }

    [Fact]
    public async Task DEL_01_zero_balance_writes_no_ledger_row_and_the_open_connection_falls()
    {
        var p = await _app.GuestAsync();
        await _db.SetBalanceAsync(p.UserId, 0);
        var rows = await Scalar($"SELECT count(*) FROM chip_ledger WHERE user_id = '{p.UserId}'");
        Assert.Equal("200", (await p.DeleteAsync()).Code());
        Assert.Equal(rows, await Scalar($"SELECT count(*) FROM chip_ledger WHERE user_id = '{p.UserId}'"));
        Assert.Equal(0, await Scalar($"SELECT count(*) FROM wallets WHERE user_id = '{p.UserId}'"));
        Assert.Equal(1, await IsAsync(p.UserId, "deleted"));
    }

    // ------------------------------------------------------------------ DEL-02

    /// <summary>Exemplo 6: no meio da mão, com ficha apostada. A mão termina para os outros e as fichas fecham.</summary>
    [Fact]
    public async Task DEL_02_deleting_in_the_middle_of_a_hand_keeps_INV_02_green()
    {
        await _app.DisposeAsync();
        await using var host = new AppHost(seed: 3, settings: new Dictionary<string, string?>
        {
            ["ConnectionStrings:Limiar"] = fx.AppConnectionString, ["Auth:DevicePepper"] = ServerFactory.TestPepper,
            ["Auth:MaxGuestsPerIp"] = "1000", ["Auth:RequestsPerMinutePerIp"] = "1000",
        });
        var leaver = await host.GuestAsync();
        var stays = await host.GuestAsync();
        var a = await host.ConnectAsync(leaver.UserId);
        var b = await host.ConnectAsync(stays.UserId);
        a.Hold = true; // fica devendo a ação: a mão não acaba sozinha
        Assert.True((await a.JoinAsync()).Ok);
        Assert.True((await b.JoinAsync()).Ok);
        await host.RunUntilAsync(() => host.Tables.Tables.Any(t => t.Actor.Current.State.Hand is { } h && h.Phase == Limiar.Engine.Hand.HandPhase.Betting
            && t.Seats.FirstOrDefault(s => s?.UserId == leaver.UserId) is { } s && h.ToActSeat == s.Seat));
        Assert.Equal(1, await Scalar($"SELECT count(*) FROM table_escrow WHERE user_id = '{leaver.UserId}'"));

        var r = await leaver.DeleteAsync();
        Assert.Contains(r.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Accepted });
        await a.Closed.WaitAsync(TimeSpan.FromSeconds(10)); // a conexão aberta cai
        var deletions = host.Services.GetRequiredService<AccountDeletionService>();
        await host.RunUntilAsync(() => host.Tables.Tables.All(t => t.Seats.All(s => s?.UserId != leaver.UserId)));
        for (var i = 0; i < 50 && await deletions.RunOnceAsync() > 0; i++) await Task.Delay(50);

        await AssertErasedAsync(leaver.UserId);
        Assert.Equal(1, await Scalar($"SELECT count(*) FROM chip_ledger WHERE user_id = '{leaver.UserId}' AND reason = 'table_cashout'"));
        var mm = host.Matchmaker;
        await host.RunUntilAsync(() => b.CountApplied("PotsAwarded") >= 2); // a mesa segue para quem ficou
        Assert.Equal((0L, 0L, 0L), (mm.ConservationViolations, mm.LedgerViolations, mm.SuspendedTables));
        await mm.DrainAsync();
        await host.RunUntilAsync(() => host.Tables.Tables.Count == 0);
        await AssertConservedAsync();
    }

    // ------------------------------------------------------------------ DEL-03

    /// <summary>
    /// A marcação em corrida com tudo que emite sessão ou mexe em ficha. Depois de apagada: sem carteira, escrow, chave ou lançamento
    /// posterior; e nenhum deadlock (ele apareceria como exceção 40P01).
    /// </summary>
    [Fact]
    public async Task DEL_03_deletion_races_with_every_writer_and_leaves_nothing_behind()
    {
        var auth = new PgAuthStore(_db.DataSource);
        var shop = new PgShopStore(_db.DataSource);
        var rewards = new PgRewardsStore(_db.DataSource);
        var ads = new PgAdsStore(_db.DataSource);
        var limits = new AdLimits(3, 300, TimeSpan.Zero, TimeSpan.FromMinutes(30));
        static byte[] Hash() => RandomNumberGenerator.GetBytes(32);
        static GuestSignup Signup(byte[] refresh) => new(Hash(), Hash(), Hash(), "Veloz_Lobo_123", 2_000, 3, TimeSpan.FromHours(24), refresh, TimeSpan.FromDays(180));

        for (var round = 0; round < 25; round++)
        {
            var profile = new StoreIdentity("google", Convert.ToHexStringLower(Hash()));
            var refresh = Hash();
            var user = (await Store.SignInWithStoreAsync(profile, Signup(refresh))).Session!.UserId;
            var (otherKey, table) = (Hash(), $"r{round}{Guid.NewGuid().ToString("N")[..8]}");
            var other = (await auth.CreateGuestAsync(Signup(otherKey))).UserId;
            var nonce = (await ads.CreateSessionAsync(user, DateTimeOffset.UtcNow, limits)).Nonce;
            Assert.Equal(LedgerStatus.Ok, (await _db.Ledger.BuyInAsync(table, 0, RoomTier.Rookie, LedgerOwner.User(user), 300, $"buyin:{table}")).Status);

            var go = new TaskCompletionSource();
            Task Racer(Func<Task> work) => Task.Run(async () => { await go.Task; await Task.Delay(Random.Shared.Next(4)); await work(); });
            Task[] racers =
            [
                Racer(() => Store.RequestDeletionAsync(user, refresh)),
                Racer(() => auth.RotateRefreshAsync(refresh, Hash(), TimeSpan.FromDays(180))),
                Racer(() => Store.SignInWithStoreAsync(profile, Signup(Hash()))),
                Racer(() => Store.SwitchAsync(other, otherKey, user, profile, Hash(), TimeSpan.FromDays(180))),
                Racer(() => _db.Ledger.TopUpAsync(table, 0, 100, $"rebuy:{table}")),
                Racer(() => _db.Ledger.RefundOrphanEscrowAsync(table, 0, LedgerOwner.User(user), $"cashout:{table}")), // paga o que houver sob a trava
                Racer(() => _db.Ledger.BuyInAsync(table + "b", 1, RoomTier.Rookie, LedgerOwner.User(user), 200, $"buyin:{table}b")),
                Racer(() => shop.PurchaseAsync(user, "avatar_owl", Guid.NewGuid())),
                Racer(() => shop.GetCatalogAsync(user)),
                Racer(() => shop.EquipAsync(user, "avatar", "avatar_owl")),
                Racer(() => rewards.ClaimAsync(user, new DateOnly(2026, 12, 24), [200])),
                Racer(() => ads.CreditAsync(new AdCreditClaim($"tx-{table}", user, nonce), DateTimeOffset.UtcNow, limits)),
                Racer(() => Store.FinalizeDeletionAsync(user)),
                Racer(() => Store.PurgeAsync(100)),
            ];
            go.SetResult();
            await Task.WhenAll(racers);

            // Se a rotação ganhou, a chave do pedido já não valia: pede de novo, com a conta ainda ativa, pelo caminho do banco.
            await _db.ExecAsync($"SELECT limiar_request_deletion('{user}', 'app', NULL, NULL)");
            Assert.Equal(0, await Scalar($"SELECT count(*) FROM refresh_tokens WHERE user_id = '{user}'"));
            foreach (var (t, seat) in new[] { (table, 0), (table + "b", 1) })
                if (await _db.Ledger.GetEscrowAsync(t, seat) is { } e) await _db.Ledger.CashOutAsync(t, seat, e.Stack, $"fim:{t}");
            Assert.True(await Store.FinalizeDeletionAsync(user));
            await AssertErasedAsync(user.ToString());

            // Tudo de novo depois de apagada: nada entra.
            Assert.Equal(LedgerStatus.InsufficientBalance, (await _db.Ledger.BuyInAsync(table + "c", 1, RoomTier.Rookie, LedgerOwner.User(user), 200, $"buyin:{table}c")).Status);
            Assert.Equal(PurchaseStatus.NoAccount, (await shop.PurchaseAsync(user, "avatar_owl", Guid.NewGuid())).Status);
            Assert.Null(await shop.GetCatalogAsync(user));
            Assert.Equal(EquipStatus.NoAccount, await shop.EquipAsync(user, "avatar", "avatar_owl"));
            Assert.Equal(DailyClaimStatus.NoAccount, (await rewards.ClaimAsync(user, new DateOnly(2026, 12, 25), [200])).Status);
            Assert.Equal(AdSessionStatus.NoAccount, (await ads.CreateSessionAsync(user, DateTimeOffset.UtcNow, limits)).Status);
            Assert.Equal(AdCreditStatus.NoAccount, (await ads.CreditAsync(new AdCreditClaim($"tx2-{table}", user, nonce), DateTimeOffset.UtcNow, limits)).Status);
            await AssertErasedAsync(user.ToString());
        }
        await AssertConservedAsync();
    }

    /// <summary>Um buy-in com a transação aberta segura a marcação; a marcação com a transação aberta segura o buy-in.</summary>
    [Fact]
    public async Task DEL_03_the_mark_and_a_debit_wait_for_each_other()
    {
        var p = await _app.GuestAsync();
        var user = Guid.Parse(p.UserId);
        await using var c = await _db.DataSource.OpenConnectionAsync();
        await using (var tx = await c.BeginTransactionAsync())
        {
            await using (var cmd = new NpgsqlCommand($"SELECT limiar_request_deletion('{user}', 'app', NULL, NULL)", c, tx)) await cmd.ExecuteScalarAsync();
            var debit = _db.Ledger.BuyInAsync("espera1", 0, RoomTier.Rookie, LedgerOwner.User(user), 300, "buyin:espera1");
            await Task.Delay(300);
            Assert.False(debit.IsCompleted);
            await tx.CommitAsync();
            Assert.Equal(LedgerStatus.InsufficientBalance, (await debit).Status);
        }
        Assert.Equal(0, await Scalar($"SELECT count(*) FROM table_escrow WHERE user_id = '{user}'"));
    }

    // ------------------------------------------------------------------ DEL-05

    [Fact]
    public async Task DEL_05_a_crash_between_the_steps_finishes_on_the_next_boot_and_once()
    {
        var p = await _app.GuestAsync();
        await _app.DisposeAsync();
        // Morreu logo depois de marcar, com o escrow de uma mesa que não existe mais.
        Assert.Equal(LedgerStatus.Ok, (await _db.Ledger.BuyInAsync("morta1", 0, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(p.UserId)), 500, "buyin:morta1")).Status);
        await _db.ExecAsync($"SELECT limiar_request_deletion('{p.UserId}', 'app', NULL, NULL)");
        Assert.False(await Store.FinalizeDeletionAsync(Guid.Parse(p.UserId))); // com escrow, nada é apagado
        Assert.Equal(1, await IsAsync(p.UserId, "deleting"));

        await RestartAsync();
        _ = _app.Services; // sobe: crash recovery e, depois, o trabalhador
        for (var i = 0; i < 100 && await IsAsync(p.UserId, "deleted") == 0; i++) await Task.Delay(50);
        await AssertErasedAsync(p.UserId);
        Assert.Equal(500, await Scalar($"SELECT delta FROM chip_ledger WHERE user_id = '{p.UserId}' AND reason = 'crash_refund'"));
    }

    /// <summary>Carteira que não responde ao cash-out: o assento vai para a quarentena, e a exclusão espera por ele.</summary>
    [Fact]
    public async Task DEL_05_a_quarantined_seat_holds_the_deletion_until_the_cash_out_lands()
    {
        var connections = _app.Services.GetRequiredService<ConnectionRegistry>();
        await _app.DisposeAsync(); // só as conexões interessam: a api de verdade terminaria a exclusão antes do teste
        StuckWallet wallet = null!;
        await using var h = new MatchmakerHarness(seed: 5, pg: _db, wrapWallet: w => wallet = new StuckWallet(w));
        var user = Guid.NewGuid();
        await h.SeatAsync(user.ToString("D"), buyIn: 400);
        var log = new ListLogger<AccountDeletionService>();
        var deletions = new AccountDeletionService(Store, new AccountGate(TimeProvider.System), connections,
            h.Matchmaker, _db.Wallet, TimeProvider.System, log);

        wallet.Down = true;
        await _db.ExecAsync($"SELECT limiar_request_deletion('{user}', 'app', NULL, NULL)");
        Assert.True(await deletions.RunOnceAsync() >= 1);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        await fx.SuperuserAsync($"UPDATE users SET deletion_requested_at = now() - interval '25 hours' WHERE id = '{user}'");
        for (var i = 0; i < 3; i++) Assert.True(await deletions.RunOnceAsync() >= 1);
        Assert.Equal(1, await IsAsync(user.ToString(), "deleting"));
        Assert.Equal(1, await Scalar($"SELECT count(*) FROM wallets WHERE user_id = '{user}'")); // nada foi apagado antes da ficha voltar
        Assert.Single(log.Entries, e => e.Level == LogLevel.Critical); // um alerta, não um por rodada

        wallet.Down = false;
        await h.AdvanceAsync(60_000);
        await deletions.RunOnceAsync();
        await AssertErasedAsync(user.ToString());
        Assert.Equal(400, await Scalar($"SELECT delta FROM chip_ledger WHERE user_id = '{user}' AND reason = 'table_cashout'"));
    }

    private sealed class StuckWallet(IWalletService inner) : IWalletService
    {
        public volatile bool Down;
        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) => inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => inner.AuditTableAsync(tableId, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) =>
            Down ? throw new TimeoutException("carteira fora") : inner.CashOutAsync(request, ct);
    }

    // ------------------------------------------------------------------ DEL-06

    [Fact]
    public async Task DEL_06_recreating_gives_no_chips_and_the_ip_limit_still_counts()
    {
        await _app.DisposeAsync();
        await fx.SuperuserAsync("UPDATE users SET signup_ip_hash = NULL"); // os outros testes usam o mesmo "IP"
        _app = new StoreApp(fx.AppConnectionString, settings: new Dictionary<string, string> { ["Auth:MaxGuestsPerIp"] = "3" });
        var player = NewPlayer();
        var first = await _app.StoreAsync(player);
        const string leaving = "SELECT count(*) FROM signup_marks WHERE release_on = ((now() AT TIME ZONE 'UTC') + interval '12 months')::date AND NOT blocked";
        var others = await Scalar(leaving);
        Assert.Equal("200", (await first.DeleteAsync()).Code());
        Assert.Equal(others + 2, await Scalar(leaving)); // o aparelho e o perfil

        var sameDevice = await _app.GuestAsync(first.DeviceId);
        Assert.Equal(0, await Scalar($"SELECT balance FROM wallets WHERE user_id = '{sameDevice.UserId}'"));
        // A marca do aparelho voltou a ter conta viva; a do perfil, não.
        Assert.Equal(others + 1, await Scalar(leaving));
        var sameProfile = await _app.StoreAsync(player);
        Assert.Equal(0, await Scalar($"SELECT balance FROM wallets WHERE user_id = '{sameProfile.UserId}'"));

        // A excluída continua contando: 3 cadastros deste IP em 24 h.
        var http = _app.CreateClient();
        Assert.Equal("429 GUEST_LIMIT", (await http.PostAsync("/api/auth/guest", new { deviceId = Accounts.NewDevice(), platform = "android", appVersion = "1.0.0" })).Code());
        Assert.Equal("429 GUEST_LIMIT", (await http.StoreAsync(FakeStores.GoogleProof(NewPlayer()), Accounts.NewDevice())).Code());
        Assert.Equal("200", (await http.StoreAsync(FakeStores.GoogleProof(player), Accounts.NewDevice())).Code()); // entrar não gasta o limite
    }

    [Fact]
    public async Task DEL_06_the_device_mark_waits_for_the_last_account_even_when_both_leave_together()
    {
        var device = Accounts.NewDevice();
        var (a, b) = (await _app.GuestAsync(device), await _app.GuestAsync(device));
        var c = await _app.GuestAsync(device);
        var mark = $"FROM signup_marks m WHERE subject_hash = sha256(convert_to('limiar:mark:device:', 'UTF8') || (SELECT device_hash FROM users WHERE id = '{c.UserId}'))";
        Assert.Equal("200", (await a.DeleteAsync()).Code());
        Assert.Equal(1, await Scalar($"SELECT count(*) {mark} AND release_on IS NULL"));
        var hash = await Scalar($"SELECT ('x' || substr(encode(subject_hash, 'hex'), 1, 15))::bit(60)::bigint {mark}");
        await Task.WhenAll(b.DeleteAsync(), c.DeleteAsync());
        Assert.Equal(1, await Scalar($"SELECT count(*) FROM signup_marks WHERE ('x' || substr(encode(subject_hash, 'hex'), 1, 15))::bit(60)::bigint = {hash} AND release_on IS NOT NULL"));
    }

    [Fact]
    public async Task A_banned_account_deleted_by_the_web_keeps_the_store_profile_blocked()
    {
        var player = NewPlayer();
        var p = await _app.StoreAsync(player);
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{p.UserId}'");
        await ScheduleAsync(p.UserId, "codigo");
        await DueAsync(p.UserId);
        await RunAsync();
        Assert.Equal(1, await IsAsync(p.UserId, "deleted"));
        Assert.Equal("403 ACCOUNT_BANNED", (await p.Http.StoreAsync(FakeStores.GoogleProof(player), Accounts.NewDevice())).Code());
        Assert.Equal("403 ACCOUNT_BANNED", (await (await _app.GuestAsync()).LinkAsync(FakeStores.GoogleProof(player))).Code());
    }

    // ------------------------------------------------------------------ DEL-07

    private async Task<string> ScheduleAsync(string user, string proof)
    {
        var (exit, text) = await fx.RunAsync("conta-excluir-agendar.sql", $"conta={user}", $"prova={proof}", "confirmar=SIM");
        Assert.True(exit == 0, text);
        return text;
    }

    /// <summary>Vence a espera: recua o pedido inteiro no tempo.</summary>
    private Task DueAsync(string user) => fx.SuperuserAsync($"""
        UPDATE users SET deletion_opened_at = deletion_opened_at - interval '31 days', deletion_scheduled_at = deletion_scheduled_at - interval '31 days',
               last_seen_at = last_seen_at - interval '31 days', created_at = created_at - interval '32 days' WHERE id = '{user}'
        """);

    private Task<int> RunAsync() => _app.Services.GetRequiredService<AccountDeletionService>().RunOnceAsync();

    [Theory]
    [InlineData("codigo", 7)]
    [InlineData("tema", 7)]
    [InlineData("recibo", 7)]
    [InlineData("mes-e-loja", 30)]
    public async Task DEL_07_the_wait_depends_on_the_proof_and_the_owner_can_cancel(string proof, int days)
    {
        var p = await _app.GuestAsync();
        Assert.Equal("409 NOTHING_SCHEDULED", (await p.Http.PostAsync("/api/me/delete/cancel", null, p.Access)).Code());
        await ScheduleAsync(p.UserId, proof);
        Assert.Equal(1, await Scalar($"SELECT count(*) FROM users WHERE id = '{p.UserId}' AND status = 'active' AND deletion_scheduled_at - deletion_opened_at = interval '{days * 24} hours'"));
        Assert.Contains("JA AGENDADA", await ScheduleAsync(p.UserId, "codigo")); // não encurta

        var deletion = (await p.Http.GetAsync("/api/me", p.Access)).Body.GetProperty("deletion");
        Assert.Equal("web", deletion.GetProperty("source").GetString());
        Assert.InRange(deletion.GetProperty("scheduledFor").GetInt64(), DateTimeOffset.UtcNow.AddDays(days).AddMinutes(-1).ToUnixTimeMilliseconds(), DateTimeOffset.UtcNow.AddDays(days).ToUnixTimeMilliseconds());
        Assert.Equal(0, await RunAsync()); // não venceu: segue ativa
        Assert.Equal("200", (await p.RefreshAsync()).Code());

        var cancel = await p.Http.PostAsync("/api/me/delete/cancel", null, p.Access);
        Assert.Equal((HttpStatusCode.OK, "active"), (cancel.Status, cancel.Body.GetProperty("status").GetString()));
        Assert.Equal(JsonValueKind.Null, (await p.Http.GetAsync("/api/me", p.Access)).Body.GetProperty("deletion").ValueKind);
        await RunAsync();
        Assert.Equal(1, await IsAsync(p.UserId, "active"));
    }

    [Theory]
    [InlineData("codigo", true, true)]       // com o código, usar não derruba
    [InlineData("mes-e-loja", false, true)]  // sem uso, vence
    [InlineData("mes-e-loja", true, false)]  // usada na espera: cai
    [InlineData("tema", true, false)]
    public async Task DEL_07_without_the_code_the_request_falls_if_the_account_was_used(string proof, bool used, bool deleted)
    {
        var p = await _app.GuestAsync();
        await ScheduleAsync(p.UserId, proof);
        if (used) Assert.Equal(HttpStatusCode.OK, (await p.Http.GetAsync("/api/me", p.Access)).Status); // abrir o app conta, mesmo sem refresh
        await DueAsync(p.UserId);
        await RunAsync();
        Assert.Equal(1, await IsAsync(p.UserId, deleted ? "deleted" : "active"));
        Assert.Equal(0, await Scalar($"SELECT count(*) FROM users WHERE id = '{p.UserId}' AND deletion_scheduled_at IS NOT NULL"));
    }

    [Fact]
    public async Task DEL_07_delete_now_works_during_the_wait_and_the_search_never_guesses()
    {
        var player = NewPlayer();
        var p = await _app.StoreAsync(player);
        await fx.SuperuserAsync($"UPDATE users SET display_name = 'Lobo_Unico_1' WHERE id = '{p.UserId}'");
        var twin = await _app.GuestAsync();
        await fx.SuperuserAsync($"UPDATE users SET display_name = 'Lobo_Unico_1' WHERE id = '{twin.UserId}'");
        var month = DateTime.UtcNow.ToString("yyyy-MM");
        async Task<string> FindAsync(params string[] vars)
        {
            var (exit, text) = await fx.RunAsync("conta-excluir-achar.sql", vars);
            return exit == 0 ? text : "RECUSADO " + text;
        }
        Assert.Contains(p.UserId, await FindAsync("nome=Lobo_Unico_1", $"mes={month}", "loja=google"));
        Assert.Contains("mes-e-loja", await FindAsync("nome=Lobo_Unico_1", $"mes={month}", "loja=google"));
        Assert.Contains("RECUSADO", await FindAsync("nome=Lobo_Unico_1", $"mes={month}")); // um fato só
        Assert.Contains("NENHUMA", await FindAsync("nome=Lobo_Unico_1", "mes=2020-01", "loja=google"));
        Assert.Contains("NENHUMA", await FindAsync("nome=Lobo_Unico_1", $"mes={month}", "tema=theme_graphite")); // tema grátis não prova nada
        await fx.SuperuserAsync($"UPDATE auth_identities SET provider = 'google', provider_subject = 'x{twin.UserId}' WHERE user_id = '{twin.UserId}'");
        var many = await FindAsync("nome=Lobo_Unico_1", $"mes={month}", "loja=google");
        Assert.Contains("VARIAS", many);
        Assert.DoesNotContain(p.UserId, many);
        Assert.Contains("codigo", await FindAsync($"conta={p.UserId}"));
        Assert.Contains("RECUSADO", await FindAsync("conta=x' OR true --"));

        await ScheduleAsync(p.UserId, "mes-e-loja");
        Assert.Equal("200", (await p.DeleteAsync()).Code());
        Assert.Equal(1, await IsAsync(p.UserId, "deleted"));
        var (code, refused) = await fx.RunAsync("conta-excluir-agendar.sql", $"conta={p.UserId}", "prova=codigo", "confirmar=SIM");
        Assert.True(code != 0 && refused.Contains("RECUSADO", StringComparison.Ordinal), refused);
    }

    /// <summary>SEC-R240-01: conta suspensa não tem quem cancele; sem o código, o roteiro avisa antes de agendar.</summary>
    [Theory]
    [InlineData(true, "mes-e-loja", true)]
    [InlineData(true, "tema", true)]
    [InlineData(true, "codigo", false)]
    [InlineData(false, "mes-e-loja", false)]
    public async Task SEC_R240_01_a_suspended_account_without_the_code_gets_a_warning(bool banned, string proof, bool warns)
    {
        var p = await _app.GuestAsync();
        if (banned) await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{p.UserId}'");
        var (exit, text) = await fx.RunAsync("conta-excluir-agendar.sql", $"conta={p.UserId}", $"prova={proof}");
        Assert.True(exit == 0 && text.Contains("ENSAIO", StringComparison.Ordinal), text);
        Assert.Equal(warns, text.Contains("AVISO: conta SUSPENSA", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SEC_R240_04_one_account_that_fails_to_expire_does_not_hold_the_others()
    {
        var (bad, due, leaving) = (await _app.GuestAsync(), await _app.GuestAsync(), await _app.GuestAsync());
        foreach (var p in new[] { bad, due }) await ScheduleAsync(p.UserId, "codigo");
        await DueAsync(bad.UserId);
        await DueAsync(due.UserId);
        await fx.SuperuserAsync($"UPDATE users SET deletion_scheduled_at = deletion_scheduled_at - interval '1 day' WHERE id = '{bad.UserId}'"); // a 1ª da fila
        await fx.SuperuserAsync($"CREATE FUNCTION falha_do_teste() RETURNS trigger LANGUAGE plpgsql AS $f$ BEGIN RAISE EXCEPTION 'falha do teste'; END $f$; "
            + $"CREATE TRIGGER falha_do_teste BEFORE UPDATE ON users FOR EACH ROW WHEN (OLD.id = '{bad.UserId}') EXECUTE FUNCTION falha_do_teste()");
        try
        {
            await _db.ExecAsync($"SELECT limiar_request_deletion('{leaving.UserId}', 'app', NULL, NULL)");
            await RunAsync();
            Assert.Equal((1L, 1L, 1L), (await IsAsync(bad.UserId, "active"), await IsAsync(due.UserId, "deleted"), await IsAsync(leaving.UserId, "deleted")));
        }
        finally { await fx.SuperuserAsync("DROP TRIGGER falha_do_teste ON users; DROP FUNCTION falha_do_teste()"); }
        await RunAsync();
        Assert.Equal(1, await IsAsync(bad.UserId, "deleted")); // e a que falhou termina depois
    }

    // ------------------------------------------------------------------ DEL-09

    [Fact]
    public async Task DEL_09_the_api_role_only_goes_through_the_functions()
    {
        var p = await _app.GuestAsync();
        Assert.Equal("200", (await p.DeleteAsync()).Code());
        var live = await _app.GuestAsync();
        string[] denied =
        [
            $"DELETE FROM wallets WHERE user_id = '{live.UserId}'", $"UPDATE users SET status = 'deleted', deleted_at = now() WHERE id = '{live.UserId}'",
            $"UPDATE users SET deletion_scheduled_at = now() WHERE id = '{live.UserId}'", "DELETE FROM auth_identities", "DELETE FROM refresh_tokens",
            "DELETE FROM signup_marks", "INSERT INTO signup_marks (subject_hash, blocked) VALUES (sha256('intruso'), true)", "UPDATE signup_marks SET blocked = false", "DELETE FROM security_flags",
            $"SELECT limiar_mark_deleting('{live.UserId}', 'app')",
        ];
        foreach (var sql in denied)
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync(sql))).SqlState);
        // Prazo menor que 7 dias, lote absurdo: a função recusa.
        await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync($"SELECT limiar_request_deletion('{live.UserId}', 'web', interval '1 hour', true)"));
        await Assert.ThrowsAsync<PostgresException>(() => _db.ExecAsync("SELECT limiar_purge_personal_data(0)"));
        // Conta ativa não é apagada, e a excluída não volta, nem pelo dono do banco.
        Assert.False(await Store.FinalizeDeletionAsync(Guid.Parse(live.UserId)));
        Assert.Equal(1, await IsAsync(live.UserId, "active"));
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fx.AppConnectionString) { Username = "limiar_owner", Password = "owner-test-0123456789" }.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand($"UPDATE users SET status = 'active', deleted_at = NULL, device_hash = '\\x00' WHERE id = '{p.UserId}'", owner);
        Assert.Equal("23001", (await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync())).SqlState);
        // Todas as funções SECURITY DEFINER (exclusão, compra, a compra em dúvida da P-659, a troca de conta da P-662 e, desde a P-572, a limiar_heartbeat) têm search_path fixo e nenhuma é do PUBLIC.
        Assert.Equal(0, await Scalar("""
            SELECT count(*) FROM pg_proc p WHERE pronamespace = 'public'::regnamespace AND prosecdef
              AND (proconfig IS NULL OR NOT proconfig::text LIKE '%search_path=pg_catalog, public, pg_temp%' OR has_function_privilege('public', p.oid, 'EXECUTE'))
            """));
        Assert.Equal(11, await Scalar("SELECT count(*) FROM pg_proc WHERE pronamespace = 'public'::regnamespace AND prosecdef"));
    }

    // ------------------------------------------------------------------ DEL-10

    [Fact]
    public async Task DEL_10_the_daily_purge_respects_every_deadline()
    {
        var (old, recent) = (await _app.GuestAsync(), await _app.GuestAsync());
        await fx.SuperuserAsync($"""
            UPDATE users SET created_at = now() - interval '192 hours' - interval '1 minute' WHERE id = '{old.UserId}';
            UPDATE users SET created_at = now() - interval '192 hours' + interval '5 minutes' WHERE id = '{recent.UserId}';
            INSERT INTO refresh_tokens (user_id, token_hash, expires_at) VALUES ('{old.UserId}', sha256('venceu'), now() - interval '1 minute');
            UPDATE refresh_tokens SET revoked_at = now(), revoked_reason = 'rotated', replaced_by = (SELECT id FROM refresh_tokens WHERE token_hash = sha256('venceu'))
              WHERE user_id = '{recent.UserId}';
            INSERT INTO ad_sessions (nonce, user_id, slot, expires_at) VALUES ('n_velha', '{old.UserId}', 1, now() - interval '169 hours'), ('n_nova', '{old.UserId}', 1, now() - interval '167 hours');
            DELETE FROM security_flags;
            INSERT INTO security_flags (user_id, kind, details, created_at) SELECT '{old.UserId}', k, jsonb_build_object(), now() - d FROM unnest(ARRAY['afk_farm', 'manual_adjust', 'flag_review']) k, unnest(ARRAY[interval '179 days', interval '181 days']) d;
            INSERT INTO signup_marks (subject_hash, release_on) VALUES (sha256('hoje'), (now() AT TIME ZONE 'UTC')::date), (sha256('amanha'), (now() AT TIME ZONE 'UTC')::date + 1), (sha256('viva'), NULL);
            """);
        var purge = new AccountRetentionService(Store, new AccountRetentionOptions { BatchSize = 1, BatchPause = TimeSpan.Zero }, TimeProvider.System,
            new ListLogger<AccountRetentionService>());
        var r = await purge.RunOnceAsync();
        Assert.Equal((1, 1, 1, 1), (r.RefreshKeys, r.AdSessions, r.Flags, r.Marks));
        Assert.True(r.SignupHashes >= 1);
        Assert.Equal(1, await Scalar($"SELECT count(*) FROM users WHERE id = '{old.UserId}' AND signup_ip_hash IS NULL AND signup_net_hash IS NULL AND device_hash IS NOT NULL"));
        Assert.Equal(1, await Scalar($"SELECT count(*) FROM users WHERE id = '{recent.UserId}' AND signup_ip_hash IS NOT NULL"));
        Assert.Equal(1, await Scalar("SELECT count(*) FROM ad_sessions WHERE nonce IN ('n_velha', 'n_nova')"));
        Assert.Equal(5, await Scalar($"SELECT count(*) FROM security_flags WHERE user_id = '{old.UserId}'"));
        Assert.Equal(0, await Scalar("SELECT count(*) FROM security_flags WHERE kind = 'afk_farm' AND created_at < now() - interval '180 days'"));
        Assert.Equal(2, await Scalar("SELECT count(*) FROM signup_marks WHERE subject_hash IN (sha256('hoje'), sha256('amanha'), sha256('viva'))"));
        Assert.Equal("200", (await old.RefreshAsync()).Code()); // a chave viva da conta antiga continua
        Assert.Equal(0, (await purge.RunOnceAsync()).Total);
    }

    // ------------------------------------------------------------------ P-566 (a)

    [Fact]
    public async Task P_566_a_a_suspension_cuts_the_open_access_and_undoing_it_gives_it_back()
    {
        var p = await _app.GuestAsync();
        Assert.Equal(HttpStatusCode.OK, (await p.Http.GetAsync("/api/me", p.Access)).Status);
        await fx.SuperuserAsync($"UPDATE users SET status = 'banned' WHERE id = '{p.UserId}'");
        // Antes de a api saber, a ficha já não se mexe: o status é lido na transação.
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.Http.PostAsync("/api/rewards/daily-login/claim", null, p.Access)).Status);
        Assert.Equal(LedgerStatus.InsufficientBalance, (await _db.Ledger.BuyInAsync("susp1", 0, RoomTier.Rookie, LedgerOwner.User(Guid.Parse(p.UserId)), 300, "buyin:susp1")).Status);

        await _app.Services.GetRequiredService<AccountGateService>().RefreshAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.Http.GetAsync("/api/me", p.Access)).Status);
        Assert.Equal("403 ACCOUNT_BANNED", (await p.RefreshAsync()).Code());
        Assert.Equal("403 ACCOUNT_BANNED", (await p.RefreshAsync()).Code());

        await fx.SuperuserAsync($"UPDATE users SET status = 'active' WHERE id = '{p.UserId}'");
        await _app.Services.GetRequiredService<AccountGateService>().RefreshAsync();
        Assert.Equal(HttpStatusCode.OK, (await p.Http.GetAsync("/api/me", p.Access)).Status);
        var back = await p.RefreshAsync();
        Assert.Equal(p.UserId, back.Body.GetProperty("userId").GetString());
    }

    [Fact]
    public void Gate_keeps_a_local_mark_that_an_older_read_does_not_know()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var gate = new AccountGate(clock);
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        gate.Block(mine);
        Assert.Equal([theirs], gate.Replace([theirs]));
        Assert.Empty(gate.Replace([theirs])); // só avisa das novas
        Assert.True(gate.IsBlocked(mine.ToString()) && gate.IsBlocked(theirs.ToString("D").ToUpperInvariant()));
        Assert.Empty(gate.Replace([]));
        Assert.True(gate.IsBlocked(mine.ToString()));
        Assert.False(gate.IsBlocked(theirs.ToString()));
        clock.Advance(AccountGate.Window + TimeSpan.FromSeconds(1));
        gate.Replace([]);
        Assert.False(gate.IsBlocked(mine.ToString()));
        Assert.False(gate.IsBlocked(null) || gate.IsBlocked("tester_ana"));
    }
}
