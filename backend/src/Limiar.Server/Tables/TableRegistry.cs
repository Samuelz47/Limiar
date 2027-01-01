using System.Collections.Concurrent;
using System.Collections.Immutable;
using Limiar.Engine.Hand;

namespace Limiar.Server.Tables;

/// <summary>
/// Onde o usuário está sentado. <c>PlayerId</c> é o id público e opaco do assento nessa mesa (vai nos eventos
/// e snapshots); nunca é o <c>UserId</c>, e muda a cada mesa.
/// </summary>
public sealed record SeatAssignment(
    string UserId, string DisplayName, string TableId, string Tier, int Seat, string PlayerId);

/// <summary>Ocupante de um assento, como o registro o conhece. Bot: <c>UserId</c> e <c>DisplayName</c> nulos.</summary>
public sealed record RegisteredSeat(int Seat, string PlayerId, bool IsBot, string? UserId, string? DisplayName);

/// <summary>Uma mesa ativa: o actor e quem o Matchmaker sentou em cada assento (6 posições, <c>null</c> = livre).</summary>
public sealed record RegisteredTable(string TableId, string Tier, TableActor Actor, ImmutableArray<RegisteredSeat?> Seats)
{
    /// <summary>Mesa de partida privada (03 §3.12): fora de tudo o que é público.</summary>
    public bool IsPrivate { get; init; }

    public int Humans => Seats.Count(s => s is { IsBot: false });
    public int Bots => Seats.Count(s => s is { IsBot: true });
}

/// <summary>
/// Índice das mesas ativas (D-023: dono M2-T7): <c>tableId → TableActor</c>, <c>userId → (tableId, seat,
/// playerId)</c> e contagem por tier. Leitura thread-safe de qualquer thread (hub, adaptador da M2-T6);
/// escrita só pelo <c>Matchmaker</c> (actor único), então cada entrada é um registro imutável trocado inteiro.
/// O assento sai do índice do usuário quando ele sai da mesa (<c>PlayerRemoved</c>, cash-out feito) e do
/// índice da mesa quando o assento fica livre (<c>SeatFreed</c>).
/// </summary>
public sealed class TableRegistry
{
    private readonly ConcurrentDictionary<string, RegisteredTable> _tables = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SeatAssignment> _byUser = new(StringComparer.Ordinal);

    // ------------------------------------------------ leitura

    public bool TryGetTable(string tableId, out RegisteredTable table) => _tables.TryGetValue(tableId, out table!);

    public TableActor? GetActor(string tableId) => _tables.TryGetValue(tableId, out var t) ? t.Actor : null;

    /// <summary>Assento atual do usuário (sentado e ainda não saiu).</summary>
    public bool TryGetSeat(string userId, out SeatAssignment seat) => _byUser.TryGetValue(userId, out seat!);

    /// <summary>Resolve o <c>playerId</c> público de uma mesa para o usuário (null para bot ou desconhecido).</summary>
    public string? FindUserId(string tableId, string playerId) =>
        _tables.TryGetValue(tableId, out var t)
            ? t.Seats.FirstOrDefault(s => s is not null && s.PlayerId == playerId)?.UserId
            : null;

    public IReadOnlyList<RegisteredTable> Tables => [.. _tables.Values];

    public int CountTables(string tier) => _tables.Values.Count(t => !t.IsPrivate && t.Tier == tier);

    /// <summary>Assentos ocupados em mesas públicas (humanos + bots): é o que o lobby mostra, para não revelar bots (04 A2.1; 03 §3.12.7).</summary>
    public int CountSeated(string tier) => _tables.Values.Where(t => !t.IsPrivate && t.Tier == tier).Sum(t => t.Humans + t.Bots);
    public int CountHumans(string tier) => _tables.Values.Where(t => !t.IsPrivate && t.Tier == tier).Sum(t => t.Humans);

    public int CountBots(string tier) => _tables.Values.Where(t => !t.IsPrivate && t.Tier == tier).Sum(t => t.Bots);

    // ------------------------------------------------ escrita (só o Matchmaker)

    internal void AddTable(string tableId, string tier, TableActor actor, bool isPrivate = false) =>
        _tables[tableId] = new RegisteredTable(tableId, tier, actor, [.. new RegisteredSeat?[HandRules.SeatCount]]) { IsPrivate = isPrivate };

    internal void RemoveTable(string tableId)
    {
        if (!_tables.TryRemove(tableId, out var t)) return;
        foreach (var s in t.Seats)
            if (s?.UserId is { } user && _byUser.TryGetValue(user, out var a) && a.TableId == tableId)
                _byUser.TryRemove(user, out _);
    }

    internal void SetSeat(string tableId, RegisteredSeat seat)
    {
        var t = _tables[tableId];
        _tables[tableId] = t with { Seats = t.Seats.SetItem(seat.Seat, seat) };
        if (seat is { IsBot: false, UserId: { } user })
            _byUser[user] = new SeatAssignment(user, seat.DisplayName ?? "", tableId, t.Tier, seat.Seat, seat.PlayerId);
    }

    /// <summary>O usuário saiu (cash-out feito): deixa de contar como sentado, mesmo antes de o assento ficar livre.</summary>
    /// <remarks>Compara mesa e assento: quem saiu e voltou à mesma mesa noutro assento (o antigo ainda <c>Leaving</c>) continua sentado.</remarks>
    internal void Unassign(string userId, string tableId, int seat)
    {
        if (_byUser.TryGetValue(userId, out var a) && a.TableId == tableId && a.Seat == seat)
            _byUser.TryRemove(a.UserId, out _);
    }

    internal void ClearSeat(string tableId, int seat)
    {
        if (!_tables.TryGetValue(tableId, out var t) || t.Seats[seat] is not { } s) return;
        _tables[tableId] = t with { Seats = t.Seats.SetItem(seat, null) };
        if (s.UserId is { } user) Unassign(user, tableId, seat);
    }
}
