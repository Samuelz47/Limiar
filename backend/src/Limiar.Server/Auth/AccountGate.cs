using System.Collections.Concurrent;
using System.Collections.Frozen;
using Limiar.Persistence;
using Limiar.Server.Hubs;

namespace Limiar.Server.Auth;

/// <summary>
/// Contas cujo JWT ainda não vencido é recusado com <c>401</c>, no REST e no hub (03 §3.8.6; P-566 a): suspensas, saindo e
/// excluídas há pouco. Só memória: a verdade é <c>users.status</c>, lida pelo <see cref="AccountGateService"/>.
/// </summary>
public sealed class AccountGate(TimeProvider time)
{
    /// <summary>Mais que a vida de um JWT de acesso (15 min) com a folga do relógio.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _marked = new();
    private FrozenSet<Guid> _fromDatabase = [];

    public bool IsBlocked(string? userId) =>
        Guid.TryParse(userId, out var id) && (_marked.ContainsKey(id) || Volatile.Read(ref _fromDatabase).Contains(id));

    /// <summary>
    /// Marcada agora por este processo. Fica à parte da lista do banco: uma leitura que começou antes da marcação não a apaga.
    /// </summary>
    public void Block(Guid userId) => _marked[userId] = time.GetUtcNow();

    /// <summary>A lista do banco. Devolve as que não estavam bloqueadas: as conexões delas têm de cair.</summary>
    public IReadOnlyList<Guid> Replace(IReadOnlyCollection<Guid> blocked)
    {
        var before = Volatile.Read(ref _fromDatabase);
        Volatile.Write(ref _fromDatabase, blocked.ToFrozenSet());
        foreach (var (id, at) in _marked)
            if (time.GetUtcNow() - at > Window) _marked.TryRemove(id, out _);
        return [.. blocked.Where(id => !before.Contains(id))];
    }
}

/// <summary>
/// Mantém o <see cref="AccountGate"/> igual ao banco. Lê uma vez antes de a api aceitar conexões (depois do crash recovery) e
/// a cada <see cref="Interval"/>: a suspensão é um SQL do <c>limiar_owner</c>, fora da api, e este é o tempo que ela leva para
/// cortar o acesso em uso (P-566 a; antes, até 15 min 30 s). Banco sem resposta: vale a última lista.
/// </summary>
public sealed partial class AccountGateService(
    PgAccountStore store, AccountGate gate, ConnectionRegistry connections, TimeProvider time, ILogger<AccountGateService> log)
    : BackgroundService, IHostedLifecycleService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    /// <summary>Falha aqui derruba a partida: sem a lista, um JWT de conta excluída voltaria a valer depois do reinício.</summary>
    public async Task StartingAsync(CancellationToken cancellationToken) => await RefreshAsync(cancellationToken);

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        foreach (var user in gate.Replace(await store.ListBlockedAsync(AccountGate.Window, ct)))
            connections.Drop(user.ToString("D"));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(Interval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await RefreshAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { RefreshFailed(log, ex); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 4701, EventName = "AccountGateRefreshFailed", Level = LogLevel.Warning,
        Message = "Contas bloqueadas: leitura falhou; vale a lista anterior e a próxima tentativa é em 15 s")]
    private static partial void RefreshFailed(ILogger logger, Exception ex);
}
