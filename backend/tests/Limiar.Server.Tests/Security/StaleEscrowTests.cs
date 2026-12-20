using Limiar.Contracts;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Matchmaking;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// <c>fix/escrow-atrasado</c> (P-162, SEC-R117-02; P-182; P-183, SEC-R122-05): depois de uma gravação de fim de mão que falha,
/// o escrow da mesa fica <b>atrasado</b> e é regravado (a mesa inteira, do espelho do Matchmaker) antes de qualquer cash-out
/// dela; sem banco, o cash-out espera na quarentena e nunca paga o valor da mesa contra um escrow sem aquela mão. A recusa
/// do escrow (delta negativo) suspende a mesa. Em todos: Σ carteiras + bancas + escrow = concedido.
/// O caso de dois jogadores (vencedor e perdedor) da revisão está em <c>Review117SecurityTests.SEC_R117_02_*</c>.
/// </summary>
public sealed class StaleEscrowTests(ITestOutputHelper output)
{
    /// <summary>
    /// O banco fica fora do ar do fim de uma mão até depois de os dois humanos saírem: a gravação da mão falha, e a
    /// regravação antes de cada cash-out também. Nenhum cash-out é pago enquanto o escrow está atrasado (nem o de quem perdeu,
    /// que caberia no escrow antigo); os assentos ficam na quarentena. O banco volta: a regravação roda no laço, cada um
    /// recebe o valor da mesa, ninguém cai no gatilho 3 e Σ = concedido.
    /// </summary>
    [Fact]
    public async Task Cash_outs_wait_in_quarantine_while_the_escrow_is_behind_and_pay_the_table_after_the_rewrite()
    {
        OutageEscrow? escrow = null;
        await using var h = new MatchmakerHarness(wrapEscrow: e => escrow = new OutageEscrow(e));
        var a = await h.SeatAsync("a", buyIn: 1000);
        var b = await h.SeatAsync("b", buyIn: 1000);
        var t = a.TableId;
        var (hand, stacks) = await FailOneHandAsync(h, escrow!, t, keepDown: true);
        var granted = h.Granted;
        Assert.Equal(granted, h.ChipsInSystem);

        await h.Matchmaker.LeaveAsync("a");
        await h.Matchmaker.LeaveAsync("b");
        await h.AdvanceAsync(5_000);
        // Ninguém foi pago contra o escrow atrasado: os dois (e os bots que saem com a mesa vazia) esperam na quarentena.
        Assert.Equal(MatchmakerHarness.Balance - 1000, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance - 1000, await h.Wallet.GetBalanceAsync("b"));
        Assert.True(h.Matchmaker.QuarantinedSeats >= 2);
        Assert.Equal(granted, h.ChipsInSystem);
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);

