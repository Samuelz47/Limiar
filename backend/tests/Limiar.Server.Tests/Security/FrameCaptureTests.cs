using System.Text.Json;
using System.Text.RegularExpressions;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Auth;
using Limiar.Server.Projections;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Projections;
using BetAction = Limiar.Contracts.BetAction;
using HitDecision = Limiar.Contracts.HitDecision;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Captura de frames de WebSocket para a revisão manual de 04 A6 item 3 (M2-T12, Security). Usa o <c>Program</c>
/// real (<see cref="AppHost"/>: matchmaking → mesa → projeção → dispatcher → fio) e conexões SignalR reais, com
/// relógio virtual e RNG semeado. Além de gravar (ver <see cref="Capture"/>), confere em todo frame recebido a matriz
/// de 04 A2.1, para a captura não depender só do olho:
/// <list type="bullet">
/// <item>carta fechada de outro assento só com <c>faceUp</c>; <c>slot</c> só do próprio destinatário;</item>
/// <item><c>total</c>/<c>busted</c>/<c>rank</c> só no <c>ShowdownRevealed</c>; carta <c>origin: showdown</c> só no
/// <c>ShowdownRevealed</c> e em snapshot de mão que chegou ao showdown;</item>
/// <item><c>legal</c> só para o jogador da vez; <c>reveal</c> (D-024) só em <c>ChoosingReveal</c>, com
/// <c>readySeats</c> sem slot e <c>yourChoice</c> só com a escolha do próprio destinatário, iguais ao estado do servidor;</item>
/// <item><c>playerId</c>/<c>displayName</c> opacos, iguais em forma para bots e humanos; nenhum id interno nem a palavra
/// "bot" no fio.</item>
/// </list>
/// </summary>
public sealed class FrameCaptureTests
{
    private const string Tier = "rookie";
    private const long BuyIn = 600;

    private static readonly Regex PublicPlayerId = new("^p_[0-9a-f]{12}$", RegexOptions.CultureInvariant);
    private static readonly string[] SettlementKeys = ["total", "busted", "rank"];

