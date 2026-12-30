using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Limiar.Contracts.Commands;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Tests.Integration;
using Limiar.Server.Tests.Security;
using BetAction = Limiar.Contracts.BetAction;
using HitDecision = Limiar.Contracts.HitDecision;

namespace Limiar.Server.Tests.Fixtures;

/// <summary>Jogada de aposta decidida pelo roteiro (o teste decide só pelo <c>legal</c> que chegou ao jogador pelo fio).</summary>
internal readonly record struct Move(BetAction Action, long? Amount = null)
{
    public static Move Check => new(BetAction.Check);
    public static Move Call => new(BetAction.Call);
    public static Move Fold => new(BetAction.Fold);
    public static Move AllIn => new(BetAction.AllIn);
}

internal sealed record BetCtx(int User, HandState Hand, JsonElement Legal)
{
    public bool CanCheck => Legal.GetProperty("canCheck").GetBoolean();
    public long? MinBet => Legal.GetProperty("minBet") is { ValueKind: JsonValueKind.Number } n ? n.GetInt64() : null;
    public long? MinRaiseTo => Legal.GetProperty("minRaiseTo") is { ValueKind: JsonValueKind.Number } n ? n.GetInt64() : null;
    public Move Passive => CanCheck ? Move.Check : Move.Call;
}

internal sealed record HitCtx(int User, int HitsSoFar, HandState Hand, bool CanHit);

/// <summary>Roteiro de uma mão: como cada usuário (u0..u3) escolhe, aposta e compra, e quem se cala (AFK).</summary>
internal sealed class Brain
{
    public Func<BetCtx, Move> Bet { get; init; } = c => c.Passive;
    public Func<HitCtx, bool> Hit { get; init; } = _ => false;
    public Func<int, int> Slot { get; init; } = u => u % 3;

    /// <summary>Não escolhem a carta (timeout na janela de revelação: carta aleatória + strike).</summary>
    public HashSet<int> SilentReveal { get; init; } = [];

    /// <summary>Não agem nas apostas.</summary>
    public HashSet<int> SilentBet { get; init; } = [];

    /// <summary>Não agem nas compras.</summary>
    public HashSet<int> SilentHit { get; init; } = [];

    /// <summary>Ações que o roteiro faz uma vez, antes de a mesa agir: quando <c>When</c> vale, executa <c>Do</c>.</summary>
    public List<(Func<HandState, bool> When, Func<ScenarioRun, Task> Do)> Hooks { get; init; } = [];
}

internal sealed record Scenario(
    string Slug, ulong Seed, int Viewer, long[] BuyIns, Func<Brain> MakeBrain, Func<IReadOnlyList<DomainEvent>, int, bool> Holds, string Covers, bool ThroughCleanup = false);

/// <summary>Contexto que os ganchos do roteiro enxergam.</summary>
internal sealed class ScenarioRun(Capture cap, RegisteredTableView table, int viewer)
{
    public Capture Cap { get; } = cap;
    public RegisteredTableView Table { get; } = table;
    public int Viewer { get; } = viewer;
    public string ViewerId => $"u{Viewer}";
}

internal sealed record RecordedFixture(string Slug, string Jsonl, int ViewerSeat, bool Holds, IReadOnlyList<DomainEvent> Events);

/// <summary>
/// Grava a visão de UM assento de UMA mão pelo fio real (<c>AppHost</c>: matchmaking → mesa → projeção → dispatcher →
/// WebSocket do <c>TestServer</c>), com relógio virtual e RNG semeado: mesma seed + mesmo roteiro = mesmos bytes.
/// Cada linha é <c>{"seq","to","kind","frame"}</c> (<c>seq</c> 1..n por arquivo; <c>to</c> = rótulo da conexão;
/// <c>kind</c> = <c>event</c> ou <c>ack:Resync</c>). Se o jogador reconecta, as linhas da conexão antiga vêm antes das
/// da nova. A última linha é sempre o ack de um <c>Resync</c> depois da mão: o snapshot final para conferir o replay.
/// </summary>
internal static class FrameFixtureRecorder
{
    private const string Tier = "rookie";

    public static async Task<RecordedFixture> RecordAsync(Scenario s)
    {
        await using var host = new AppHost(s.Seed);
        var cap = new Capture(host, s.Slug);
        var table = new RegisteredTableView(host);
        var users = Enumerable.Range(0, s.BuyIns.Length).Select(i => $"u{i}").ToArray();
        for (var i = 0; i < users.Length; i++)
        {
            var r = await cap.ConnectAsync(users[i]);
            await r.SendAsync("JoinMatchmaking", new JoinMatchmakingCommand(Guid.NewGuid(), Tier, s.BuyIns[i]));
            await cap.SettleAsync();
        }
        var tableId = table.TableId;
        var brain = s.MakeBrain();
        var run = new ScenarioRun(cap, table, s.Viewer);
        var chosen = new HashSet<int>();
        var hits = new Dictionary<int, int>();
        var fired = new HashSet<int>();
        TableState State() => host.Table.Actor.Current.State;
        int UserIdx(int seat) => int.Parse(table.UserAt(seat)![1..]);

        for (var step = 0; step < 400; step++)
        {
            await cap.SettleAsync();
            var state = State();
            if (state is { Phase: TablePhase.HandComplete, HandNumber: 1 }) break;
            if (state is { Phase: TablePhase.InHand, Hand: { } hand })
            {
                var hook = brain.Hooks.Select((h, i) => (h, i)).FirstOrDefault(x => x.h.Do is not null && !fired.Contains(x.i) && x.h.When(hand));
                if (hook.h.Do is not null)
                {
                    fired.Add(hook.i);
                    await hook.h.Do(run);
                    continue;
                }
                if (await ActAsync(cap, table, brain, hand, tableId, chosen, hits, UserIdx)) continue;
            }
            var due = host.Clock.NextDueMs ?? throw new InvalidOperationException($"{s.Slug}: nada agendado. {host.Describe()}");
            host.Clock.AdvanceTo(due);
        }
        Assert.True(State() is { Phase: TablePhase.HandComplete, HandNumber: 1 }, $"{s.Slug}: mão não terminou");

        // Recompra (RebuyOffer) só sai no HandCleanup: avança até a limpeza, não até o timeout da oferta.
        if (s.ThroughCleanup)
        {
            await cap.SettleAsync();
            var cleanupAt = State().NextHandAtMs;
            Assert.True(cleanupAt > 0, $"{s.Slug}: sem HandCleanup agendado");
            host.Clock.AdvanceTo(cleanupAt);
            await cap.SettleAsync();
        }

        var viewerId = $"u{s.Viewer}";
        await cap.Of(viewerId).ResyncAsync(tableId);
        await cap.SettleAsync();

        var viewerSeat = table.SeatOf(viewerId);
        var sb = new StringBuilder();
        var seq = 0;
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rec in cap.Recorders.Where(r => r.UserId == viewerId))
            foreach (var (kind, frame) in rec.All)
                sb.Append("{\"seq\":").Append(++seq).Append(",\"to\":\"").Append(rec.Label).Append("\",\"kind\":\"")
                  .Append(kind).Append("\",\"frame\":").Append(Canonical(frame, ids)).Append("}\n");

