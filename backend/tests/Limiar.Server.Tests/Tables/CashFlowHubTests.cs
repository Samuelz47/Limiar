using System.Text.Json;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Config;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Wallet;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using ContractBetAction = Limiar.Contracts.BetAction;
using ContractHitDecision = Limiar.Contracts.HitDecision;
using EngineRemovalReason = Limiar.Engine.Table.RemovalReason;
using SeatStatus = Limiar.Engine.Table.SeatStatus;

namespace Limiar.Server.Tests.Tables;

/// <summary>
/// M2-T8: sair, recompra e remoção (AFK, <c>broke</c>) com cash-out para a carteira em memória, ponta a ponta pelo hub:
/// <c>Program</c> real (<see cref="AppHost"/>), clientes SignalR reais (<see cref="GameClient"/>), relógio virtual. Cada
/// teste termina conferindo a INV-02 (04 §B) com a carteira em memória: livro de cada mesa, ledger por mesa e o total
/// do sistema (<see cref="CashChecks.AssertConservedAsync"/>).
/// </summary>
public sealed class CashFlowHubTests
{
    private const long BuyIn = 600;
    private const long Ante = 10;

    // ------------------------------------------------------------ AFK-03

    /// <summary>
    /// AFK-03: 2 timeouts seguidos atravessando mãos. Mão 1: escolhe a carta e passa por vontade própria (0 strike) e
    /// deixa vencer o prazo diante de uma aposta (fold automático, strike 1). Mão 2: deixa vencer a janela de escolha
    /// (carta aleatória, strike 2) → removido: fold na mão, fichas já postas ficam no pote, stack restante volta para a
    /// carteira uma única vez, <c>PlayerRemoved{afk}</c> para o grupo e para ele; o assento só fica livre no cleanup.
    /// </summary>
    [Fact]
    public async Task AFK_03_two_timeouts_across_hands_remove_fold_and_cash_out_the_stack_once()
    {
        await using var host = new AppHost(seed: 71);
        var (afk, others) = await SeatAfkTableAsync(host);
        var seat = afk.Seat!.Value;
        var wallet = Wallet(host);

        await DriveAsync(host, () => Removed(host, seat) is not null, s => ActUntilFirstStrikeAsync(afk, s, seat));

        var removed = Removed(host, seat)!;
        var removedAt = host.Sink.Updates.Single(u => u.Events.Contains(removed));
        Assert.Equal(EngineRemovalReason.Afk, removed.Reason);
        Assert.Equal(2, removedAt.State.HandNumber);
        Assert.Equal(TablePhase.InHand, removedAt.State.Phase);
        // Fold na mão 2 com as fichas já postas (ante) no pote; o resto é o cash-out.
        var inHand = removedAt.State.Hand!.Players[seat];
        Assert.True(inHand.Folded);
        Assert.Equal(Ante, inHand.HandContrib);
        Assert.Equal(BuyIn - 2 * Ante, removed.CashOut); // ante da mão 1 (passou e desistiu no prazo) + ante da mão 2
        Assert.Equal(SeatStatus.Leaving, removedAt.State.Seats[seat]!.Status);

        // Strikes: 1 na mão 1, 2 na mão 2 (o contador atravessou a mão).
        var strikes = host.Sink.Updates
            .SelectMany(u => u.Events.OfType<AfkStrikeChanged>().Where(e => e.Seat == seat).Select(e => (u.State.HandNumber, e.Strikes)))
            .ToList();
        Assert.Equal(new[] { (1L, 1), (2L, 2) }, strikes);

        // Carteira: buy-in − cash-out, um lançamento de cada.
        await host.SettleAsync();
        Assert.Equal(Signup(host) - BuyIn + removed.CashOut, await wallet.GetBalanceAsync(afk.UserId));
        AssertUserLedger(wallet, afk.UserId, -BuyIn, removed.CashOut);

        // Fio: o removido recebe o próprio PlayerRemoved (último frame); cada um dos outros, exatamente um.
        AssertLastFrameIsRemoval(afk, seat, "afk");
        Assert.All(others, c => Assert.Single(Removals(c, seat)));

        // Depois de removido: não está mais sentado; sair de novo não mexe na carteira; reconectar não traz snapshot.
        var again = await afk.LeaveAsync();
        Assert.False(again.Ok);
        Assert.Equal(ErrorCodes.NotSeated, again.Error!.Code);
        var reconnected = await host.ConnectAsync(afk.UserId, autoPlay: false);
        await host.SettleAsync();
        Assert.Empty(reconnected.Received);
        AssertUserLedger(wallet, afk.UserId, -BuyIn, removed.CashOut);

        // Assento livre só no cleanup da mão 2 (SeatChanged empty para os outros, depois do HandEnded).
        await host.RunUntilAsync(() => SeatFreedAt(host, seat) is not null);
        var freedVersion = SeatFreedAt(host, seat)!.Value;
        var handEnded = host.Sink.Updates.Where(u => u.Events.OfType<HandEnded>().Any() && u.State.HandNumber == 2).Single();
        Assert.True(freedVersion > handEnded.LastVersion);
        await host.SettleAsync();
        Assert.All(others, c => Assert.Contains(c.Received, e => IsEmptySeat(e, seat)));
        await CashChecks.AssertConservedAsync(host, [afk.UserId, .. others.Select(o => o.UserId)]);
    }

