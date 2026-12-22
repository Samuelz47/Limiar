using System.Collections.Concurrent;
using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;

namespace Limiar.Server.Tables;

/// <summary>A fila da mesa já tem mensagens de cliente demais (P-03 b): o pedido foi recusado, sem efeito (<c>RATE_LIMITED</c>).</summary>
public sealed class TableBusyException() : Exception("A mesa tem pedidos de clientes demais na fila.");

/// <summary>
/// Teto do que vem do <b>cliente</b> na fila da mesa (P-03 b, SEC-T12-03): comandos de jogo, inscrição da conexão e snapshot.
/// A fila continua sem limite para as mensagens internas (timers, drain, troca de bot, saída, recompra e entrada pelo
/// Matchmaker), que nunca são recusadas nem descartadas: um <c>BoundedChannel</c> não distingue as duas.
/// <list type="bullet">
/// <item><b>Por jogador</b> (<see cref="TableActorServices.ClientInboxPerPlayer"/>): quem inunda gasta só as próprias vagas.
/// Uma conexão tem no máximo 1 comando em voo, então só passa disso quem reconecta em laço com a mesa atrasada.</item>
/// <item><b>Por mesa</b> (<see cref="TableActorServices.ClientInboxPerTable"/>): a soma, com folga para as 6 cadeiras cheias.</item>
/// </list>
/// A vaga é devolvida quando a mesa tira a mensagem da fila. O dicionário só tem quem tem mensagem pendente.
/// </summary>
public sealed partial class TableActor
{
    private const long BusyLogIntervalMs = 60_000;

    // Escrito por quem enfileira (qualquer thread) e pela mesa ao tirar da fila: contadores atômicos, sem lock (DoD M2-T3).
    private readonly ConcurrentDictionary<string, int> _clientPending = new(StringComparer.Ordinal);
    private int _clientTotal;
    private long _nextBusyLogMs = long.MinValue;

    /// <summary>Mensagens de clientes na fila agora (testes e diagnóstico).</summary>
    public int ClientPending => Volatile.Read(ref _clientTotal);

    /// <summary>
    /// Intenção de jogo vinda do hub (<see cref="ChooseReveal"/>, <see cref="PlaceBet"/> ou <see cref="HitOrStay"/>), contada
    /// no teto de <paramref name="playerId"/>. Acima do teto: <see cref="TableBusyException"/>, e a mesa nunca a vê.
    /// </summary>
    public Task<TableResult> SubmitFromClientAsync(string playerId, TableCommand command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        if (command is not PlayHand { Command: ChooseReveal or PlaceBet or HitOrStay })
            throw new ArgumentException($"{Describe(command)} não vem do cliente direto para a mesa.", nameof(command));
        var reply = new TaskCompletionSource<TableResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        return EnqueueFromClient(playerId, new CommandMessage(command, null, reply), reply.Task);
    }

    /// <summary><see cref="InvokeAsync{T}"/> pedido por um cliente (inscrição, snapshot), contado no teto dele.</summary>
    public Task<T> InvokeFromClientAsync<T>(string playerId, Func<TableActorState, T> read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        ArgumentNullException.ThrowIfNull(read);
        var (message, reply) = Invocation(read);
        return EnqueueFromClient(playerId, message, reply);
    }

    private Task<T> EnqueueFromClient<T>(string playerId, TableMessage message, Task<T> reply)
    {
        if (!TryReserveClient(playerId)) return Task.FromException<T>(new TableBusyException());
        if (_inbox.Writer.TryWrite(message with { ClientKey = playerId })) return reply;
        ReleaseClient(playerId);
        return Task.FromException<T>(Closed());
    }

    /// <summary>Soma primeiro e desfaz se passou: sob disputa pode recusar um pedido na borda, nunca aceitar acima do teto.</summary>
    private bool TryReserveClient(string playerId)
    {
        var mine = _clientPending.AddOrUpdate(playerId, 1, static (_, n) => n + 1);
        var total = Interlocked.Increment(ref _clientTotal);
        if (mine <= _services.ClientInboxPerPlayer && total <= _services.ClientInboxPerTable)
            return true;
        ReleaseClient(playerId);

        // O volume é do cliente: no máximo 1 linha por minuto e por mesa.
        var now = _services.Clock.NowMs;
        var next = Volatile.Read(ref _nextBusyLogMs);
        if (now >= next && Interlocked.CompareExchange(ref _nextBusyLogMs, now + BusyLogIntervalMs, next) == next)
            _services.Log.LogWarning("Mesa {TableId}: teto de pedidos de clientes na fila atingido ({Pending} pendentes); recusando",
                TableId, total - 1);
        return false;
    }

    private void ReleaseClient(string playerId)
    {
        Interlocked.Decrement(ref _clientTotal);
        while (_clientPending.TryGetValue(playerId, out var n))
        {
            var done = n == 1
                ? _clientPending.TryRemove(new KeyValuePair<string, int>(playerId, 1)) // só quem tem pendência fica guardado
                : _clientPending.TryUpdate(playerId, n - 1, n);
            if (done) return;
        }
    }
}
