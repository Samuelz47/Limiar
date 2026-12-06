using System.Collections.Immutable;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Projections;
using Limiar.Server.Tables;

namespace Limiar.Simulator;

/// <summary>
/// INV-12 (04 B3.2): para cada evento e cada assento, PROJ-01 e PROJ-02 aplicadas sobre o JSON que o
/// <see cref="Projector"/> do servidor gera (o mesmo código da produção, sem rede). A cada comando aplicado à mesa o
/// simulador entrega o lote de eventos (<see cref="TableUpdate"/>) e este verificador confere os frames de cada
/// "conexão": um espectador no grupo da mesa e um por assento ocupado antes ou depois do lote.
/// <list type="bullet">
/// <item><b>PROJ-01</b>: carta fechada de assento ≠ S (ou qualquer carta fechada em frame que não é individual de
/// S) só tem a chave <c>faceUp</c>; <c>slot</c> só no objeto do próprio S, em frame individual dele; carta de
/// showdown só em <c>ShowdownRevealed</c>/<c>TableSnapshot</c>.</item>
/// <item><b>PROJ-02</b>: as chaves <c>total</c>, <c>busted</c> e <c>rank</c> só existem em <c>ShowdownRevealed</c>.</item>
/// <item>Extra (03 §3.2): cada conexão recebe cada <c>stateVersion</c> do lote exatamente uma vez e em ordem.</item>
/// </list>
/// O dono de uma carta é o <c>seat</c> numérico do objeto mais próximo que a contém; carta sem dono (a lista
/// <c>yourCards</c> de <c>CardsDealt</c>) é do destinatário e só pode vir em frame individual dele.
/// </summary>
public sealed class ProjectionChecks
{
    private static readonly byte[] DirectorySecret = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];
    private static readonly string[] SettlementKeys = ["total", "busted", "rank"];

    private readonly Projector _projector = new(new OpaquePlayerDirectory(DirectorySecret), new NoWallet());

    /// <summary>Eventos de domínio projetados (cada um conta uma vez, não por destinatário).</summary>
    public long Events { get; private set; }

    /// <summary>Frames gerados pelo <see cref="Projector"/>.</summary>
    public long Frames { get; private set; }

    /// <summary>Frames conferidos (frame × conexão que o recebe).</summary>
    public long FrameChecks { get; private set; }

    /// <summary>
    /// Confere o lote de eventos <paramref name="events"/> do comando que levou a mesa ao estado <paramref name="after"/>.
    /// <paramref name="firstVersion"/> é o <c>stateVersion</c> do 1º evento. Lista vazia = ok.
    /// </summary>
    public List<Violation> Check(
        string tableId, long firstVersion, long serverTimeMs, TableState before, TableState after, ImmutableArray<DomainEvent> events)
    {
        var violations = new List<Violation>();
        if (events.IsDefaultOrEmpty)
            return violations;

        IReadOnlyList<OutboundFrame> frames;
        try
        {
            frames = _projector.Project(new TableUpdate(tableId, firstVersion, serverTimeMs, after, events));
        }
        catch (Exception e)
        {
            violations.Add(new Violation("INV-12", $"Projector lançou {e.GetType().Name}: {e.Message} (eventos {firstVersion}..{firstVersion + events.Length - 1})"));
            return violations;
        }

        Events += events.Length;
        Frames += frames.Count;

        foreach (var viewer in Viewers(before, after))
        {
            var received = frames.Where(f => viewer.Receives(f)).ToList();
            FrameChecks += received.Count;
            CheckVersions(received, firstVersion, events.Length, viewer, tableId, violations);
            foreach (var frame in received)
            {
                CheckHiddenInfo(frame, viewer, violations);
                CheckSettlementKeys(frame, viewer, violations);
            }
            if (violations.Count > 0)
                break;
        }
        return violations;
    }

    /// <summary>
    /// PROJ-01 e PROJ-02 sobre um único frame, na visão da conexão do assento <paramref name="seat"/> do jogador
    /// <paramref name="playerId"/> (<c>null</c> = espectador). Exposto para provar que a checagem detecta vazamento.
    /// </summary>
    public static List<Violation> CheckFrame(OutboundFrame frame, int? seat, string? playerId)
    {
        var violations = new List<Violation>();
        var viewer = new Viewer(seat is null ? "espectador" : $"assento {seat}", seat, playerId);
        CheckHiddenInfo(frame, viewer, violations);
        CheckSettlementKeys(frame, viewer, violations);
        return violations;
    }

    // ------------------------------------------------------------ conexões

    /// <summary>Espectador + um por assento ocupado antes ou depois do lote (quem sentou ou saiu no lote também).</summary>
    private static List<Viewer> Viewers(TableState before, TableState after)
    {
        var viewers = new List<Viewer> { new("espectador", null, null) };
        var seen = new HashSet<(int, string)>();
        foreach (var state in new[] { before, after })
            foreach (var s in state.Occupied)
                if (seen.Add((s.Seat, s.PlayerId)))
                    viewers.Add(new Viewer($"assento {s.Seat}", s.Seat, s.PlayerId));
        return viewers;
    }

    private sealed record Viewer(string Name, int? Seat, string? PlayerId)
    {
        /// <summary>Semântica de <see cref="FrameRecipient"/>: grupo, grupo menos os excluídos ou o próprio jogador.</summary>
        public bool Receives(OutboundFrame f) => f.Recipient switch
        {
            FrameRecipient.Group => true,
            FrameRecipient.GroupExcept g => PlayerId is null || !g.Excludes(PlayerId),
            FrameRecipient.Player p => PlayerId is not null && p.PlayerId == PlayerId,
            _ => false,
        };

        public bool IsPersonal(OutboundFrame f) => f.Recipient is FrameRecipient.Player p && p.PlayerId == PlayerId;
    }

    // ------------------------------------------------------------ checagens

    private static void CheckVersions(List<OutboundFrame> received, long first, int count, Viewer v, string tableId, List<Violation> violations)
    {
        if (received.Count != count)
        {
            violations.Add(new Violation("INV-12", $"{v.Name} recebeu {received.Count} frames para {count} eventos (versões {first}..{first + count - 1}) na mesa {tableId}."));
            return;
        }
        for (var i = 0; i < received.Count; i++)
        {
            var f = received[i];
            var e = f.Envelope;
            if (f.StateVersion != first + i
                || e.GetProperty("stateVersion").GetInt64() != f.StateVersion
                || e.GetProperty("type").GetString() != f.Type
                || e.GetProperty("tableId").GetString() != tableId)
                violations.Add(new Violation("INV-12", $"{v.Name}: frame {i} do lote com versão/tipo/mesa incoerente ({f.Type} v{f.StateVersion}, esperado v{first + i})."));
        }
    }

    /// <summary>PROJ-01.</summary>
    private static void CheckHiddenInfo(OutboundFrame f, Viewer v, List<Violation> violations)
    {
        var personal = v.IsPersonal(f);
        Walk(f.Envelope.GetProperty("payload"), null, (obj, owner) =>
        {
            var mine = owner is null ? personal : personal && owner == v.Seat;
            if (obj.TryGetProperty("faceUp", out var faceUp))
            {
                if (faceUp.ValueKind == JsonValueKind.False && !mine && !OnlyFaceUp(obj))
                    violations.Add(new Violation("INV-12", $"PROJ-01: carta fechada do assento {owner} com dados para {v.Name} em {f.Type} v{f.StateVersion} (chaves: {Keys(obj)})."));
                if (obj.TryGetProperty("origin", out var origin) && origin.GetString() == "showdown"
                    && f.Type is not (EventTypes.ShowdownRevealed or EventTypes.TableSnapshot))
                    violations.Add(new Violation("INV-12", $"PROJ-01: carta de showdown fora do showdown ({f.Type} v{f.StateVersion})."));
            }
            if (obj.TryGetProperty("slot", out JsonElement _slot) && !mine)
                violations.Add(new Violation("INV-12", $"PROJ-01: slot do assento {owner} para {v.Name} em {f.Type} v{f.StateVersion}."));
        });
    }

    /// <summary>PROJ-02.</summary>
    private static void CheckSettlementKeys(OutboundFrame f, Viewer v, List<Violation> violations)
    {
        if (f.Type == EventTypes.ShowdownRevealed)
            return;
        Walk(f.Envelope.GetProperty("payload"), null, (obj, _) =>
        {
            foreach (var key in SettlementKeys)
                if (obj.TryGetProperty(key, out JsonElement _unused))
                    violations.Add(new Violation("INV-12", $"PROJ-02: chave {key} em {f.Type} v{f.StateVersion} para {v.Name}."));
        });
    }

    private static bool OnlyFaceUp(JsonElement obj)
    {
        var n = 0;
        foreach (var p in obj.EnumerateObject())
            if (p.Name != "faceUp" || ++n > 1)
                return false;
        return n == 1;
    }

    private static string Keys(JsonElement obj) => string.Join(",", obj.EnumerateObject().Select(p => p.Name));

    /// <summary>Visita todo objeto JSON com o dono (último <c>seat</c> numérico visto no caminho) em vigor.</summary>
    private static void Walk(JsonElement e, int? owner, Action<JsonElement, int?> visit)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (e.TryGetProperty("seat", out var s) && s.ValueKind == JsonValueKind.Number)
                    owner = s.GetInt32();
                visit(e, owner);
                foreach (var p in e.EnumerateObject())
                    Walk(p.Value, owner, visit);
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    Walk(item, owner, visit);
                break;
        }
    }

    /// <summary>Saldo fixo: só o <c>RebuyOffer.walletBalance</c> usa, e não é objeto de INV-12.</summary>
    private sealed class NoWallet : IWalletBalanceReader
    {
        public long GetBalance(string playerId) => 0;
    }
}
