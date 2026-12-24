using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Limiar.Persistence;

namespace Limiar.Server.Auth;

/// <summary>A troca que um conflito de vínculo permite (03 §3.8.3): da conta em uso para a salva naquele perfil.</summary>
public sealed record SwitchTicket(Guid From, Guid To, StoreIdentity Store, DateTimeOffset ExpiresAt);

/// <summary>
/// Tickets de <c>POST /api/auth/switch</c>: 32 bytes do CSPRNG, 5 min, um uso, só em memória (o dicionário guarda o SHA-256). Um por
/// conta em uso: outro conflito dela troca o anterior.
/// </summary>
public sealed class SwitchTickets(TimeProvider time)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(5);
    private const string Prefix = "k_";

    private readonly ConcurrentDictionary<string, SwitchTicket> _open = new(StringComparer.Ordinal);

    public (string Text, DateTimeOffset ExpiresAt) Issue(Guid from, Guid to, StoreIdentity store)
    {
        var now = time.GetUtcNow();
        foreach (var (key, old) in _open)
            if (old.ExpiresAt <= now || old.From == from) _open.TryRemove(key, out _);
        var text = Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _open[Key(text)] = new SwitchTicket(from, to, store, now + Life);
        return (text, now + Life);
    }

    /// <summary>
    /// Tira o ticket de circulação, se for desta conta e ainda valer. Dois pedidos com o mesmo ticket: só um o recebe. Quem recebe
    /// e não troca de conta o devolve com <see cref="Return"/>.
    /// </summary>
    public SwitchTicket? Take(string? text, Guid from)
    {
        if (text is not { Length: 45 }) return null;
        var key = Key(text);
        if (!_open.TryGetValue(key, out var ticket) || ticket.From != from) return null;
        return _open.TryRemove(key, out ticket) && ticket.ExpiresAt > time.GetUtcNow() ? ticket : null;
    }

    public void Return(string text, SwitchTicket ticket) => _open[Key(text)] = ticket;

    private static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
