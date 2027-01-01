using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Tables;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Persistence;

/// <summary>Assento participante no <c>hand_history.summary</c> (M4-T13): <c>UserId</c> null para bot ou ocupante desconhecido.</summary>
internal sealed record HandHistorySeat(int Seat, string? UserId, bool Bot);

/// <summary>
/// Decorador do <see cref="ITableEventSink"/> externo (Projector): entrega primeiro ao destino original e depois junta os
/// eventos de cada mão, de <c>HandStarted</c> a <c>HandEnded</c>, num <see cref="HandRecord"/> para o
/// <see cref="PersistenceWorker"/> (<c>hand_history</c>, 03 §5). Roda na thread da mesa: não bloqueia nem lança
/// (o enfileiramento é <see cref="PersistenceWorker.TryEnqueue"/>). O resumo tem todos os eventos de domínio da mão,
/// cartas fechadas inclusive, e só vai para o banco (04 A1: cartas só em <c>hand_history.summary</c>).
/// </summary>
public sealed class HandHistorySink(ITableEventSink inner, PersistenceWorker worker, TableRegistry registry, ILogger? log = null)
    : ITableEventSink
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ITableEventSink _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly PersistenceWorker _worker = worker ?? throw new ArgumentNullException(nameof(worker));
    private readonly TableRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly ILogger _log = log ?? NullLogger.Instance;
    private readonly ConcurrentDictionary<string, HandBuffer> _hands = new(StringComparer.Ordinal);

    public void Publish(TableUpdate update)
    {
        _inner.Publish(update);
        try { Collect(update); }
        catch (Exception ex) { _log.LogError(ex, "HandHistorySink: falha ao montar o histórico da mesa {TableId}", update.TableId); }
    }

    private void Collect(TableUpdate update)
    {
        for (var i = 0; i < update.Events.Length; i++)
        {
            var e = update.Events[i];
            if (e is HandStarted started)
            {
                _registry.TryGetTable(update.TableId, out var table);
                _hands[update.TableId] = new HandBuffer(started, update.ServerTimeMs, table?.Tier ?? "rookie",
                    table?.IsPrivate ?? false, SeatsOf(table, started));
            }
            if (!_hands.TryGetValue(update.TableId, out var hand))
                continue;

            hand.Events.Add(new HandEvent(e.GetType().Name, update.FirstVersion + i, e));
            if (e is LimitRolled l) hand.Limit = l.Limit;
            if (e is HandEnded ended && ended.HandId == hand.Started.HandId)
            {
                _hands.TryRemove(update.TableId, out _);
                _worker.TryEnqueue(Build(update.TableId, hand, update.ServerTimeMs));
            }
        }
    }

    private HandRecord Build(string tableId, HandBuffer hand, long endedAtMs)
    {
        var summary = SerializeSummary(hand.Started, hand.Seats, hand.Events.Select(h => (h.Event, h.Version)));
        return new HandRecord(hand.Started.HandId, tableId, hand.Tier, hand.Started.HandNumber, hand.Limit,
            hand.StartedAtMs, endedAtMs, summary, hand.IsPrivate);
    }

    /// <summary>
    /// O JSON do <c>hand_history.summary</c>: <c>handId</c>, <c>handNumber</c>, <c>seats</c> e os eventos de domínio em ordem
    /// (<c>type</c> = nome do tipo). Os jobs de 04 A5 (M4-T13) leem este formato; os testes deles montam os fixtures por aqui.
    /// </summary>
    internal static string SerializeSummary(HandStarted started, IReadOnlyList<HandHistorySeat> seats,
        IEnumerable<(DomainEvent Event, long Version)> events) =>
        JsonSerializer.Serialize(new
        {
            handId = started.HandId,
            handNumber = started.HandNumber,
            seats,
            events = events.Select(h => new { type = h.Event.GetType().Name, version = h.Version, data = (object)h.Event }),
        }, Json);

    /// <summary>
    /// Quem estava em cada assento participante no <c>HandStarted</c> (M4-T13): <c>userId</c> da conta (null para bot ou
    /// assento que o registro não conhece). Os jobs de 04 A5 atribuem as mãos às contas por aqui; o <c>playerId</c> dos
    /// eventos é opaco e muda a cada mesa. Só servidor, como o resto do resumo.
    /// </summary>
    private static ImmutableArray<HandHistorySeat> SeatsOf(RegisteredTable? table, HandStarted started) =>
        [.. started.Participants.Select(seat =>
        {
            var s = table is not null && seat >= 0 && seat < table.Seats.Length ? table.Seats[seat] : null;
            return new HandHistorySeat(seat, s?.UserId, s?.IsBot ?? false);
        })];

    private sealed class HandBuffer(HandStarted started, long startedAtMs, string tier, bool isPrivate, ImmutableArray<HandHistorySeat> seats)
    {
        public HandStarted Started { get; } = started;
        public string Tier { get; } = tier;
        public bool IsPrivate { get; } = isPrivate;
        public ImmutableArray<HandHistorySeat> Seats { get; } = seats;
        public long StartedAtMs { get; } = startedAtMs;
        public int Limit { get; set; }
        public List<HandEvent> Events { get; } = [];
    }

    private sealed record HandEvent(string Type, long Version, DomainEvent Event);
}