        escrow!.Down = false;
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"mão {hand}: a {stacks[a.Seat]}, b {stacks[b.Seat]}; ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");

        Assert.Equal(MatchmakerHarness.Balance - 1000 + stacks[a.Seat], await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(MatchmakerHarness.Balance - 1000 + stacks[b.Seat], await h.Wallet.GetBalanceAsync("b"));
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);
        Assert.Equal(0, h.Matchmaker.QuarantinedSeats);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Contains(h.Log.Entries, e => e.Message.Contains($"escrow atrasado da mesa {t} regravado na mão {hand}", StringComparison.Ordinal));
    }

    /// <summary>
    /// A regravação nunca alcança o escrow de outro ocupante (P-162, item 1). "a" sai no meio de uma mão com o cash-out em
    /// quarentena (criada antes da falha), a gravação do fim dessa mão falha e o banco do escrow continua fora. A carteira
    /// volta antes do escrow e paga "a" (o valor da mesa cabe no escrow antigo); o assento fica livre e "c" senta nele
    /// (buy-in com <c>hand_number</c> 0). Quando o escrow volta e a mesa fica em dia, o escrow de "c" é o dele (o buy-in, ou
    /// o que a mesa diz que ele tem), nunca o stack de "a"; e Σ = concedido.
    /// </summary>
    [Fact]
    public async Task Rewrite_never_reaches_a_new_occupant_of_the_seat()
    {
        OutageEscrow? escrow = null;
        Review117SecurityTests.ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(
            wrapWallet: w => wallet = new Review117SecurityTests.ReviewWallet(w), wrapEscrow: e => escrow = new OutageEscrow(e));
        var b = await h.SeatAsync("b", buyIn: 1000);
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand && actor.Current.State.InHand(a.Seat));
        h.HumansPlay = false;

        var paidA = false;
        wallet!.CashOut = r => !paidA && r.IdempotencyKey.StartsWith($"cashout:{t}:{a.Seat}:", StringComparison.Ordinal)
            ? throw new TimeoutException("carteira sem resposta (teste)")
            : null;
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        var (_, _, owed) = Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == "a");

        escrow!.FailNextHand();
        escrow.Down = true;
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => escrow.FailedHandDone && actor.Current.State.Phase != TablePhase.InHand);
        await h.SettleAsync();

        paidA = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0 && h.Table(t).Actor.Current.State.Seats[a.Seat] is null);
        await h.SettleAsync();
        Assert.Equal(MatchmakerHarness.Balance - 400 + owed, await h.Wallet.GetBalanceAsync("a"));
        Assert.Null(await h.Escrow.GetAsync(t, a.Seat));

        h.HumansPlay = false;
        var c = await h.SeatAsync("c", buyIn: 600);
        Assert.Equal((t, a.Seat), (c.TableId, c.Seat)); // o mesmo assento
        Assert.Equal((600L, 0L), ((await h.Escrow.GetAsync(t, c.Seat))!.Stack, (await h.Escrow.GetAsync(t, c.Seat))!.HandNumber));

        // O escrow volta e "b" sai: a regravação roda antes do cash-out de "b" e não toca o escrow de "c".
        escrow.Down = false;
        Assert.True((await h.Matchmaker.LeaveAsync("b")).Ok);
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("b").Result is null);
        await h.SettleAsync();
        Assert.Contains(h.Log.Entries, e => e.Message.Contains($"escrow atrasado da mesa {t} regravado", StringComparison.Ordinal));
        var state = h.Table(t).Actor.Current.State;
        var ec = (await h.Escrow.GetAsync(t, c.Seat))!;
        output.WriteLine($"a devia {owed}; c: mesa {state.Seats[c.Seat]?.Stack}, escrow {ec.Stack} (mão {ec.HandNumber}); fase {state.Phase}");
        if (state.Phase != TablePhase.InHand)
            Assert.Equal(state.Seats[c.Seat]!.Stack, ec.Stack);
        if (ec.HandNumber == 0)
            Assert.Equal(600, ec.Stack);

        h.HumansPlay = true;
        await h.Matchmaker.LeaveAsync("c");
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }

    /// <summary>
    /// A mão seguinte também põe o escrow em dia, e leva junto quem não está nela. "a" sai no meio de uma mão com a carteira
    /// sem resposta no cash-out (quarentena comum, criada antes da falha), e a gravação do fim dessa mão falha: o escrow de
    /// "a" fica com o stack antigo, não com o que a mesa deve. A mesa segue; a gravação da mão seguinte leva também a linha
    /// de "a" (que não joga mais) para a mão nova, com o que a mesa deve a ele, na mesma instrução das outras cadeiras.
    /// </summary>
    [Fact]
    public async Task The_next_hand_brings_the_blocked_leaver_up_to_date_with_the_rest_of_the_table()
    {
        OutageEscrow? escrow = null;
        Review117SecurityTests.ReviewWallet? wallet = null;
        await using var h = new MatchmakerHarness(
            wrapWallet: w => wallet = new Review117SecurityTests.ReviewWallet(w), wrapEscrow: e => escrow = new OutageEscrow(e));
        var b = await h.SeatAsync("b", buyIn: 1000);
        var a = await h.SeatAsync("a", buyIn: 400);
        var t = a.TableId;
        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand && actor.Current.State.InHand(a.Seat));
        h.HumansPlay = false;
        var hand = actor.Current.State.HandNumber;

        var paidA = false;
        wallet!.CashOut = r => !paidA && r.IdempotencyKey.StartsWith($"cashout:{t}:{a.Seat}:", StringComparison.Ordinal)
            ? throw new TimeoutException("carteira sem resposta (teste)")
            : null;
        Assert.True((await h.Matchmaker.LeaveAsync("a")).Ok);
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.QuarantinedSeats);
        var (_, _, owed) = Assert.Single(h.Listener.Unseated, u => u.Seat.UserId == "a");

        escrow!.FailNextHand();
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => escrow.FailedHandDone);
        Assert.Equal(hand, escrow.FailedHand);
        Assert.True((await h.Escrow.GetAsync(t, a.Seat))!.HandNumber < hand); // atrasado: ainda o stack de antes da mão

        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("b").Result is { } eb && eb.HandNumber > hand);
        await h.SettleAsync();
        var next = (await h.Escrow.FindByUserAsync("b"))!.HandNumber;
        Assert.Equal((owed, next), ((await h.Escrow.GetAsync(t, a.Seat))!.Stack, (await h.Escrow.GetAsync(t, a.Seat))!.HandNumber));
        Assert.Equal(h.Granted, h.ChipsInSystem);

        paidA = true;
        await h.AdvanceUntilAsync(() => h.Matchmaker.QuarantinedSeats == 0);
        await h.SettleAsync();
        output.WriteLine($"mão {hand}; devido a \"a\" {owed}; escrow em dia na mão {next}");
        Assert.Equal(MatchmakerHarness.Balance - 400 + owed, await h.Wallet.GetBalanceAsync("a"));
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(b.TableId, t);
    }

    /// <summary>
    /// A regravação confere o lado do ledger com o livro daquele momento (P-160) antes de gravar. Aqui um débito que a mesa
    /// nunca recebeu entra no ledger e no escrow (bug injetado, como no <c>SEC_R117_01_*</c>) enquanto o escrow está atrasado:
    /// no cash-out seguinte a regravação acusa, não grava, e a mesa é suspensa com o escrow ainda sem a mão que falhou. Cada
    /// assento recebe o escrow do último fim de mão gravado (a mão é anulada para todos, como no crash recovery), pago como
    /// devolução pelo escrow e não como gatilho 3; o débito volta junto e Σ = concedido.
    /// </summary>
    [Fact]
    public async Task Rewrite_checks_the_ledger_first_and_a_suspension_refunds_everyone_from_the_same_hand()
    {
        OutageEscrow? escrow = null;
        await using var h = new MatchmakerHarness(wrapEscrow: e => escrow = new OutageEscrow(e)) { ExpectLedgerViolations = true };
        var a = await h.SeatAsync("a", buyIn: 1000);
        var b = await h.SeatAsync("b", buyIn: 1000);
        var t = a.TableId;
        await FailOneHandAsync(h, escrow!, t, keepDown: true);
        var stale = (await h.Escrow.GetAsync(t, a.Seat))!.Stack + (await h.Escrow.GetAsync(t, b.Seat))!.Stack;

        Assert.True((await h.Wallet.TopUpAsync(new TopUpRequest(t, b.Seat, 100, "inj:atrasado"))).Ok);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        await h.Matchmaker.LeaveAsync("a");
        await h.SettleAsync();
        Assert.Equal(1, h.Matchmaker.LedgerViolations);
        Assert.Equal(1, h.Matchmaker.SuspendedTables);

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        output.WriteLine($"ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        // Os dois humanos receberam o escrow do último fim de mão gravado (+ o débito de "b"): a mão que falhou foi anulada.
        Assert.Equal(2 * MatchmakerHarness.Balance - 2000 + stale,
            await h.Wallet.GetBalanceAsync("a") + await h.Wallet.GetBalanceAsync("b"));
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 [{IntegrityLog.LedgerInv02}] mesa {t}: ", StringComparison.Ordinal)
            && e.Message.Contains("o fim da mão não foi gravado", StringComparison.Ordinal));
        Assert.Contains(h.Log.Entries, e => e.Message.Contains($"devolução pelo escrow cashout:{t}:{a.Seat}:", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Log.Entries, e => e.Message.Contains("fichas para ajuste manual", StringComparison.Ordinal));
    }

    /// <summary>
    /// P-183 (SEC-R122-05): o escrow <b>recusa</b> a gravação do fim de mão (delta negativo: bug no espelho). É erro não
    /// transitório: o Matchmaker não repete (uma tentativa só), não vai deixando cada mão seguinte recusada, e suspende a mesa
    /// pelo gatilho 2 (lado do escrow). O escrow fica no último fim de mão gravado e a devolução o paga: Σ = concedido.
    /// </summary>
    [Fact]
    public async Task P_183_escrow_refusal_is_not_retried_and_suspends_the_table()
    {
        OutageEscrow? escrow = null;
        await using var h = new MatchmakerHarness(wrapEscrow: e => escrow = new OutageEscrow(e)) { ExpectLedgerViolations = true };
        var a = await h.SeatAsync("a", buyIn: 1000);
        var b = await h.SeatAsync("b", buyIn: 1000);
        var t = a.TableId;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 });
        await h.SettleAsync();
        var last = (await h.Escrow.FindByUserAsync("a"))!.HandNumber;

        escrow!.RejectNextHand();
        await h.AdvanceUntilAsync(() => h.Matchmaker.SuspendedTables > 0);
        Assert.Equal(1, escrow.Rejections);
        Assert.Equal(1, h.Matchmaker.LedgerViolations);
        Assert.Equal(last, (await h.Escrow.FindByUserAsync("a"))!.HandNumber);
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Critical
            && e.Message.StartsWith($"ALERTA INV-02 [{IntegrityLog.LedgerInv02}] mesa {t}: ", StringComparison.Ordinal)
            && e.Message.Contains("o escrow recusou a gravação", StringComparison.Ordinal));

        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();
        Assert.Equal(1, escrow.Rejections);
        Assert.Equal(0, h.Escrow.TotalStack);
        Assert.Equal(h.Granted, h.ChipsInSystem);
        Assert.Equal(b.TableId, t);
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>
    /// Faz a gravação do próximo fim de mão falhar (as tentativas todas) e espera a mesa chegar ao fim dessa mão, antes do
    /// cleanup. <paramref name="keepDown"/>: o escrow continua fora do ar depois (toda gravação falha até <c>Down = false</c>).
    /// Devolve a mão e o stack da mesa de cada assento nela. Garante que o escrow ficou de fato atrás da mesa.
    /// </summary>
    internal static async Task<(long Hand, Dictionary<int, long> Stacks)> FailOneHandAsync(
        MatchmakerHarness h, OutageEscrow escrow, string t, bool keepDown = false, bool commit = false)
    {
        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        escrow.FailNextHand(commit);
        if (keepDown) escrow.Down = true;
        await h.AdvanceUntilAsync(() => escrow.FailedHand is { } f && escrow.FailedHandDone
                                        && actor.Current.State.Phase == TablePhase.HandComplete && actor.Current.State.HandNumber == f);
        await h.SettleAsync();
        var hand = escrow.FailedHand!.Value;
        var state = actor.Current.State;
        var stacks = Enumerable.Range(0, state.Seats.Length).Where(s => state.Seats[s] is not null)
            .ToDictionary(s => s, s => state.Seats[s]!.Stack);
        if (!commit)
            Assert.Contains(stacks, kv => h.Escrow.GetAsync(t, kv.Key).Result is { } e && e.Stack != kv.Value && e.HandNumber < hand);
        return (hand, stacks);
    }

    /// <summary>
    /// Escrow com falhas roteirizadas: a gravação de uma mão falha nas tentativas do laço (com ou sem commit, como uma
    /// resposta perdida), ou toda gravação falha enquanto <see cref="Down"/>; ou o escrow recusa a gravação de uma mão
    /// (<see cref="EscrowRejectedException"/>, P-183).
    /// </summary>
    internal sealed class OutageEscrow(IEscrowStore inner) : IEscrowStore
    {
        private bool _armed;
        private bool _reject;
        private bool _commit;
        private int _remaining;

        public bool Down { get; set; }
        public long? FailedHand { get; private set; }
        public bool FailedHandDone => FailedHand is not null && _remaining == 0;
        public int Rejections { get; private set; }

        public void FailNextHand(bool commit = false)
        {
            _commit = commit;
            _armed = true;
        }

        public void RejectNextHand() => _reject = true;

        public ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default) => inner.GetAsync(tableId, seat, ct);
        public ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default) => inner.FindByUserAsync(userId, ct);
        public ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
        public ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default) => inner.IsTableIdUsedAsync(tableId, ct);

        public async ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default)
        {
            if (_reject)
            {
                _reject = false;
                Rejections++;
                throw new EscrowRejectedException($"Escrow {tableId} recusou a mão {handNumber} (teste).");
            }
            if (_armed)
            {
                _armed = false;
                FailedHand = handNumber;
                _remaining = Matchmaker.WalletAttempts;
            }
            var failing = handNumber == FailedHand && _remaining > 0;
            if (!failing && !Down)
                return await inner.PersistHandAsync(tableId, handNumber, stacks, ct);
            if (failing) _remaining--;
            if (_commit && failing && _remaining == Matchmaker.WalletAttempts - 1)
                await inner.PersistHandAsync(tableId, handNumber, stacks, ct); // 1ª tentativa: grava e "perde a resposta"
            throw new TimeoutException("banco sem resposta no fim da mão (teste)");
        }
    }
}