    /// <summary>
    /// Corrida entre o 2º timeout e o <c>LeaveTable</c> do próprio jogador (mesmo instante): a fila da mesa serializa os
    /// dois. Exatamente um <c>PlayerRemoved</c> (afk ou left, conforme quem chegou antes), um cash-out no ledger, e o
    /// ack do <c>LeaveTable</c> só é ok se ele venceu a corrida.
    /// </summary>
    [Theory]
    [InlineData(71UL)]
    [InlineData(72UL)]
    [InlineData(73UL)]
    [InlineData(74UL)]
    public async Task AFK_timeout_racing_the_players_own_leave_removes_and_cashes_out_exactly_once(ulong seed)
    {
        await using var host = new AppHost(seed: seed);
        var (afk, others) = await SeatAfkTableAsync(host);
        var seat = afk.Seat!.Value;
        var wallet = Wallet(host);

        // Até a janela de escolha da mão 2, com 1 strike e só ele faltando escolher.
        await DriveAsync(host,
            () => host.Table.Actor.Current.State is { HandNumber: 2, Hand: { Phase: HandPhase.ChoosingReveal } h }
                   && h.Players.Values.Count(p => p.ChosenSlot is null) == 1,
            s => ActUntilFirstStrikeAsync(afk, s, seat));
        Assert.Equal(1, host.Table.Actor.Current.State.Seats[seat]!.AfkStrikes);
        Assert.Null(Removed(host, seat));

        var deadline = host.Table.Actor.Current.State.Hand!.TurnDeadlineMs;
        var leave = Task.Run(() => afk.LeaveAsync());
        host.Clock.AdvanceTo(deadline);
        var ack = await leave;
        await host.SettleAsync();

        var removals = host.Sink.Updates.SelectMany(u => u.Events.OfType<PlayerRemoved>()).Where(p => p.Seat == seat).ToList();
        var removed = Assert.Single(removals);
        Assert.Equal(removed.Reason == EngineRemovalReason.Left, ack.Ok);
        if (!ack.Ok) Assert.Equal(ErrorCodes.NotSeated, ack.Error!.Code);
        Assert.Equal(BuyIn - 2 * Ante, removed.CashOut);
        AssertUserLedger(wallet, afk.UserId, -BuyIn, removed.CashOut);
        AssertLastFrameIsRemoval(afk, seat, removed.Reason == EngineRemovalReason.Left ? "left" : "afk");
        Assert.All(others, c => Assert.Single(Removals(c, seat)));
        await CashChecks.AssertConservedAsync(host, [afk.UserId, .. others.Select(o => o.UserId)]);
    }

    // ------------------------------------------------------------ CASH-01

    /// <summary>
    /// CASH-01: sair no meio da mão. Fold imediato; as fichas já colocadas (ante + call) ficam no pote como
    /// dinheiro morto e vão para quem ganha; o stack restante cai na carteira na hora (antes do fim da mão); o assento
    /// aparece como desistente até o cleanup e só então fica livre.
    /// </summary>
    [Fact]
    public async Task CASH_01_leaving_mid_hand_folds_cashes_out_now_and_frees_the_seat_at_cleanup()
    {
        await using var host = new AppHost(seed: 81);
        var (leaver, others) = await SeatAfkTableAsync(host);
        var seat = leaver.Seat!.Value;
        var wallet = Wallet(host);
        var tableId = leaver.TableId!;
        bool called = false, left = false;
        CommandAck? leaveAck = null;

        await DriveAsync(host, () => left, async s =>
        {
            if (s.Phase != TablePhase.InHand || s.Hand is not { } hand || !hand.Players.TryGetValue(seat, out var me)) return false;
            if (called)
            {
                leaveAck = await leaver.LeaveAsync();
                left = true;
                return true;
            }
            if (hand.Phase == HandPhase.ChoosingReveal && me.ChosenSlot is null)
                return await OkAsync(leaver, "ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand.HandId, 0));
            if (hand.Phase != HandPhase.Betting || hand.ToActSeat != seat) return false;
            var legal = BettingRules.Legal(hand, seat)!;
            called = !legal.CanCheck;
            if (called)
                foreach (var o in others) o.Hold = true; // a mão para na próxima vez de um deles: a saída é no meio dela
            return await OkAsync(leaver, "PlaceBet", new PlaceBetCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId,
                legal.CanCheck ? ContractBetAction.Check : ContractBetAction.Call, null));
        });
        await host.SettleAsync();

        Assert.True(leaveAck!.Ok, leaveAck.Error?.Code);
        var removed = Removed(host, seat)!;
        Assert.Equal(EngineRemovalReason.Left, removed.Reason);
        var state = host.Table.Actor.Current.State;
        Assert.Equal(TablePhase.InHand, state.Phase); // a mão continua sem ele
        var dead = state.Hand!.Players[seat];
        Assert.True(dead.Folded);
        Assert.Equal(0, dead.Stack);
        Assert.True(dead.HandContrib > Ante, "o roteiro devia ter pago uma aposta além do ante");
        Assert.Equal(BuyIn - dead.HandContrib, removed.CashOut);
        Assert.Equal(SeatStatus.Leaving, state.Seats[seat]!.Status);
        // Cash-out na hora, com a mão ainda em curso.
        Assert.Equal(Signup(host) - BuyIn + removed.CashOut, await wallet.GetBalanceAsync(leaver.UserId));
        AssertUserLedger(wallet, leaver.UserId, -BuyIn, removed.CashOut);
        AssertLastFrameIsRemoval(leaver, seat, "left");

        // Para os outros, o assento segue na mesa como desistente até o cleanup (snapshot do Resync).
        var observer = others[0];
        var resync = await observer.ResyncAsync();
        Assert.True(resync.Ok);
        var seatView = resync.Payload.GetProperty("payload").GetProperty("seats")[seat];
        Assert.Equal("folded", seatView.GetProperty("status").GetString());

        // Fim da mão: o dinheiro morto foi para os vencedores; o assento fica livre no cleanup.
        foreach (var o in others) o.StartPlaying();
        await host.RunUntilAsync(() => SeatFreedAt(host, seat) is not null);
        var awarded = host.Sink.Updates.SelectMany(u => u.Events.OfType<PotsAwarded>()).First();
        Assert.All(awarded.Stacks.Where(s => s.Seat == seat), s => Assert.Equal(0, s.Amount));
        Assert.Equal(3 * BuyIn + dead.HandContrib, awarded.Stacks.Sum(s => s.Amount));
        var handEnded = host.Sink.Updates.First(u => u.Events.OfType<HandEnded>().Any());
        Assert.True(SeatFreedAt(host, seat) > handEnded.LastVersion);
        await host.SettleAsync();
        Assert.All(others, c => Assert.Contains(c.Received, e => IsEmptySeat(e, seat)));
        Assert.Equal(EventTypes.PlayerRemoved, GameClient.Type(leaver.Received[^1])); // nada da mão depois de sair
        AssertUserLedger(wallet, leaver.UserId, -BuyIn, removed.CashOut);
        await CashChecks.AssertConservedAsync(host, [leaver.UserId, .. others.Select(o => o.UserId)]);
    }