        var events = host.Sink.Updates.SelectMany(u => u.Events).ToList();
        return new RecordedFixture(s.Slug, sb.ToString(), viewerSeat, s.Holds(events, viewerSeat), events);
    }

    private const long TableHarnessStartMs = Tables.TableHarness.StartMs;
    public const string FixtureTableId = "tf1xture00001";
    private static readonly string[] Avatars = ["avatar_fox", "avatar_owl", "avatar_cat", "avatar_bear", "avatar_frog", "avatar_deer"];

    /// <summary>
    /// O que o servidor sorteia sem passar pelo RNG semeado (tableId, playerId opaco = HMAC por mesa, nome sorteado e
    /// avatar de placeholder) vira valor fixo, na ordem de aparição no arquivo; o resto do JSON fica como veio do fio. Sem isso o
    /// arquivo muda a cada gravação.
    /// </summary>
    private static string Canonical(JsonElement frame, Dictionary<string, int> ids)
    {
        var node = JsonNode.Parse(frame.GetRawText())!;
        void Visit(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    // SessionReplaced é montado pelo Hub com o relógio real, fora do relógio virtual da mesa.
                    if (o["type"]?.GetValue<string>() == "SessionReplaced") o["serverTime"] = TableHarnessStartMs;
                    if (o["tableId"] is JsonValue t && t.TryGetValue<string>(out var tid) && tid.Length > 0) o["tableId"] = FixtureTableId;
                    if (o["playerId"] is JsonValue p && p.TryGetValue<string>(out var pid))
                    {
                        if (!ids.TryGetValue(pid, out var k)) ids[pid] = k = ids.Count + 1;
                        o["playerId"] = $"p_{k:x12}";
                        if (o["displayName"] is not null) o["displayName"] = $"Jogador_{100 + k}";
                        if (o["avatarSku"] is not null) o["avatarSku"] = Avatars[k % Avatars.Length];
                    }
                    foreach (var kv in o.ToList()) Visit(kv.Value);
                    break;
                case JsonArray a:
                    foreach (var x in a) Visit(x);
                    break;
            }
        }
        Visit(node);
        return node.ToJsonString();
    }

    private static async Task<bool> ActAsync(
        Capture cap, RegisteredTableView table, Brain brain, HandState hand, string tableId,
        HashSet<int> chosen, Dictionary<int, int> hits, Func<int, int> userIdx)
    {
        if (hand.Phase == HandPhase.ChoosingReveal)
        {
            foreach (var seat in hand.ActionOrder)
            {
                if (hand.Players[seat].Folded || hand.Players[seat].ChosenSlot is not null || table.UserAt(seat) is null) continue;
                var u = userIdx(seat);
                if (brain.SilentReveal.Contains(u) || !chosen.Add(u)) continue;
                await cap.Of($"u{u}").SendAsync("ChooseReveal", new ChooseRevealCommand(Guid.NewGuid(), tableId, hand.HandId, brain.Slot(u)));
                return true;
            }
            return false;
        }
        if (hand.ToActSeat is not { } toAct) return false;
        var user = userIdx(toAct);
        var rec = cap.Of($"u{user}");
        var legal = rec.LegalFor(hand.TurnId) ?? throw new InvalidOperationException($"{rec.Label} sem legal do turno {hand.TurnId}");
        if (hand.Phase == HandPhase.HitOrStay)
        {
            if (brain.SilentHit.Contains(user)) return false;
            var canHit = legal.GetProperty("canHit").GetBoolean();
            hits.TryGetValue(user, out var n);
            var hit = canHit && brain.Hit(new HitCtx(user, n, hand, canHit));
            if (hit) hits[user] = n + 1;
            await rec.SendAsync("HitOrStay", new HitOrStayCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId,
                hit ? HitDecision.Hit : HitDecision.Stay));
            return true;
        }
        if (brain.SilentBet.Contains(user)) return false;
        var move = brain.Bet(new BetCtx(user, hand, legal));
        await rec.SendAsync("PlaceBet", new PlaceBetCommand(Guid.NewGuid(), tableId, hand.HandId, (int)hand.TurnId, move.Action, move.Amount));
        return true;
    }
}
