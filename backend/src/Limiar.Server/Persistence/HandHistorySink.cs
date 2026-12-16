using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Tables;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Persistence;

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
                _hands[update.TableId] = new HandBuffer(started, update.ServerTimeMs);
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
        var tier = _registry.TryGetTable(tableId, out var t) ? t.Tier : "rookie";
        var summary = JsonSerializer.Serialize(new
        {
            handId = hand.Started.HandId,
            handNumber = hand.Started.HandNumber,
            events = hand.Events.Select(h => new { type = h.Type, version = h.Version, data = (object)h.Event }),
        }, Json);
        return new HandRecord(hand.Started.HandId, tableId, tier, hand.Started.HandNumber, hand.Limit,
            hand.StartedAtMs, endedAtMs, summary);
    }

    private sealed class HandBuffer(HandStarted started, long startedAtMs)
    {
        public HandStarted Started { get; } = started;
        public long StartedAtMs { get; } = startedAtMs;
        public int Limit { get; set; }
        public List<HandEvent> Events { get; } = [];
    }

    private sealed record HandEvent(string Type, long Version, DomainEvent Event);
}
