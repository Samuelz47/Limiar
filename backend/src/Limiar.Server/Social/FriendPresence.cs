namespace Limiar.Server.Social;

/// <summary>Janela de reconexão da presença entre amigos (03 §3.10.4).</summary>
/// <remarks>O registro do hub mantém a trava durante a remoção da conexão e a leitura da presença.</remarks>
internal sealed class FriendPresence(TimeProvider time, int capacity = 16_384)
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
    private readonly LinkedList<(string UserId, long DisconnectedAt)> _recent = new();
    private readonly Dictionary<string, LinkedListNode<(string UserId, long DisconnectedAt)>> _byUser =
        new(StringComparer.Ordinal);
    private long? _lastEvictedAt;

    internal Lock SyncRoot { get; } = new();

    internal void RememberDisconnect(string userId)
    {
        var now = time.GetTimestamp();
        RemoveExpired(now);

        if (_byUser.Remove(userId, out var previous))
            _recent.Remove(previous);
        else if (_recent.Count == capacity)
        {
            _lastEvictedAt = _recent.First!.Value.DisconnectedAt;
            RemoveOldest();
        }

        _byUser.Add(userId, _recent.AddLast((userId, now)));
    }

    internal bool? ReadGrace(string userId)
    {
        var now = time.GetTimestamp();
        RemoveExpired(now);
        if (_byUser.ContainsKey(userId)) return true;

        // Se o teto descartou uma queda ainda no prazo, uma ausência no cache não prova que a conta está offline.
        return _lastEvictedAt is { } evicted && time.GetElapsedTime(evicted, now) <= Grace ? null : false;
    }

    private void RemoveExpired(long now)
    {
        while (_recent.First is { } first && time.GetElapsedTime(first.Value.DisconnectedAt, now) > Grace)
            RemoveOldest();
    }

    private void RemoveOldest()
    {
        _byUser.Remove(_recent.First!.Value.UserId);
        _recent.RemoveFirst();
    }
}
