using Limiar.Persistence;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do Security do #164 (P-217) e do #165 (P-317), D-129, <c>docs/reviews/m4-164-165-security-review.md</c>. Prova a
/// decisão da P-322 e a conta da conferência à mão do 4404 "ledger não conferido" (04 A7.3). Não depende do código dos dois PRs.
/// </summary>
public sealed class Review164SecurityTests
{
    /// <summary>
    /// <b>P-322, aceita.</b> A leitura do lado do escrow depois de gravar fica <b>sempre</b> sem resposta e o escrow gravado do
    /// assento "a" está errado em <paramref name="error"/> fichas. A mesa fecha sem que essa conferência tenha acontecido:
    /// <list type="bullet">
    /// <item>escrow a mais: o cash-out paga o valor da mesa (já conferido com o ledger antes de gravar), o excesso some com a
    /// linha do escrow e o ledger da mesa volta a 0. Nada a alertar;</item>
    /// <item>escrow a menos: a carteira recusa o cash-out, a mesa é suspensa (4401, 4402) e o encerramento dá o 4404 com o valor.</item>
    /// </list>
    /// Nos dois, o que falta no ledger é igual ao que foi alertado: nenhuma ficha some sem alerta.
    /// </summary>
    [Theory]
    [InlineData(50)]
    [InlineData(-50)]
    public async Task P_322_unanswered_escrow_side_audit_never_hides_a_loss_when_the_table_closes(long error)
    {
        BlindWallet? wallet = null;
        WrongEscrow? escrow = null;
        MatchmakerHarness? harness = null;
        await using var h = harness = new MatchmakerHarness(
            wrapWallet: w => wallet = new BlindWallet(w),
            wrapEscrow: e => escrow = new WrongEscrow(e, (t, s) => Skew(harness!, t, s, error), () => wallet!.Blind()));
        var a = await h.SeatAsync("a", buyIn: 1000);
        escrow!.Seat = a.Seat;
        await h.AdvanceUntilAsync(() => escrow.Persisted >= 2);
        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(a.TableId, out _));
        await h.SettleAsync();

        Assert.True(wallet!.Unanswered >= 6, $"leituras sem resposta: {wallet.Unanswered}"); // 3 tentativas por mão
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.Contains("INV-02-LEDGER (escrow) da mão", StringComparison.Ordinal));
        Assert.Equal(0, h.Matchmaker.LedgerViolations); // o lado do escrow nunca foi conferido
        Assert.Equal(0, h.Escrow.TotalStack);

        var net = await h.Wallet.GetTableNetAsync(a.TableId);
        Assert.Equal(h.Granted - net, h.ChipsInSystem);
        var adjusts = h.Log.Entries.Where(e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal)).ToList();
        if (error > 0)
        {
            Assert.Equal(0, net);
            Assert.Equal(0, h.Matchmaker.SuspendedTables);
            Assert.Empty(adjusts);
            return;
        }
        Assert.Equal(-error, net);
        Assert.Equal((1, 1), (h.Matchmaker.CashOutRefusals, h.Matchmaker.SuspendedTables));
        Assert.StartsWith($"ALERTA INV-02 mesa {a.TableId}: {-error} fichas", Assert.Single(adjusts).Message, StringComparison.Ordinal);
    }

    /// <summary>Soma <paramref name="delta"/> ao escrow do assento, sem lançamento no ledger (bug injetado).</summary>
    private static void Skew(MatchmakerHarness h, string table, int seat, long delta)
    {
        lock (h.Escrow.Gate)
            if (h.Escrow.Find(table, seat) is { } e)
                h.Escrow.Replace(e with { Stack = e.Stack + delta });
    }

    /// <summary>Escrow que grava o fim de mão com o stack de um assento errado; depois da gravação, a leitura seguinte não responde.</summary>
    private sealed class WrongEscrow(IEscrowStore inner, Action<string, int> skew, Action afterPersist) : IEscrowStore
    {
        private int _persisted;
        public int Seat { get; set; } = -1;
        public int Persisted => Volatile.Read(ref _persisted);

        public async ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default)
        {
            var changed = await inner.PersistHandAsync(tableId, handNumber, stacks, ct);
            if (Seat >= 0 && stacks.Any(s => s.Seat == Seat))
            {
                skew(tableId, Seat);
                Interlocked.Increment(ref _persisted);
            }
            afterPersist();
            return changed;
        }

        public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) => inner.GetAsync(tableId, seat, ct);
        public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default) => inner.FindByUserAsync(userId, ct);
        public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
        public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) => inner.IsTableIdUsedAsync(tableId, ct);
    }

    /// <summary>Carteira cuja <c>AuditTableAsync</c> não responde às 3 tentativas que seguem cada gravação do escrow.</summary>
    private sealed class BlindWallet(IWalletService inner) : IWalletService
    {
        private int _blind, _unanswered;
        public int Unanswered => Volatile.Read(ref _unanswered);
        public void Blind() => Volatile.Write(ref _blind, 3);

        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default)
        {
            if (Volatile.Read(ref _blind) == 0)
                return inner.AuditTableAsync(tableId, ct);
            Interlocked.Decrement(ref _blind);
            Interlocked.Increment(ref _unanswered);
            throw new TimeoutException("carteira sem resposta (teste)");
        }

        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => inner.BuyInAsync(request, ct);
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.TopUpAsync(request, ct);
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            inner.RevertTopUpAsync(original, refusalCode, ct);
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => inner.CashOutAsync(request, ct);
    }
}