    /// <summary>
    /// Cenário A (4 humanos, sem bots). Mão 1 até o showdown: escolha trocada, escolha por timeout (strike), bet,
    /// raise, call, compra, parada, fold na rodada 2 (fora do showdown), pagamento; <c>Resync</c> na janela de
    /// revelação e depois do showdown. Mão 2 por W.O.: reconexões na janela de revelação (snapshot +
    /// <c>SessionReplaced</c>), bet, fold, saída da mesa no meio da mão (<c>PlayerRemoved</c>) e fold final; snapshot de
    /// reconexão e <c>Resync</c> depois do W.O.
    /// </summary>
    [Fact]
    public async Task Captura_A_showdown_e_WO_com_quatro_humanos()
    {
        await using var host = new AppHost(seed: 41);
        var cap = new Capture(host, "A");
        var table = new RegisteredTableView(host);
        string[] users = ["u0", "u1", "u2", "u3"];
        foreach (var u in users)
        {
            var r = await cap.ConnectAsync(u);
            await r.SendAsync("JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), Tier, BuyIn));
            await cap.SettleAsync();
        }
        var tableId = table.TableId;
        TableState State() => host.Table.Actor.Current.State;
        string UserAt(int seat) => table.UserAt(seat)!;

        // ---------------- Mão 1: showdown
        await cap.SettleAsync();
        var hand1 = State().Hand!;
        Assert.Equal(HandPhase.ChoosingReveal, hand1.Phase);
        var resyncsU1 = new List<JsonElement>();
        var resyncsU2 = new List<JsonElement>();
        var reveal1 = new Queue<Func<Task>>([
            () => cap.Of("u0").SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand1.HandId, 2)),
            () => cap.Of("u1").SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand1.HandId, 0)),
            async () => resyncsU1.Add(await cap.Of("u1").ResyncAsync(tableId)),
            async () => resyncsU2.Add(await cap.Of("u2").ResyncAsync(tableId)),
            () => cap.Of("u1").SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand1.HandId, 1)), // troca
            async () => resyncsU1.Add(await cap.Of("u1").ResyncAsync(tableId)),
            async () => resyncsU2.Add(await cap.Of("u2").ResyncAsync(tableId)),
            () => cap.Of("u2").SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand1.HandId, 1)),
            // u3 não escolhe: carta aleatória no prazo + strike (01 §5.1).
        ]);
        bool bet1 = false, raised1 = false, bet2 = false;
        int? folder1 = null;
        var hit1 = new HashSet<int>();

        await DriveAsync(cap, () => State() is { Phase: TablePhase.HandComplete, HandNumber: 1 }, async state =>
        {
            if (state.Phase != TablePhase.InHand || state.Hand is not { } hand) return false;
            if (hand.Phase == HandPhase.ChoosingReveal)
            {
                if (!reveal1.TryDequeue(out var step)) return false;
                await step();
                return true;
            }
            var (rec, legal) = Turn(cap, hand, UserAt);
            if (hand.Phase == HandPhase.HitOrStay)
            {
                var hit = legal.GetProperty("canHit").GetBoolean() && hit1.Add(hand.ToActSeat!.Value);
                await rec.SendAsync("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId,
                    hit ? HitDecision.Hit : HitDecision.Stay));
                return true;
            }
            PlaceBetCommand Bet(BetAction a, long? amount = null) => new(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId, a, amount);
            var canCheck = legal.GetProperty("canCheck").GetBoolean();
            PlaceBetCommand cmd;
            if (hand.BettingRound == 1 && canCheck && !bet1)
            {
                bet1 = true;
                cmd = Bet(BetAction.Bet, legal.GetProperty("minBet").GetInt64());
            }
            else if (hand.BettingRound == 1 && !canCheck && !raised1 && legal.GetProperty("minRaiseTo").ValueKind == JsonValueKind.Number)
            {
                raised1 = true;
                cmd = Bet(BetAction.Raise, legal.GetProperty("minRaiseTo").GetInt64());
            }
            else if (hand.BettingRound == 2 && canCheck && !bet2)
            {
                bet2 = true;
                cmd = Bet(BetAction.Bet, legal.GetProperty("minBet").GetInt64());
            }
            else if (hand.BettingRound == 2 && !canCheck && folder1 is null)
            {
                folder1 = hand.ToActSeat;
                cmd = Bet(BetAction.Fold);
            }
            else
                cmd = Bet(canCheck ? BetAction.Check : BetAction.Call);
            await rec.SendAsync("PlaceBet", cmd);
            return true;
        });

        Assert.True(bet1 && raised1 && bet2 && folder1 is not null && hit1.Count > 0, "o roteiro da mão 1 não cobriu todas as ações");
        var done1 = State();
        cap.RecordTruth("mão 1 (showdown)", done1, table);
        // Depois do showdown: snapshot de quem desistiu na rodada 2 e de quem foi ao showdown.
        var folderUser1 = UserAt(folder1!.Value);
        await cap.Of(folderUser1).ResyncAsync(tableId);
        await cap.Of(users.First(u => u != folderUser1)).ResyncAsync(tableId);
        await cap.SettleAsync();

        // ---------------- Mão 2: W.O.
        await DriveAsync(cap, () => State() is { Phase: TablePhase.InHand, Hand.HandNumber: 2 }, _ => Task.FromResult(false));
        var hand2 = State().Hand!;
        Assert.Equal(HandPhase.ChoosingReveal, hand2.Phase);
        var order = hand2.ActionOrder;
        string a = UserAt(order[0]), b = UserAt(order[1]), c = UserAt(order[2]), d = UserAt(order[3]);
        Recorder? oldB = null, oldC = null;
        var reveal2 = new Queue<Func<Task>>([
            () => cap.Of(a).SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand2.HandId, 0)),
            () => cap.Of(b).SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand2.HandId, 1)),
            async () => { oldB = cap.Of(b); await cap.ConnectAsync(b); },   // reconexão de quem já escolheu
            async () => { oldC = cap.Of(c); await cap.ConnectAsync(c); },   // reconexão de quem ainda não escolheu
            () => cap.Of(c).SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand2.HandId, 2)),
            () => cap.Of(d).SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand2.HandId, 0)),
        ]);
        bool bet = false, dLeft = false, midResync = false;
        var leaver = cap.Of(d);

        await DriveAsync(cap, () => State() is { Phase: TablePhase.HandComplete, HandNumber: 2 }, async state =>
        {
            if (state.Phase != TablePhase.InHand || state.Hand is not { } hand) return false;
            if (hand.Phase == HandPhase.ChoosingReveal)
            {
                if (!reveal2.TryDequeue(out var step)) return false;
                await step();
                return true;
            }
            Assert.Equal(HandPhase.Betting, hand.Phase); // W.O. na rodada 1: sem compras
            var seat = hand.ToActSeat!.Value;
            if (seat == order[1] && !midResync)
            {
                midResync = true; // snapshot no meio das apostas: legal só para quem tem a vez (b), null para c
                await cap.Of(b).ResyncAsync(tableId);
                await cap.Of(c).ResyncAsync(tableId);
                return true;
            }
            if (seat == order[2] && !dLeft)
            {
                dLeft = true; // d sai da mesa fora da vez dele: desiste da mão (fold) e recebe o próprio PlayerRemoved
                await cap.Of(d).SendAsync("LeaveTable", new LeaveTableCommand(Guid.NewGuid(), tableId));
                return true;
            }
            var (rec, legal) = Turn(cap, hand, UserAt);
            var action = seat == order[0] && legal.GetProperty("canCheck").GetBoolean() && !bet ? BetAction.Bet : BetAction.Fold;
            bet |= action == BetAction.Bet;
            await rec.SendAsync("PlaceBet", new PlaceBetCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId, action,
                action == BetAction.Bet ? legal.GetProperty("minBet").GetInt64() : null));
            return true;
        });

        var done2 = State();
        Assert.Equal(1, done2.Hand!.Players.Values.Count(p => !p.Folded));
        cap.RecordTruth("mão 2 (W.O.)", done2, table);
        await cap.ConnectAsync(c);          // snapshot automático depois do W.O. (fase Payout)
        await cap.Of(a).ResyncAsync(tableId); // o vencedor vê as próprias fechadas; os outros não
        await cap.SettleAsync();

        // ---------------- verificações
        var internalIds = table.InternalPlayerIds.Append(done2.Seats[order[3]]?.PlayerId).OfType<string>().ToList();
        foreach (var r in cap.Recorders)
            AssertRecorder(cap, r, table, internalIds);

        // PROJ-07 pelo fio: a troca de escolha de u1 não muda o snapshot de u2 (mesma versão, mesmo relógio).
        Assert.Equal(2, resyncsU2.Count);
        Assert.Equal(resyncsU2[0].GetProperty("payload").GetRawText(), resyncsU2[1].GetProperty("payload").GetRawText());
        // u1 vê a própria escolha antes e depois da troca; u2 (ainda sem escolher) não vê nenhuma das duas.
        static JsonElement RevealOf(JsonElement ack) => ack.GetProperty("payload").GetProperty("payload").GetProperty("reveal");
        Assert.Equal([0, 1], resyncsU1.Select(a => RevealOf(a).GetProperty("yourChoice").GetProperty("slot").GetInt32()));
        Assert.All(resyncsU2, a => Assert.Equal(JsonValueKind.Null, RevealOf(a).GetProperty("yourChoice").GetProperty("slot").ValueKind));
        Assert.All(resyncsU1.Concat(resyncsU2), a => Assert.Equal(new[] { table.SeatOf("u0"), table.SeatOf("u1") }.Order(),
            RevealOf(a).GetProperty("readySeats").EnumerateArray().Select(s => s.GetInt32()).Order()));
        // E a janela foi de fato capturada com `reveal` (conteúdo conferido contra o estado em AssertRecorder):
        // snapshot de entrada, Resync e reconexão, em pelo menos 3 conexões.
        Assert.True(cap.Recorders.Count(r => Envelopes(r).Any(e => Recorder.Type(e) == EventTypes.TableSnapshot
            && e.GetProperty("payload").GetProperty("reveal").ValueKind == JsonValueKind.Object)) >= 3);

        // Mão 1: quem desistiu não está no ShowdownRevealed; os outros 3 estão.
        var showdown = cap.Of("u0").Events.Single(e => Recorder.Type(e) == EventTypes.ShowdownRevealed);
        var shown = showdown.GetProperty("payload").GetProperty("hands").EnumerateArray().Select(h => h.GetProperty("seat").GetInt32()).ToList();
        Assert.DoesNotContain(folder1.Value, shown);
        Assert.Equal(3, shown.Count);
        // Timeout de revelação: só u3 levou strike, e a revelação dele saiu com auto: true.
        var strikes = cap.Of("u0").Events.Where(e => Recorder.Type(e) == EventTypes.AfkStrike)
            .Select(e => e.GetProperty("payload").GetProperty("seat").GetInt32()).Distinct().ToList();
        Assert.Equal([table.SeatOf("u3")], strikes);

        // Mão 2: nenhuma carta fechada de ninguém (vencedor nem desistentes) para quem não é o dono.
        foreach (var r in cap.Recorders.Where(r => !ReferenceEquals(r, oldB) && !ReferenceEquals(r, oldC)))
        {
            var me = SeatOfRecorder(r);
            foreach (var env in Envelopes(r).Where(e => HandIdOf(e) == hand2.HandId))
            {
                Assert.NotEqual(EventTypes.ShowdownRevealed, Recorder.Type(env));
                FrameChecks.Walk(env.GetProperty("payload"), null, (obj, owner) =>
                {
                    if (owner != me && obj.TryGetProperty("origin", out var origin))
                        Assert.NotEqual("showdown", origin.GetString());
                });
            }
        }
        var awarded = cap.Of(a).Events.Last(e => Recorder.Type(e) == EventTypes.PotsAwarded);
        Assert.True(awarded.GetProperty("payload").GetProperty("byForfeit").GetBoolean());

        // Reconexões: a conexão antiga termina em SessionReplaced e não recebe mais nada.
        foreach (var old in new[] { oldB!, oldC! })
        {
            await old.Closed.WaitAsync(TimeSpan.FromSeconds(10));
            // O cliente do SignalR dispara o Closed sem esperar os handlers em fila: o frame pode não estar gravado (P-327, P-333).
            await host.WaitForAsync(() => old.Events.Any(e => Recorder.Type(e) == EventTypes.SessionReplaced),
                $"SessionReplaced em {old.Label}");
            Assert.Equal(EventTypes.SessionReplaced, Recorder.Type(old.Events[^1]));
        }
        // Quem saiu: o último frame é o próprio PlayerRemoved (left); nada da mão depois disso.
        var lastOfLeaver = leaver.Events[^1];
        Assert.Equal(EventTypes.PlayerRemoved, Recorder.Type(lastOfLeaver));
        Assert.Equal("left", lastOfLeaver.GetProperty("payload").GetProperty("reason").GetString());

        // Cobertura: 1 frame de cada fase chegou a pelo menos 2 destinatários.
        string[] required =
        [
            EventTypes.TableSnapshot, EventTypes.SeatChanged, EventTypes.HandStarted, EventTypes.AntesPosted,
            EventTypes.LimitRolled, EventTypes.CardsDealt, EventTypes.RevealPhaseStarted, EventTypes.PlayerReady,
            EventTypes.CardsRevealed, EventTypes.TurnStarted, EventTypes.BetPlaced, EventTypes.BettingRoundEnded,
            EventTypes.PlayerHit, EventTypes.PlayerStayed, EventTypes.HitPhaseEnded, EventTypes.ShowdownRevealed,
            EventTypes.PotsAwarded, EventTypes.HandEnded, EventTypes.AfkStrike, EventTypes.PlayerRemoved,
        ];
        foreach (var type in required)
            Assert.True(cap.Recorders.Count(r => r.Events.Any(e => Recorder.Type(e) == type)) >= 2, $"{type} não chegou a 2 destinatários");
        Assert.Contains(cap.Recorders, r => r.Events.Any(e => Recorder.Type(e) == EventTypes.SessionReplaced));

        cap.Write();
    }

    /// <summary>
    /// Cenário B (2 humanos + 2 bots completados pelo Matchmaker em 10 s): uma mão inteira. Confere que o assento de bot
    /// tem a mesma forma do humano no fio (04 A2.1: "é bot" nunca sai do servidor).
    /// </summary>
    [Fact]
    public async Task Captura_B_mao_com_bots_indistinguiveis()
    {
        await using var host = new AppHost(seed: 43);
        var cap = new Capture(host, "B");
        var table = new RegisteredTableView(host);
        string[] users = ["h0", "h1"];
        foreach (var u in users)
        {
            var r = await cap.ConnectAsync(u);
            await r.SendAsync("JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), Tier, BuyIn));
        }
        await cap.SettleAsync();
        var tableId = table.TableId;
        TableState State() => host.Table.Actor.Current.State;
        var chosen = new HashSet<string>();

        await DriveAsync(cap, () => users.All(u => cap.Of(u).Events.Any(e => Recorder.Type(e) == EventTypes.HandEnded)), async state =>
        {
            if (state.Phase != TablePhase.InHand || state.Hand is not { } hand) return false;
            if (hand.Phase == HandPhase.ChoosingReveal)
            {
                var u = users.FirstOrDefault(x => !chosen.Contains(x) && hand.Players.ContainsKey(table.SeatOf(x)));
                if (u is null) return false;
                chosen.Add(u);
                await cap.Of(u).SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand.HandId, 0));
                return true;
            }
            if (table.UserAt(hand.ToActSeat!.Value) is null) return false; // vez do bot: o relógio anda
            var (rec, legal) = Turn(cap, hand, s => table.UserAt(s)!);
            if (hand.Phase == HandPhase.HitOrStay)
                await rec.SendAsync("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId, HitDecision.Stay));
            else
                await rec.SendAsync("PlaceBet", new PlaceBetCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId,
                    legal.GetProperty("canCheck").GetBoolean() ? BetAction.Check : BetAction.Call));
            return true;
        });

        Assert.Equal(2, host.Table.Bots);
        if (State().Hand is { } last) cap.RecordTruth("mão 1 (com bots)", State(), table);
        await cap.Of("h0").ResyncAsync(tableId);
        await cap.SettleAsync();

        foreach (var r in cap.Recorders)
            AssertRecorder(cap, r, table, table.InternalPlayerIds);

        // Mesma forma de assento para bot e humano em todo SeatChanged e snapshot.
        foreach (var r in cap.Recorders)
            foreach (var env in Envelopes(r))
            {
                var seats = Recorder.Type(env) switch
                {
                    EventTypes.TableSnapshot => env.GetProperty("payload").GetProperty("seats").EnumerateArray().ToList(),
                    EventTypes.SeatChanged => [env.GetProperty("payload").GetProperty("seat")],
                    _ => [],
                };
                var shapes = seats.Where(s => s.GetProperty("status").GetString() != "empty")
                    .Select(s => (Bot: table.IsBotAt(s.GetProperty("seat").GetInt32()), Keys: string.Join(",", s.EnumerateObject().Select(p => p.Name))))
                    .ToList();
                foreach (var botShape in shapes.Where(s => s.Bot))
                    Assert.All(shapes.Where(s => !s.Bot), human => Assert.Equal(human.Keys.Replace(",isYou", "").Replace(",cards", ""),
                        botShape.Keys.Replace(",isYou", "").Replace(",cards", "")));
            }

        cap.Write();
    }

    // ------------------------------------------------------------ condução

    private static async Task DriveAsync(Capture cap, Func<bool> done, Func<TableState, Task<bool>> act, int maxSteps = 300)
    {
        for (var step = 0; step < maxSteps; step++)
        {
            await cap.SettleAsync();
            if (done()) return;
            if (await act(cap.Host.Table.Actor.Current.State)) continue;
            var due = cap.Host.Clock.NextDueMs ?? throw new InvalidOperationException($"Captura {cap.Scenario}: nada agendado. {cap.Host.Describe()}");
            cap.Host.Clock.AdvanceTo(due);
        }
        throw new InvalidOperationException($"Captura {cap.Scenario}: condição não atingida.");
    }

    /// <summary>Conexão do jogador da vez e o <c>legal</c> que chegou a ela pelo fio (o teste decide só por ele).</summary>
    private static (Recorder Rec, JsonElement Legal) Turn(Capture cap, HandState hand, Func<int, string> userAt)
    {
        var rec = cap.Of(userAt(hand.ToActSeat!.Value));
        var legal = rec.LegalFor(hand.TurnId)
            ?? throw new InvalidOperationException($"{rec.Label} sem legal do turno {hand.TurnId}");
        return (rec, legal);
    }

    // ------------------------------------------------------------ verificações (04 A2.1)

    /// <summary>Envelopes que a conexão recebeu: eventos e o snapshot de cada ack de <c>Resync</c>.</summary>
    private static IEnumerable<JsonElement> Envelopes(Recorder r) =>
        r.All.Select(i => i.Kind == "event" ? i.Frame : i.Frame.GetProperty("payload"));

    private static Guid? HandIdOf(JsonElement env) =>
        env.GetProperty("handId").ValueKind == JsonValueKind.String ? env.GetProperty("handId").GetGuid() : null;

    private static int? SeatOfRecorder(Recorder r) =>
        Envelopes(r).Where(e => Recorder.Type(e) == EventTypes.TableSnapshot)
            .Select(e => (int?)e.GetProperty("payload").GetProperty("yourSeat").GetInt32()).FirstOrDefault();

    private static void AssertRecorder(Capture cap, Recorder r, RegisteredTableView table, IReadOnlyList<string> internalIds)
    {
        var me = SeatOfRecorder(r);
        var dealt = cap.Host.Sink.Updates
            .SelectMany(u => u.Events.OfType<Engine.Events.CardsDealt>().Select(d => (u.State.Hand!.HandId, d)))
            .ToDictionary(x => x.HandId, x => x.d.Hands.FirstOrDefault(h => h.Seat == me));
        long last = -1;

        foreach (var (kind, frame) in r.All)
        {
            var raw = frame.GetRawText();
            Assert.DoesNotContain("bot", raw, StringComparison.OrdinalIgnoreCase);
            foreach (var id in internalIds)
                Assert.DoesNotContain($"\"{id}\"", raw, StringComparison.Ordinal);

            var env = kind == "event" ? frame : frame.GetProperty("payload");
            var type = Recorder.Type(env);
            if (type == EventTypes.SessionReplaced)
            {
                Assert.Equal("{}", env.GetProperty("payload").GetRawText());
                continue;
            }
            var payload = env.GetProperty("payload");
            var where = $"{r.Label} v{env.GetProperty("stateVersion").GetInt64()} {type} ({kind})";

            // Versões contíguas no stream de eventos depois do 1º snapshot (03 §3.2).
            if (kind == "event")
            {
                var v = env.GetProperty("stateVersion").GetInt64();
                if (type == EventTypes.TableSnapshot && last < 0) last = v;
                else if (last >= 0 && type != EventTypes.TableSnapshot)
                {
                    Assert.True(v == last + 1, $"{where}: depois de v{last}");
                    last = v;
                }
            }

            FrameChecks.Walk(payload, null, (obj, owner) =>
            {
                var mine = owner is null || owner == me; // sem dono = yourCards (conferido abaixo)
                if (obj.TryGetProperty("faceUp", out var faceUp))
                {
                    if (faceUp.ValueKind == JsonValueKind.False && !mine)
                        Assert.True(obj.EnumerateObject().Select(p => p.Name).SequenceEqual(["faceUp"]), $"{where}: fechada do assento {owner}: {obj.GetRawText()}");
                    if (obj.TryGetProperty("origin", out var origin) && origin.GetString() == "showdown")
                        Assert.True(type is EventTypes.ShowdownRevealed or EventTypes.TableSnapshot, $"{where}: carta de showdown");
                }
                if (obj.TryGetProperty("slot", out _) && !obj.TryGetProperty("deadline", out _))
                    Assert.True(mine, $"{where}: slot do assento {owner}: {obj.GetRawText()}");
                if (obj.TryGetProperty("playerId", out var pid))
                {
                    Assert.Matches(PublicPlayerId, pid.GetString()!);
                    var shown = obj.GetProperty("displayName").GetString()!;
                    Assert.True(DisplayNames.IsGenerated(shown), $"{where}: displayName {shown} fora do gerador");
                }
                if (type != EventTypes.ShowdownRevealed)
                    foreach (var key in SettlementKeys)
                        Assert.False(obj.TryGetProperty(key, out _), $"{where}: chave {key}");
            });

            switch (type)
            {
                case EventTypes.CardsDealt when payload.GetProperty("yourCards").ValueKind == JsonValueKind.Array:
                    var truth = dealt[env.GetProperty("handId").GetGuid()];
                    Assert.False(truth.Cards.IsDefaultOrEmpty, $"{where}: yourCards sem estar na mão");
                    Assert.Equal(truth.Cards.Select(x => (int)x.Value), payload.GetProperty("yourCards").EnumerateArray().Select(x => x.GetProperty("value").GetInt32()));
                    break;
                case EventTypes.TurnStarted when payload.TryGetProperty("legal", out var legal) && legal.ValueKind != JsonValueKind.Null:
                    Assert.Equal(me, payload.GetProperty("seat").GetInt32());
                    break;
                case EventTypes.TableSnapshot:
                    Assert.Equal(me, payload.GetProperty("yourSeat").GetInt32());
                    var turn = payload.GetProperty("turn");
                    if (turn.ValueKind == JsonValueKind.Object && turn.GetProperty("legal").ValueKind != JsonValueKind.Null)
                        Assert.Equal(me, turn.GetProperty("seat").GetInt32());
                    // D-024 (03 §3.6, PROJ-07): `reveal` sempre presente; objeto só em Dealing.ChoosingReveal, com os
                    // prontos (sem o slot) iguais ao estado do servidor nessa versão e só a escolha do próprio destinatário.
                    var reveal = payload.GetProperty("reveal");
                    if (payload.GetProperty("step").GetString() != "ChoosingReveal")
                    {
                        Assert.True(reveal.ValueKind == JsonValueKind.Null, $"{where}: reveal fora da janela");
                        break;
                    }
                    Assert.Equal(["deadline", "readySeats", "yourChoice"], reveal.EnumerateObject().Select(p => p.Name));
                    var version = env.GetProperty("stateVersion").GetInt64();
                    var hand = cap.Host.Sink.Updates.Last(u => u.LastVersion <= version).State.Hand!;
                    Assert.Equal(HandPhase.ChoosingReveal, hand.Phase);
                    Assert.Equal(hand.TurnDeadlineMs, reveal.GetProperty("deadline").GetInt64());
                    Assert.Equal(hand.Players.Values.Where(p => p.ChosenSlot is not null).Select(p => p.Seat).Order(),
                        reveal.GetProperty("readySeats").EnumerateArray().Select(s => s.GetInt32()));
                    var choice = reveal.GetProperty("yourChoice");
                    if (me is not { } mySeat || !hand.Players.TryGetValue(mySeat, out var own) || own.Folded)
                    {
                        Assert.True(choice.ValueKind == JsonValueKind.Null, $"{where}: yourChoice de quem não está na mão");
                        break;
                    }
                    Assert.Equal(["slot"], choice.EnumerateObject().Select(p => p.Name));
                    // Trocar de escolha não gera evento (a versão não muda), então o estado gravado nessa versão só diz
                    // SE o destinatário já escolheu; o valor da troca é conferido no cenário (acks de Resync do u1).
                    var slot = choice.GetProperty("slot");
                    Assert.Equal(own.ChosenSlot is null, slot.ValueKind == JsonValueKind.Null);
                    if (slot.ValueKind == JsonValueKind.Number) Assert.InRange(slot.GetInt32(), 0, 2);
                    break;
            }

            if (kind == "event")
                FrameChecks.AssertMatchesContract(new OutboundFrame(FrameRecipient.Group.Instance, type, env.GetProperty("stateVersion").GetInt64(), env));
        }
    }
}