    /// <summary>
    /// Sair entre mãos (01 §8): o stack volta na hora e o assento fica livre já. Sair duas vezes ao mesmo tempo, com o
    /// mesmo <c>commandId</c> e com outro, e repetir depois de reconectar: um único <c>PlayerRemoved</c> e um único
    /// cash-out; o mesmo <c>commandId</c> recebe sempre o mesmo ack (HUB-02).
    /// </summary>
    [Fact]
    public async Task Leaving_between_hands_twice_concurrently_and_after_reconnecting_cashes_out_exactly_once()
    {
        await using var host = new AppHost(seed: 82);
        var users = new List<GameClient>();
        foreach (var u in new[] { "a", "b", "c" })
        {
            var c = await host.ConnectAsync(u);
            Assert.True((await c.JoinAsync()).Ok);
            users.Add(c);
        }
        await host.SettleAsync();
        Assert.Equal(TablePhase.WaitingForPlayers, host.Table.Actor.Current.State.Phase); // 3 humanos, antes dos bots
        var leaver = users[0];
        var seat = leaver.Seat!.Value;
        var tableId = leaver.TableId!;
        var wallet = Wallet(host);

        var same = Guid.NewGuid();
        Task<CommandAck> Leave(Guid id) => leaver.Connection.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(id, tableId));
        var acks = await Task.WhenAll(Leave(same), Leave(same), Leave(Guid.NewGuid()), Leave(same));
        await host.SettleAsync();

        // O mesmo commandId: mesmo ack (sucesso ou não). Exatamente um dos dois comandos saiu.
        Assert.Equal(acks[0], acks[1]);
        Assert.Equal(acks[0], acks[3]);
        Assert.Equal(1, new[] { acks[0], acks[2] }.Count(a => a.Ok));
        Assert.All(acks.Where(a => !a.Ok), a => Assert.Equal(ErrorCodes.NotSeated, a.Error!.Code));

        var removed = Removed(host, seat)!;
        Assert.Equal(EngineRemovalReason.Left, removed.Reason);
        Assert.Equal(BuyIn, removed.CashOut);
        Assert.Null(host.Table.Actor.Current.State.Seats[seat]); // entre mãos: livre na hora
        Assert.Equal(Signup(host), await wallet.GetBalanceAsync(leaver.UserId));
        AssertUserLedger(wallet, leaver.UserId, -BuyIn, BuyIn);