/// <summary>P-162 e P-183 no PostgreSQL real (Testcontainers).</summary>
[Collection("pg")]
public sealed class StaleEscrowPgTests(PgContainerFixture pg)
{
    /// <summary>
    /// P-162 no PostgreSQL: a gravação de um fim de mão falha (com e sem commit) e os dois humanos saem no cleanup. A
    /// regravação vai antes do 1º cash-out; cada um recebe o valor da mesa, sem gatilho 3, e Σ fichas no banco = concedido.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pg_failed_hand_persist_is_rewritten_before_the_cash_outs(bool committed)
    {
        await using var db = await pg.CreateAsync();
        StaleEscrowTests.OutageEscrow? escrow = null;
        await using var h = new MatchmakerHarness(pg: db, wrapEscrow: e => escrow = new StaleEscrowTests.OutageEscrow(e));
        var ida = Guid.NewGuid().ToString();
        var idb = Guid.NewGuid().ToString();
        var a = (await h.JoinAsync(h.User(ida), 1000)).Seat!;
        var b = (await h.JoinAsync(h.User(idb), 1000)).Seat!;
        Assert.Equal(a.TableId, b.TableId);
        var t = a.TableId;
        var granted = await db.GrantedAsync();

        var actor = h.Table(t).Actor;
        await h.AdvanceUntilAsync(() => actor.Current.State.Phase == TablePhase.InHand);
        escrow!.FailNextHand(committed);
        await h.AdvanceUntilAsync(() => escrow.FailedHandDone && actor.Current.State.Phase == TablePhase.HandComplete
                                        && actor.Current.State.HandNumber == escrow.FailedHand);
        await h.SettleAsync();
        var sa = actor.Current.State.Seats[a.Seat]!.Stack;
        var sb = actor.Current.State.Seats[b.Seat]!.Stack;

        await h.Matchmaker.LeaveAsync(ida);
        await h.Matchmaker.LeaveAsync(idb);
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetTable(t, out _));
        await h.SettleAsync();