/// <summary>A conta da conferência à mão (04 A7.3), no PostgreSQL real.</summary>
[Collection("pg")]
public sealed class Review164ManualCheckTests(PgContainerFixture pg)
{
    /// <summary>A consulta da revisão (§2.3), para uma mesa. Σ(ledger da mesa) − Σ(escrow da mesa).</summary>
    private const string ManualCheck = """
        SELECT -COALESCE((SELECT SUM(delta) FROM (
                 SELECT delta FROM chip_ledger WHERE ref_id = @mesa AND reason IN ('table_buyin', 'table_cashout', 'crash_refund')
                 UNION ALL SELECT delta FROM house_ledger WHERE ref_id = @mesa) l), 0)
               - COALESCE((SELECT SUM(stack) FROM table_escrow WHERE table_id = @mesa), 0)
        """;

    /// <summary>
    /// Com a recuperação pela metade (é quando sai o 4404 "não deu para saber se ela ficou sem escrow"), o ledger sozinho mostra
    /// a diferença <b>mais o escrow que ainda vai voltar</b>: ajustar por ele pagaria em dobro. Descontado o escrow, a conta dá o
    /// mesmo valor antes e depois do boot que termina a mesa, igual ao 4404 com valor.
    /// </summary>
    [Fact]
    public async Task Manual_check_discounts_the_escrow_that_is_still_to_be_refunded()
    {
        await using var db = await pg.CreateAsync();
        for (var s = 0; s < 3; s++)
            Assert.True((await db.Wallet.BuyInAsync(
                new BuyInRequest("ta", s, "rookie", EscrowOwner.User(await db.NewUserAsync(1_000)), 400, $"k{s}"))).Ok);
        Assert.True((await db.Wallet.CashOutAsync(new CashOutRequest("ta", 0, 300, "cashout:ta:0:9"))).Ok); // 100 ficaram no pote

        Assert.Equal(900, await db.Wallet.GetTableNetAsync("ta")); // o ledger sozinho engana
        Assert.Equal(100, await CheckAsync(db));

        await db.Ledger.RecoverEscrowAsync();
        Assert.Equal(100, await db.Wallet.GetTableNetAsync("ta"));
        Assert.Equal(100, await CheckAsync(db));
    }

    private static async Task<long> CheckAsync(PgDatabase db)
    {
        await using var c = await db.DataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(ManualCheck, c);
        cmd.Parameters.AddWithValue("mesa", "ta");
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