        // Reconectar e repetir o mesmo commandId (janela de 60 s): o ack gravado, sem tocar a carteira.
        var reconnected = await host.ConnectAsync(leaver.UserId, autoPlay: false);
        var replay = await reconnected.Connection.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(same, tableId));
        Assert.Equal(acks[0], replay);
        await host.SettleAsync();
        Assert.Empty(reconnected.Received); // não está sentado: sem snapshot
        AssertUserLedger(wallet, leaver.UserId, -BuyIn, BuyIn);
        Assert.Single(host.Sink.Updates.SelectMany(u => u.Events.OfType<PlayerRemoved>()));
        await CashChecks.AssertConservedAsync(host, users.Select(u => u.UserId).ToList());
    }

    // ------------------------------------------------------------ CASH-02 e recompra

    /// <summary>
    /// CASH-02 e recompra pelo hub (01 §8, 03 §3.3): acima do máximo → <c>INVALID_AMOUNT</c> sem nenhum lançamento no
    /// ledger; recompra válida entre mãos debita uma vez só, mesmo repetida com o mesmo <c>commandId</c> em paralelo e
    /// depois de reconectar; no meio da mão, para quem está nela → <c>WRONG_PHASE</c>, também sem lançamento.
    /// </summary>
    [Fact]
    public async Task CASH_02_rebuy_above_the_max_is_INVALID_AMOUNT_and_a_repeated_rebuy_debits_once()
    {
        await using var host = new AppHost(seed: 91);
        var users = new List<GameClient>();
        foreach (var u in new[] { "a", "b", "c" })
        {
            var c = await host.ConnectAsync(u);
            Assert.True((await c.JoinAsync()).Ok);
            users.Add(c);
        }
        await host.SettleAsync();
        var buyer = users[0];
        var seat = buyer.Seat!.Value;
        var tableId = buyer.TableId!;
        var wallet = Wallet(host);
        var escrow = host.Services.GetRequiredService<IEscrowStore>();
        Task<CommandAck> Rebuy(GameClient c, Guid id, long amount) =>
            c.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(id, tableId, amount));

        // Acima do máximo (600 + 401 > 1000) e zero: recusados sem tocar carteira, escrow ou ledger.
        var ledgerBefore = wallet.Ledger.Count;
        foreach (var amount in new long[] { 401, 5_000, 0 })
        {
            var refused = await Rebuy(buyer, Guid.NewGuid(), amount);
            Assert.False(refused.Ok);
            Assert.Equal(ErrorCodes.InvalidAmount, refused.Error!.Code);
        }
        Assert.Equal(ledgerBefore, wallet.Ledger.Count);
        Assert.Equal(Signup(host) - BuyIn, await wallet.GetBalanceAsync(buyer.UserId));
        Assert.Equal(BuyIn, (await escrow.FindByUserAsync(buyer.UserId))!.Stack);

        // Recompra válida até o máximo, repetida com o mesmo commandId (em paralelo e depois de reconectar).
        var id = Guid.NewGuid();
        var acks = await Task.WhenAll(Rebuy(buyer, id, 400), Rebuy(buyer, id, 400), Rebuy(buyer, id, 400));
        Assert.All(acks, a => Assert.True(a.Ok, a.Error?.Code));
        Assert.All(acks, a => Assert.Equal(acks[0], a));
        var reconnected = await host.ConnectAsync(buyer.UserId, autoPlay: false);
        await host.SettleAsync();
        Assert.Equal(acks[0], await Rebuy(reconnected, id, 400));
        await host.SettleAsync();

        Assert.Equal(1_000, host.Table.Actor.Current.State.Seats[seat]!.Stack);
        Assert.Equal(1_000, (await escrow.FindByUserAsync(buyer.UserId))!.Stack);
        Assert.Equal(Signup(host) - 1_000, await wallet.GetBalanceAsync(buyer.UserId));
        AssertUserLedger(wallet, buyer.UserId, -BuyIn, -400);
        Assert.Single(host.Sink.Updates.SelectMany(u => u.Events.OfType<PlayerRebought>()));

        // Já no máximo: mais 1 passa do teto.
        var over = await Rebuy(reconnected, Guid.NewGuid(), 1);
        Assert.Equal(ErrorCodes.InvalidAmount, over.Error!.Code);

        // Mão em curso (os bots completam a mesa depois de 10 s): quem está na mão não recompra.
        await host.RunUntilAsync(() => host.Table.Actor.Current.State.Phase == TablePhase.InHand);
        var other = users[1];
        Assert.True(host.Table.Actor.Current.State.InHand(other.Seat!.Value));
        ledgerBefore = wallet.Ledger.Count;
        var midHand = await Rebuy(other, Guid.NewGuid(), 100);
        Assert.Equal(ErrorCodes.WrongPhase, midHand.Error!.Code);
        Assert.Equal(ledgerBefore, wallet.Ledger.Count);
        await CashChecks.AssertConservedAsync(host, users.Select(u => u.UserId).ToList());
    }

    // ------------------------------------------------------------ CASH-03

    /// <summary>
    /// CASH-03: entrar no meio da mão. O snapshot mostra o assento <c>waiting</c>, o novo jogador não recebe cartas da
    /// mão em curso e passa a <c>active</c> no cleanup, recebendo cartas na mão seguinte.
    /// </summary>
    [Fact]
    public async Task CASH_03_joining_mid_hand_waits_until_the_next_hand()
    {
        await using var host = new AppHost(seed: 101);
        var players = new List<GameClient>();
        foreach (var u in new[] { "a", "b", "c", "d" })
        {
            var c = await host.ConnectAsync(u);
            c.Hold = true; // a mesa para na 1ª vez de aposta
            Assert.True((await c.JoinAsync()).Ok);
            players.Add(c);
        }
        await host.RunUntilAsync(() => host.Table.Actor.Current.State.Hand?.Phase == HandPhase.Betting);
        var hand1 = host.Table.Actor.Current.State.Hand!;

        var late = await host.ConnectAsync("late");
        Assert.True((await late.JoinAsync()).Ok);
        await host.SettleAsync();
        var seat = late.Seat!.Value;
        Assert.False(hand1.Players.ContainsKey(seat));
        Assert.Equal(SeatStatus.Waiting, host.Table.Actor.Current.State.Seats[seat]!.Status);

        var snapshot = Assert.Single(late.Received, e => GameClient.Type(e) == EventTypes.TableSnapshot);
        Assert.Equal(hand1.HandId, snapshot.GetProperty("handId").GetGuid());
        Assert.Equal("waiting", snapshot.GetProperty("payload").GetProperty("seats")[seat].GetProperty("status").GetString());
        var lateSeat = snapshot.GetProperty("payload").GetProperty("seats")[seat];
        Assert.True(!lateSeat.TryGetProperty("cards", out var lateCards) || lateCards.GetArrayLength() == 0);

        foreach (var c in players) c.StartPlaying();
        // Os clientes automáticos jogam a mão 2 inteira numa parada só: o estado da mão 2 vem dos lotes gravados.
        await host.RunUntilAsync(() => late.CountApplied(EventTypes.CardsDealt) >= 1);
        var hand2 = host.Sink.Updates.First(u => u.State.HandNumber == 2 && u.State.Hand is not null).State.Hand!;
        Assert.True(hand2.Players.ContainsKey(seat));

        // Nenhuma carta da mão 1; virou active no cleanup (depois do HandEnded da mão 1); cartas próprias na mão 2.
        Assert.DoesNotContain(late.Received, e => GameClient.Type(e) == EventTypes.CardsDealt && HandIdOf(e) == hand1.HandId);
        var ended1 = late.Received.First(e => GameClient.Type(e) == EventTypes.HandEnded);
        var activated = late.Received.First(e => GameClient.Type(e) == EventTypes.SeatChanged
            && e.GetProperty("payload").GetProperty("seat").GetProperty("seat").GetInt32() == seat
            && e.GetProperty("payload").GetProperty("seat").GetProperty("status").GetString() == "active");
        Assert.True(GameClient.Version(activated) > GameClient.Version(ended1));
        var dealt2 = late.Received.Single(e => GameClient.Type(e) == EventTypes.CardsDealt && HandIdOf(e) == hand2.HandId);
        Assert.Equal(3, dealt2.GetProperty("payload").GetProperty("yourCards").GetArrayLength());
        await CashChecks.AssertConservedAsync(host, [.. players.Select(p => p.UserId), late.UserId]);
    }

    // ------------------------------------------------------------ CASH-04

    /// <summary>
    /// CASH-04: stack 0 ao fim da mão → "sentado fora" com <c>RebuyOffer</c> de 10 s só para o dono (com o saldo da
    /// carteira); os outros veem <c>SeatChanged</c>. Quem recompra (acima do mínimo) volta a <c>active</c> com um único
    /// débito; quem não recompra é removido (<c>broke</c>) no fim da janela, com cash-out 0 (escrow apagado, sem
    /// lançamento) e não consegue mais recomprar.
    /// </summary>
    [Fact]
    public async Task CASH_04_broke_player_gets_a_ten_second_offer_and_is_removed_without_a_rebuy()
    {
        const long minBuyIn = 200;
        await using var host = new AppHost(seed: 111);
        var players = new List<GameClient>();
        foreach (var u in new[] { "a", "b", "c", "d" })
        {
            var c = await host.ConnectAsync(u, autoPlay: false);
            Assert.True((await c.JoinAsync(buyIn: minBuyIn)).Ok);
            players.Add(c);
        }
        await host.SettleAsync();
        var wallet = Wallet(host);
        var tableId = players[0].TableId!;
        GameClient At(int s) => players.Single(p => p.Seat == s);

        // Todo mundo all-in na rodada 1 (BET-07: compras ainda acontecem; todos param).
        await DriveAsync(host, () => host.Sink.Updates.Any(u => u.Events.OfType<RebuyOffered>().Any()), async s =>
        {
            if (s.Phase != TablePhase.InHand || s.Hand is not { } hand) return false;
            switch (hand.Phase)
            {
                case HandPhase.ChoosingReveal:
                    var pending = hand.ActionOrder.FirstOrDefault(x => hand.Players[x].ChosenSlot is null, -1);
                    return pending >= 0 && await OkAsync(At(pending), "ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand.HandId, 0));
                case HandPhase.Betting:
                    var me = hand.ToActSeat!.Value;
                    var legal = BettingRules.Legal(hand, me)!;
                    var action = legal.CanCheck ? ContractBetAction.AllIn : ContractBetAction.Call;
                    return await OkAsync(At(me), "PlaceBet", new PlaceBetCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId, action, null));
                case HandPhase.HitOrStay:
                    var stayer = hand.ToActSeat!.Value;
                    return await OkAsync(At(stayer), "HitOrStay", new HitOrStayCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId, ContractHitDecision.Stay));
                default:
                    return false;
            }
        });

        var offers = host.Sink.Updates.SelectMany(u => u.Events.OfType<RebuyOffered>()).ToList();
        Assert.True(offers.Count >= 2, $"a seed devia quebrar pelo menos 2 jogadores ({offers.Count})");
        var (rebuyer, broke) = (At(offers[0].Seat), At(offers[1].Seat));
        var state = host.Table.Actor.Current.State;
        Assert.Equal(TablePhase.WaitingForPlayers, state.Phase);
        Assert.All(offers, o => Assert.Equal(SeatStatus.SittingOut, state.Seats[o.Seat]!.Status));

        // A oferta só vai ao dono, com o saldo da carteira; os outros recebem SeatChanged sittingOut na mesma versão.
        var offer = Assert.Single(rebuyer.Received, e => GameClient.Type(e) == EventTypes.RebuyOffer);
        var payload = offer.GetProperty("payload");
        Assert.Equal(offers[0].DeadlineMs, payload.GetProperty("deadline").GetInt64());
        Assert.Equal(host.Clock.NowMs + TableRules.RebuyWindowMs, offers[0].DeadlineMs);
        Assert.Equal(minBuyIn, payload.GetProperty("min").GetInt64());
        Assert.Equal(1_000, payload.GetProperty("max").GetInt64());
        Assert.Equal(Signup(host) - minBuyIn, payload.GetProperty("walletBalance").GetInt64());
        foreach (var other in players.Where(p => p != rebuyer))
        {
            Assert.DoesNotContain(other.Received, e => GameClient.Type(e) == EventTypes.RebuyOffer
                && e.GetProperty("stateVersion").GetInt64() == GameClient.Version(offer));
            Assert.Contains(other.Received, e => GameClient.Type(e) == EventTypes.SeatChanged
                && GameClient.Version(e) == GameClient.Version(offer)
                && e.GetProperty("payload").GetProperty("seat").GetProperty("status").GetString() == "sittingOut");
        }

        // Recompra abaixo do mínimo (stack 0 + 100 < 200) é recusada sem lançamento; 300 volta a jogar.
        var ledgerBefore = wallet.Ledger.Count;
        var low = await rebuyer.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(Guid.NewGuid(), tableId, 100));
        Assert.Equal(ErrorCodes.InvalidAmount, low.Error!.Code);
        Assert.Equal(ledgerBefore, wallet.Ledger.Count);
        var ok = await rebuyer.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(Guid.NewGuid(), tableId, 300));
        Assert.True(ok.Ok, ok.Error?.Code);
        await host.SettleAsync();
        Assert.Equal(SeatStatus.Active, host.Table.Actor.Current.State.Seats[offers[0].Seat]!.Status);
        Assert.Equal(300, host.Table.Actor.Current.State.Seats[offers[0].Seat]!.Stack);
        Assert.Equal(Signup(host) - minBuyIn - 300, await wallet.GetBalanceAsync(rebuyer.UserId));

        // Quem não recomprou: removido (broke) exatamente no fim da janela, cash-out 0.
        host.Clock.AdvanceTo(offers[1].DeadlineMs - 1);
        await host.SettleAsync();
        Assert.Null(Removed(host, offers[1].Seat));
        host.Clock.AdvanceTo(offers[1].DeadlineMs);
        await host.SettleAsync();
        var removed = Removed(host, offers[1].Seat)!;
        Assert.Equal(EngineRemovalReason.Broke, removed.Reason);
        Assert.Equal(0, removed.CashOut);
        Assert.Null(Removed(host, offers[0].Seat)); // a recompra cancelou o prazo dele
        AssertLastFrameIsRemoval(broke, offers[1].Seat, "broke");
        Assert.Null(await host.Services.GetRequiredService<IEscrowStore>().FindByUserAsync(broke.UserId));
        AssertUserLedger(wallet, broke.UserId, -minBuyIn); // cash-out 0 não lança
        Assert.Equal(Signup(host) - minBuyIn, await wallet.GetBalanceAsync(broke.UserId));

        var late = await broke.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(Guid.NewGuid(), tableId, 300));
        Assert.Equal(ErrorCodes.NotSeated, late.Error!.Code);
        AssertUserLedger(wallet, broke.UserId, -minBuyIn);
        await CashChecks.AssertConservedAsync(host, players.Select(p => p.UserId).ToList());
    }

    // ------------------------------------------------------------ INV-02 ao longo de várias mãos

    /// <summary>
    /// INV-02 com a carteira em memória ao longo de várias mãos, com entradas, saídas (no meio da mão e entre mãos),
    /// recompras válidas e recusadas, bots completando e saindo: a cada parada, o livro de cada mesa bate com as fichas
    /// na mesa e com o ledger, e carteiras + banca + mesas somam o que foi concedido.
    /// </summary>
    [Theory]
    [InlineData(5UL)]
    [InlineData(6UL)]
    public async Task INV_02_holds_across_many_hands_with_joins_leaves_and_rebuys(ulong seed)
    {
        await using var host = new AppHost(seed: seed);
        var rng = new Random((int)seed);
        var users = Enumerable.Range(0, 7).Select(i => $"inv{seed}-{i}").ToList();
        var clients = new Dictionary<string, GameClient>();
        foreach (var u in users)
            clients[u] = await host.ConnectAsync(u);
        var hands = 0L;

        for (var step = 0; step < 40; step++)
        {
            var user = users[rng.Next(users.Count)];
            var c = clients[user];
            if (host.Tables.TryGetSeat(user, out var seat))
            {
                if (rng.Next(3) == 0)
                    await c.Connection.InvokeAsync<CommandAck>("Rebuy", new RebuyCommand(Guid.NewGuid(), seat.TableId, rng.Next(1, 60) * 10L));
                else
                    await c.Connection.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), seat.TableId));
            }
            else
            {
                // Conexão nova a cada entrada (o cliente de teste guarda a versão da mesa anterior).
                c = clients[user] = await host.ConnectAsync(user);
                c.BetWhenOpen = rng.Next(2) == 0;
                await c.JoinAsync(buyIn: rng.Next(20, 100) * 10L);
            }
            await AdvanceAsync(host, rng.Next(1_000, 15_000));
            await CashChecks.AssertConservedAsync(host, users);
            hands = Math.Max(hands, host.Sink.Updates.Count(u => u.Events.OfType<HandEnded>().Any()));
        }

        // Todos saem; as mesas fecham com os bots devolvendo à banca.
        for (var round = 0; round < 10 && host.Tables.Tables.Count > 0; round++)
        {
            foreach (var c in clients.Values)
            {
                await c.Connection.InvokeAsync<CommandAck>("CancelMatchmaking", new CancelMatchmakingCommand(Guid.NewGuid()));
                if (host.Tables.TryGetSeat(c.UserId, out var seat))
                    await c.Connection.InvokeAsync<CommandAck>("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), seat.TableId));
            }
            await AdvanceAsync(host, 20_000);
        }
        Assert.Empty(host.Tables.Tables);
        Assert.Empty(await host.Services.GetRequiredService<IEscrowStore>().ListAsync());
        await CashChecks.AssertConservedAsync(host, users);
        Assert.True(hands >= 5, $"poucas mãos jogadas ({hands})");
        // Cada PlayerRemoved virou exatamente um cash-out (valor 0 não lança).
        var removals = host.Sink.Updates.SelectMany(u => u.Events.OfType<PlayerRemoved>().Select(p => (u.TableId, p))).ToList();
        var wallet = Wallet(host);
        var cashOuts = wallet.Ledger.Where(l => l.Reason is LedgerReasons.TableCashOut or LedgerReasons.BotCashOut
                                                && !l.IdempotencyKey.StartsWith("revert:", StringComparison.Ordinal)).ToList();
        Assert.Equal(removals.Count(r => r.p.CashOut > 0), cashOuts.Count);
        Assert.Equal(removals.Sum(r => r.p.CashOut), cashOuts.Sum(l => l.Delta));
    }

    // ------------------------------------------------------------ cenário e condução

    /// <summary>4 humanos: o 1º é conduzido pelo teste; os outros 3 jogam sozinhos e apostam o mínimo quando podem.</summary>
    private static async Task<(GameClient Manual, List<GameClient> Others)> SeatAfkTableAsync(AppHost host)
    {
        var manual = await host.ConnectAsync("m", autoPlay: false);
        Assert.True((await manual.JoinAsync()).Ok);
        var others = new List<GameClient>();
        foreach (var u in new[] { "p1", "p2", "p3" })
        {
            var c = await host.ConnectAsync(u);
            c.BetWhenOpen = true;
            Assert.True((await c.JoinAsync()).Ok);
            others.Add(c);
        }
        await host.SettleAsync();
        Assert.NotNull(manual.Seat);
        return (manual, others);
    }

    /// <summary>
    /// Mão 1 do jogador conduzido: escolhe a carta e passa quando pode (ações voluntárias, 0 strike); diante de uma
    /// aposta não faz nada (o prazo vence: fold automático, strike 1). Da mão 2 em diante não faz nada.
    /// </summary>
    private static async Task<bool> ActUntilFirstStrikeAsync(GameClient c, TableState s, int seat)
    {
        if (s.Phase != TablePhase.InHand || s.HandNumber != 1 || s.Hand is not { } hand
            || !hand.Players.TryGetValue(seat, out var me) || me.Folded)
            return false;
        if (hand.Phase == HandPhase.ChoosingReveal && me.ChosenSlot is null)
            return await OkAsync(c, "ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), c.TableId!, hand.HandId, 0));
        if (hand.Phase == HandPhase.Betting && hand.ToActSeat == seat && BettingRules.Legal(hand, seat)!.CanCheck)
            return await OkAsync(c, "PlaceBet", new PlaceBetCommand(Guid.NewGuid(), c.TableId!, hand.HandId, (int)hand.TurnId, ContractBetAction.Check, null));
        return false;
    }

    private static async Task<bool> OkAsync<T>(GameClient c, string method, T command)
    {
        var ack = await c.Connection.InvokeAsync<CommandAck>(method, command);
        Assert.True(ack.Ok, $"{c.UserId} {method}: {ack.Error?.Code}");
        return true;
    }

    /// <summary>Para, deixa o teste agir; se ele não agiu, anda o relógio até o próximo prazo.</summary>
    private static async Task DriveAsync(AppHost host, Func<bool> done, Func<TableState, Task<bool>> act, int maxSteps = 400)
    {
        for (var step = 0; step < maxSteps; step++)
        {
            await host.SettleAsync();
            if (done()) return;
            if (await act(host.Table.Actor.Current.State)) continue;
            var due = host.Clock.NextDueMs ?? throw new InvalidOperationException($"Nada agendado. {host.Describe()}");
            host.Clock.AdvanceTo(due);
        }
        throw new InvalidOperationException($"Condição não atingida. {host.Describe()}");
    }

    /// <summary>Anda <paramref name="ms"/> de prazo em prazo, parando o sistema entre um e outro.</summary>
    private static async Task AdvanceAsync(AppHost host, long ms)
    {
        var target = host.Clock.NowMs + ms;
        while (true)
        {
            await host.SettleAsync();
            if (host.Clock.NextDueMs is not { } due || due > target) break;
            host.Clock.AdvanceTo(due);
        }
        host.Clock.AdvanceTo(target);
        await host.SettleAsync();
    }

    // ------------------------------------------------------------ leituras

    private static InMemoryWalletService Wallet(AppHost host) => host.Services.GetRequiredService<InMemoryWalletService>();

    private static long Signup(AppHost host) => host.Services.GetRequiredService<LimiarConfig>().Economy.SignupBonus;

    private static PlayerRemoved? Removed(AppHost host, int seat) =>
        host.Sink.Updates.SelectMany(u => u.Events.OfType<PlayerRemoved>()).SingleOrDefault(p => p.Seat == seat);

    /// <summary><c>stateVersion</c> do <c>SeatFreed</c> do assento, ou <c>null</c>.</summary>
    private static long? SeatFreedAt(AppHost host, int seat)
    {
        foreach (var u in host.Sink.Updates)
            for (var i = 0; i < u.Events.Length; i++)
                if (u.Events[i] is SeatFreed f && f.Seat == seat)
                    return u.FirstVersion + i;
        return null;
    }

    private static List<JsonElement> Removals(GameClient c, int seat) =>
        [.. c.Received.Where(e => GameClient.Type(e) == EventTypes.PlayerRemoved
                                  && e.GetProperty("payload").GetProperty("seat").GetInt32() == seat)];

    private static void AssertLastFrameIsRemoval(GameClient c, int seat, string reason)
    {
        var last = c.Received[^1];
        Assert.Equal(EventTypes.PlayerRemoved, GameClient.Type(last));
        Assert.Equal(seat, last.GetProperty("payload").GetProperty("seat").GetInt32());
        Assert.Equal(reason, last.GetProperty("payload").GetProperty("reason").GetString());
        Assert.Single(Removals(c, seat));
    }

    private static bool IsEmptySeat(JsonElement e, int seat) =>
        GameClient.Type(e) == EventTypes.SeatChanged
        && e.GetProperty("payload").GetProperty("seat").GetProperty("seat").GetInt32() == seat
        && e.GetProperty("payload").GetProperty("seat").GetProperty("status").GetString() == "empty";

    private static Guid? HandIdOf(JsonElement e) =>
        e.GetProperty("handId").ValueKind == JsonValueKind.String ? e.GetProperty("handId").GetGuid() : null;

    /// <summary>Lançamentos do usuário no ledger, na ordem (sem estornos, que não deveriam existir nestes cenários).</summary>
    private static void AssertUserLedger(InMemoryWalletService wallet, string userId, params long[] deltas) =>
        Assert.Equal(deltas, wallet.Ledger.Where(l => l.Account == "user:" + userId).Select(l => l.Delta));
}

