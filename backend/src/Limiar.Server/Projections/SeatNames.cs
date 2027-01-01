using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Limiar.Server.Auth;

namespace Limiar.Server.Projections;

/// <summary>
/// Nome que cada ocupante mostra na mesa (03 §3.5 <c>displayName</c>, D-178), definido antes de ele sentar. Humano: o nome da
/// conta. Bot: sorteado, a cada vez que senta, de um elenco fixo de nomes do mesmo gerador (<see cref="DisplayNames"/>). O nome não
/// muda até o assento ficar livre e não se repete na mesa: quem chega com um nome em uso ganha outro número, <b>seja de quem
/// for</b> o nome em uso, para a troca não dizer quem é bot (04 A2.1).
/// <para>
/// <b>Elenco dos bots</b> (SEC-R226-01): o nome de um humano reaparece entre mesas; se o de bot nunca reaparecesse, ver um nome
/// pela 2ª vez provaria que é humano. O elenco sai do segredo do servidor, então é o mesmo depois de reiniciar, e um nome dele
/// nunca está em duas mesas ao mesmo tempo. O nome não identifica um bot: perfil e buy-in são sorteados à parte.
/// </para>
/// <para>
/// A escrita é só do <c>Matchmaker</c> (actor único, então conferir e gravar não têm corrida); a leitura é da thread da mesa, em
/// memória e sem bloqueio. A chave é o id interno do assento, novo a cada vez que alguém senta.
/// </para>
/// </summary>
public sealed class SeatNames
{
    private readonly ConcurrentDictionary<string, ImmutableDictionary<string, string>> _tables = new(StringComparer.Ordinal);
    public const int RosterSize = 300;

    private readonly ImmutableArray<string> _roster;
    private readonly Func<string> _draw;

    /// <param name="secret">Segredo do servidor (o do <see cref="OpaquePlayerDirectory"/>): define o elenco dos bots.</param>
    public SeatNames(byte[] secret) : this(BotRoster(secret), DisplayNames.Generate) { }

    /// <summary>Só para testes: troca o elenco e o sorteio de fora dele.</summary>
    internal SeatNames(ImmutableArray<string> roster, Func<string> draw) => (_roster, _draw) = (roster, draw);

    internal static ImmutableArray<string> BotRoster(byte[] secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length < 32)
            throw new ArgumentException("O segredo do elenco precisa de ≥ 32 bytes.", nameof(secret));
        // O rótulo não colide com a entrada do playerId opaco, que começa pelo tamanho do id da mesa.
        return [.. Enumerable.Range(0, int.MaxValue)
            .Select(i => DisplayNames.FromHash(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes($"bot-roster|{i}"))))
            .Distinct(StringComparer.Ordinal)
            .Take(RosterSize)];
    }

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
        var name = own ?? DrawUnused(fromRoster: accountName is null);
        while (names.ContainsValue(name)) // ≤ 6 nomes por mesa e 900 números por par: termina
            name = DisplayNames.WithNewNumber(name);
        _tables[tableId] = names.SetItem(playerId, name);
        return name;
    }

    /// <summary>
    /// Nome na mesa privada (03 §3.12.6, C8): caminho próprio, sem tocar no público (<see cref="DisplayNames"/>). Humano
    /// usa o nick já desempatado (<see cref="ResolvePrivateHumanNames"/>); bot usa um apelido do elenco privado.
    /// </summary>
    internal string AssignPrivate(string tableId, string playerId, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var names = _tables.GetValueOrDefault(tableId, ImmutableDictionary<string, string>.Empty);
        _tables[tableId] = names.SetItem(playerId, name);
        return name;
    }

    /// <summary>
    /// Desempata nicks repetidos na ordem da sala (03 §3.12.6, SEC-S1-184, PRV-21): o segundo ganha <c>_2</c>, o terceiro
    /// <c>_3</c>, pulando sufixos já usados por outro humano da mesa. Os nomes devolvidos entram no filtro dos bots.
    /// </summary>
    internal static string[] ResolvePrivateHumanNames(IReadOnlyList<string> nicknames)
    {
        ArgumentNullException.ThrowIfNull(nicknames);
        var resolved = new string[nicknames.Count];
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allOriginals = new HashSet<string>(nicknames, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < nicknames.Count; i++)
        {
            var baseName = nicknames[i];
            if (taken.Add(baseName))
            {
                resolved[i] = baseName;
                continue;
            }
            var suffix = 2;
            string candidate;
            do
            {
                candidate = $"{baseName}_{suffix++}";
            }
            while (taken.Contains(candidate) || allOriginals.Contains(candidate));
            taken.Add(candidate);
            resolved[i] = candidate;
        }
        return resolved;
    }

    /// <summary>
    /// Nome que não está em uso em <b>nenhuma</b> mesa (o mesmo nome em duas mesas ao mesmo tempo denunciaria o bot). Elenco
    /// esgotado: sorteio do gerador.
    /// </summary>
    private string DrawUnused(bool fromRoster)
    {
        var used = _tables.Values.SelectMany(t => t.Values).ToHashSet(StringComparer.Ordinal);
        if (fromRoster && _roster.Where(n => !used.Contains(n)).ToArray() is { Length: > 0 } free)
            return free[RandomNumberGenerator.GetInt32(free.Length)];
        string name;
        do name = _draw(); while (used.Contains(name));
        return name;
    }

    /// <summary>O assento ficou livre, ou a mesa recusou a entrada.</summary>
    internal void Release(string tableId, string playerId)
    {
        if (_tables.TryGetValue(tableId, out var names)) _tables[tableId] = names.Remove(playerId);
    }

    internal void RemoveTable(string tableId) => _tables.TryRemove(tableId, out _);
}
