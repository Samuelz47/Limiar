using System.Collections.Concurrent;
using System.Collections.Immutable;
using Limiar.Server.Auth;

namespace Limiar.Server.Projections;

/// <summary>
/// Nome que cada ocupante mostra na mesa (03 §3.5 <c>displayName</c>, D-178), definido antes de ele sentar. Humano: o nome da
/// conta. Bot: sorteado do mesmo gerador (<see cref="DisplayNames"/>) a cada vez que senta, sem ligação entre mesas. O nome não
/// muda até o assento ficar livre e não se repete na mesa: quem chega com um nome em uso ganha outro número, <b>seja de quem
/// for</b> o nome em uso, para a troca não dizer quem é bot (04 A2.1).
/// <para>
/// A escrita é só do <c>Matchmaker</c> (actor único, então conferir e gravar não têm corrida); a leitura é da thread da mesa, em
/// memória e sem bloqueio. A chave é o id interno do assento, novo a cada vez que alguém senta.
/// </para>
/// </summary>
public sealed class SeatNames
{
    private readonly ConcurrentDictionary<string, ImmutableDictionary<string, string>> _tables = new(StringComparer.Ordinal);
    private readonly Func<string> _draw;

    public SeatNames() : this(DisplayNames.Generate) { }

    /// <summary>Só para testes: troca o sorteio.</summary>
    internal SeatNames(Func<string> draw) => _draw = draw;

    public string? Find(string tableId, string playerId) =>
        _tables.TryGetValue(tableId, out var names) ? names.GetValueOrDefault(playerId) : null;

    /// <summary>
    /// Define o nome do ocupante. <paramref name="accountName"/> <c>null</c> = bot. Nome de conta que não é do gerador (token de
    /// dev ou de tester, claim ausente) não vai para a mesa: distinguiria o humano dos bots e pode levar um pedaço do
    /// <c>userId</c>; entra um sorteado no lugar.
    /// </summary>
    internal string Assign(string tableId, string playerId, string? accountName)
    {
        var names = _tables.GetValueOrDefault(tableId, ImmutableDictionary<string, string>.Empty);
        var own = DisplayNames.IsGenerated(accountName) ? accountName : null;
        var name = own ?? _draw();
        while (names.ContainsValue(name)) // ≤ 6 nomes por mesa e 900 números por par: termina
            name = own is null ? _draw() : DisplayNames.WithNewNumber(own);
        _tables[tableId] = names.SetItem(playerId, name);
        return name;
    }

    /// <summary>O assento ficou livre, ou a mesa recusou a entrada.</summary>
    internal void Release(string tableId, string playerId)
    {
        if (_tables.TryGetValue(tableId, out var names)) _tables[tableId] = names.Remove(playerId);
    }

    internal void RemoveTable(string tableId) => _tables.TryRemove(tableId, out _);
}