/// <summary>INV-02 (04 §B) com a carteira em memória.</summary>
internal static class CashChecks
{
    private static readonly string[] Debits = [LedgerReasons.TableBuyIn, LedgerReasons.BotBuyIn, LedgerReasons.BotRebuy];
    private static readonly string[] Credits = [LedgerReasons.TableCashOut, LedgerReasons.BotCashOut];

    /// <summary>
    /// Com o sistema parado:
    /// <list type="number">
    /// <item>cada mesa: <c>Σ stacks + Σ potes == buy-ins + recompras − cash-outs</c> do livro da mesa, sem violação
    /// registrada desde a criação (o livro é conferido a cada lote, então isso vale em todo instante);</item>
    /// <item>cada mesa: livro = ledger da mesa (débitos − estornos = buy-ins + recompras; créditos sem estorno = cash-outs);</item>
    /// <item>sistema: <c>Σ mesas + Σ cash-outs == Σ buy-ins + Σ recompras</c> pelo ledger (INV-02 literal) e
    /// <c>Σ carteiras + Σ bancas + Σ mesas == concedido</c>; nenhuma carteira negativa.</item>
    /// <item>o Matchmaker não registrou violação da <c>INV-02-LEDGER</c> em nenhum fim de mão.</item>
    /// </list>
    /// </summary>
    public static async Task AssertConservedAsync(AppHost host, IReadOnlyCollection<string> users)
    {
        await host.SettleAsync();
        var wallet = host.Services.GetRequiredService<InMemoryWalletService>();
        var signup = host.Services.GetRequiredService<LimiarConfig>().Economy.SignupBonus;
        foreach (var u in users) await wallet.GetBalanceAsync(u); // conta nasce no 1º acesso
        var ledger = wallet.Ledger;

        long onTables = 0;
        foreach (var table in host.Tables.Tables)
        {
            var cash = await table.Actor.ReadCashAsync();
            Assert.True(cash.Conserved, $"mesa {table.TableId} v{cash.StateVersion}: {cash.ChipsOnTable} na mesa ≠ {cash.Book}");
            Assert.Equal(0, cash.Violations);
            onTables += cash.ChipsOnTable;

            var mine = ledger.Where(l => l.RefId == table.TableId).ToList();
            var debited = -mine.Where(l => Debits.Contains(l.Reason)).Sum(l => l.Delta);
            var reverted = mine.Where(l => IsRevert(l)).Sum(l => l.Delta);
            var credited = mine.Where(l => Credits.Contains(l.Reason) && !IsRevert(l)).Sum(l => l.Delta);
            Assert.Equal(cash.Book.BuyIns + cash.Book.Rebuys, debited - reverted);
            Assert.Equal(cash.Book.CashOuts, credited);
            Assert.Equal(cash.Book.Expected, await wallet.GetTableNetAsync(table.TableId));
        }
        Assert.Equal(0, host.Matchmaker.LedgerViolations); // INV-02-LEDGER a cada fim de mão (SEC-T8-02), sem falso positivo

        var buyIns = -ledger.Where(l => Debits.Contains(l.Reason)).Sum(l => l.Delta);
        var cashOuts = ledger.Where(l => Credits.Contains(l.Reason)).Sum(l => l.Delta);
        Assert.Equal(buyIns, onTables + cashOuts);
        Assert.Equal(users.Count * signup, wallet.TotalUserBalance + wallet.TotalHouseBalance + onTables);
        foreach (var u in users)
            Assert.True(await wallet.GetBalanceAsync(u) >= 0, $"{u} com saldo negativo");
    }

    private static bool IsRevert(LedgerEntry l) => l.IdempotencyKey.StartsWith("revert:", StringComparison.Ordinal);
}