        Assert.Equal(0, h.Matchmaker.CashOutRefusals);
        Assert.Equal(0, h.Matchmaker.SuspendedTables);
        Assert.Equal(MatchmakerHarness.Balance - 1000 + sa, await h.Pg!.Wallet.GetBalanceAsync(ida));
        Assert.Equal(MatchmakerHarness.Balance - 1000 + sb, await h.Pg!.Wallet.GetBalanceAsync(idb));
        Assert.Equal(granted, await db.ChipsInSystemAsync());
    }

    /// <summary>P-183 no PostgreSQL: o <c>CHECK (stack &gt;= 0)</c> que recusa um delta vira <see cref="EscrowRejectedException"/>, sem gravar nada.</summary>
    [Fact]
    public async Task Pg_negative_delta_is_an_escrow_refusal()
    {
        await using var db = await pg.CreateAsync();
        var user = await db.NewUserAsync(10_000);
        var t = "p" + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()[..4]);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest(t, 0, "rookie", EscrowOwner.User(user), 400, "k-" + t))).Ok);

        await Assert.ThrowsAsync<EscrowRejectedException>(async () =>
            await db.Escrow.PersistHandAsync(t, 1, [new EscrowStack(0, -401, BaseHand: 0)]));
        Assert.Equal((400L, 0L), ((await db.Escrow.GetAsync(t, 0))!.Stack, (await db.Escrow.GetAsync(t, 0))!.HandNumber));
    }
}
