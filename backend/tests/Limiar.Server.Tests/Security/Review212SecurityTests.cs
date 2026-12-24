using Limiar.Server.Matchmaking;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Wallet;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do #212 (D-170): carteira e escrow que falham ao acaso, antes ou depois de gravar, e a trava de instância que cai e
/// volta. O lado do escrow da <c>INV-02-LEDGER</c>, agora conferido também com assento em quarentena ou retido (SEC-M4L2-07), não
/// pode acusar uma mesa sã, e nenhuma ficha é criada ou perdida.
/// </summary>
public sealed class Review212SecurityTests(ITestOutputHelper output)
{
    /// <summary>Sorteia a falha de cada chamada: nada, sem resposta antes de gravar, ou sem resposta depois de gravar.</summary>
    private sealed class Chaos(int seed)
    {
        private readonly Random _random = new(seed);
        public bool On { get; set; }
        public int Faults { get; private set; }

        public async ValueTask<T> RunAsync<T>(Func<ValueTask<T>> call, int percent = 75)
        {
            int dice;
            lock (_random)
            {
                dice = On ? _random.Next(100) : 99;
                if (dice < percent) Faults++;
            }
            if (dice < percent / 2) throw new TimeoutException("caos: antes de gravar");
            var r = await call();
            return dice < percent ? throw new TimeoutException("caos: depois de gravar") : r;
        }
    }

    private sealed class ChaosWallet(IWalletService inner, Chaos chaos) : IWalletService
    {
        public ValueTask<long> GetBalanceAsync(string userId, CancellationToken ct = default) => inner.GetBalanceAsync(userId, ct);
        public ValueTask<long> GetHouseBalanceAsync(string tier, CancellationToken ct = default) => inner.GetHouseBalanceAsync(tier, ct);
        public ValueTask<WalletResult> BuyInAsync(BuyInRequest request, CancellationToken ct = default) => chaos.RunAsync(() => inner.BuyInAsync(request, ct));
        public ValueTask<WalletResult> TopUpAsync(TopUpRequest request, CancellationToken ct = default) => chaos.RunAsync(() => inner.TopUpAsync(request, ct));
        public ValueTask<WalletResult?> FindTopUpAsync(TopUpRequest request, CancellationToken ct = default) => inner.FindTopUpAsync(request, ct);
        public ValueTask<WalletResult> RevertTopUpAsync(TopUpRequest original, string refusalCode, CancellationToken ct = default) =>
            chaos.RunAsync(() => inner.RevertTopUpAsync(original, refusalCode, ct));
        public ValueTask<WalletResult> CashOutAsync(CashOutRequest request, CancellationToken ct = default) => chaos.RunAsync(() => inner.CashOutAsync(request, ct));
        public ValueTask<long> GetTableNetAsync(string tableId, CancellationToken ct = default) => inner.GetTableNetAsync(tableId, ct);
        public ValueTask<TableLedgerAudit> AuditTableAsync(string tableId, CancellationToken ct = default) => chaos.RunAsync(() => inner.AuditTableAsync(tableId, ct), 20);
    }

    private sealed class ChaosEscrow(IEscrowStore inner, Chaos chaos) : IEscrowStore
    {
        public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) => inner.GetAsync(tableId, seat, ct);
        public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default) => inner.FindByUserAsync(userId, ct);
        public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
        public ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default) =>
            chaos.RunAsync(() => inner.PersistHandAsync(tableId, handNumber, stacks, ct), 40);
        public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) => inner.IsTableIdUsedAsync(tableId, ct);
    }

    /// <summary>Trava que cai e volta: a cada conferência, uma chance de estar perdida ou de já ser outra sessão.</summary>
    private sealed class FlappingLease(int seed, Chaos chaos) : IInstanceLease
    {
        private readonly Random _random = new(seed);
        private long _session = 1;
        public bool Held { get; private set; } = true;

        public ValueTask<long?> ConfirmAsync()
        {
            lock (_random)
            {
                var dice = chaos.On ? _random.Next(100) : 99;
                Held = dice >= 12;
                if (dice < 20) _session++;
                return new(Held ? _session : null);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Random_faults_never_suspend_a_sound_table_nor_change_the_chips(int block)
    {
        int faults = 0, held = 0, lost = 0, seated = 0, audits = 0;
        for (var seed = block * 100; seed < block * 100 + 3; seed++)
        {
            var random = new Random(seed);
            var chaos = new Chaos(seed);
            await using var h = new MatchmakerHarness(seed: (ulong)seed, wrapWallet: w => new ChaosWallet(w, chaos),
                wrapEscrow: e => new ChaosEscrow(e, chaos), lease: new FlappingLease(seed, chaos));
            var users = Enumerable.Range(0, 5).Select(i => h.User($"u{i}")).ToArray();
            for (var step = 0; step < 40; step++)
            {
                chaos.On = step > 6 && random.Next(2) != 0;
                var user = users[random.Next(users.Length)];
                switch (random.Next(6))
                {
                    case 0 or 1:
                        try { if ((await h.JoinAsync(user, 100 * random.Next(4, 11))).Status == JoinStatus.Seated) seated++; }
                        catch (Exception e) when (e is not Xunit.Sdk.XunitException) { } // sem resposta: o app mostra a recusa genérica
                        break;
                    case 2:
                        await h.Matchmaker.LeaveAsync(user.UserId);
                        break;
                    case 3:
                        try { await h.Matchmaker.RebuyAsync(user.UserId, 100 * random.Next(1, 5), Guid.NewGuid()); }
                        catch (Exception e) when (e is not Xunit.Sdk.XunitException) { } // sem resposta: o app mostra a recusa genérica
                        break;
                    default:
                        await h.AdvanceAsync(random.Next(1_000, 25_000));
                        break;
                }
                held = Math.Max(held, h.Matchmaker.QuarantinedSeats + h.Matchmaker.RetainedSeats);
            }
            chaos.On = false;
            await h.Matchmaker.DrainAsync();
            await h.AdvanceUntilAsync(() => h.Registry.Tables.Count == 0, maxMs: 3_600_000);
            await h.AdvanceAsync(120_000);
            faults += chaos.Faults;
            lost += h.Log.Entries.Count(e => e.Message.Contains("sem a trava de instância", StringComparison.Ordinal));
            audits += h.Log.Entries.Count(e => e.Message.StartsWith("ALERTA", StringComparison.Ordinal));
            Assert.True(h.Matchmaker.LedgerViolations == 0 && h.Matchmaker.CashOutRefusals == 0 && h.Matchmaker.SuspendedTables == 0,
                $"seed {seed}: " + string.Join("\n", h.Log.Entries.Where(e => e.Message.StartsWith("ALERTA", StringComparison.Ordinal)).Select(e => e.Message)));
            Assert.Equal((seed, h.Granted), (seed, h.ChipsInSystem));
            Assert.Equal((seed, 0), (seed, h.Matchmaker.QuarantinedSeats + h.Matchmaker.RetainedSeats));
        }
        output.WriteLine($"entradas {seated}, falhas {faults}, máx. assentos parados {held}, estornos sem a trava {lost}, alertas {audits}");
        Assert.True(faults > 10, "o caos não exercitou o caso"); // o assento parado de propósito está em HeldSeatAuditTests
    }
}
