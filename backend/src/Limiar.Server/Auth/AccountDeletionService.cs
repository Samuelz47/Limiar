using System.Threading.Channels;
using Limiar.Persistence;
using Limiar.Server.Hubs;
using Limiar.Server.Matchmaking;
using Limiar.Server.Wallet;

namespace Limiar.Server.Auth;

/// <summary>
/// Exclusão de conta (03 §3.8.6). O passo 1 (marcar) é uma transação no banco; daqui em diante nada depende do pedido nem deste
/// processo: a conta marcada é achada no banco e terminada na partida seguinte. O passo 2 tira a conta da fila e da mesa pelo
/// caminho normal, e o passo 3 só apaga quando não há escrow dela, então nenhuma ficha de mesa fica sem dono.
/// </summary>
public sealed partial class AccountDeletionService(
    PgAccountStore store, AccountGate gate, ConnectionRegistry connections, Matchmaker matchmaker, PgWalletService wallet,
    TimeProvider time, ILogger<AccountDeletionService> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>Com alguém saindo da mesa depois de um pedido recente, o intervalo é este, até <see cref="HurryFor"/>.</summary>
    public static readonly TimeSpan HurryInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HurryFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StuckAfter = TimeSpan.FromHours(24);

    /// <summary>Quanto o pedido do app espera a conta sair da mesa antes de responder <c>deleting</c>.</summary>
    private static readonly TimeSpan RequestWait = TimeSpan.FromSeconds(5);

    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Dictionary<Guid, DateTimeOffset> _alerted = [];

    /// <summary>Pedido pelo app: marca e tenta terminar na hora. <c>null</c> = o refresh não vale; senão, se já foi apagada.</summary>
    public async Task<bool?> RequestAsync(Guid userId, byte[] refreshHash, CancellationToken ct)
    {
        if (await store.RequestDeletionAsync(userId, refreshHash, ct) != AccountStatus.Ok) return null;
        OnMarked(userId);
        try
        {
            // Sem o cancelamento do pedido: marcada, a conta sai de qualquer jeito.
            if (await FinishAsync(userId, CancellationToken.None).WaitAsync(RequestWait, CancellationToken.None)) return true;
        }
        catch (Exception ex) { StepFailed(log, userId, ex); }
        _wake.Writer.TryWrite(true);
        return false;
    }

    /// <summary>Uma rodada: vence os pedidos da web e tenta terminar cada conta marcada. Devolve quantas ficaram pendentes.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        foreach (var user in await store.ListDueDeletionsAsync(ct))
        {
            try // por conta: o erro de uma não segura as outras nem o passo 3 desta rodada (SEC-R240-04)
            {
                if (await store.ExpireDeletionWaitAsync(user, ct)) OnMarked(user);
                else RequestDropped(log, user);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { StepFailed(log, user, ex); }
        }

        var pending = 0;
        var deleting = await store.ListDeletingAsync(ct);
        foreach (var (user, since) in deleting)
        {
            try
            {
                if (await FinishAsync(user, ct)) continue;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { StepFailed(log, user, ex); }
            pending++;
            var now = time.GetUtcNow();
            if (now - since < StuckAfter || (_alerted.TryGetValue(user, out var last) && now - last < StuckAfter)) continue;
            _alerted[user] = now;
            Stuck(log, user, (int)(now - since).TotalHours);
        }
        foreach (var gone in _alerted.Keys.Except(deleting.Select(d => d.User)).ToList()) _alerted.Remove(gone);
        return pending;
    }

    private void OnMarked(Guid userId)
    {
        gate.Block(userId);
        connections.Drop(userId.ToString("D"));
        wallet.Forget(userId);
    }

    /// <summary>
    /// Passos 2 e 3. Repetir não tem efeito a mais: sair da fila e da mesa é o comando do próprio jogador, e quem apaga confere tudo
    /// de novo na transação dela.
    /// </summary>
    private async Task<bool> FinishAsync(Guid userId, CancellationToken ct)
    {
        var user = userId.ToString("D");
        await matchmaker.CancelAsync(user);
        if (matchmaker.Registry.TryGetSeat(user, out _))
        {
            await matchmaker.LeaveAsync(user); // 01 §8: desiste da mão; o que apostou fica no pote
            await matchmaker.SyncAsync();      // o cash-out vem pelos eventos da mesa, na fila do Matchmaker
        }
        else
        {
            await matchmaker.ReturnOrphanEscrowAsync(user); // escrow de mesa de outro processo (P-402)
        }
        if (!await store.FinalizeDeletionAsync(userId, ct)) return false;
        wallet.Forget(userId);
        Deleted(log, userId);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hurryUntil = DateTimeOffset.MinValue;
        try
        {
            while (true)
            {
                var pending = 0;
                try { pending = await RunOnceAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { RoundFailed(log, ex); }

                var wait = pending > 0 && time.GetUtcNow() < hurryUntil ? HurryInterval : Interval;
                using var delay = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var timer = Task.Delay(wait, time, delay.Token);
                if (await Task.WhenAny(timer, _wake.Reader.WaitToReadAsync(delay.Token).AsTask()) != timer)
                {
                    _wake.Reader.TryRead(out _);
                    hurryUntil = time.GetUtcNow() + HurryFor;
                }
                await delay.CancelAsync();
                stoppingToken.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    // Só o id, que é aleatório (03 §3.8.6).
    [LoggerMessage(EventId = 4731, EventName = "AccountDeleted", Level = LogLevel.Information, Message = "Conta {UserId} excluída")]
    private static partial void Deleted(ILogger logger, Guid userId);

    [LoggerMessage(EventId = 4732, EventName = "AccountDeletionStuck", Level = LogLevel.Critical,
        Message = "Conta {UserId} em exclusão há {Hours} h: o escrow dela não sai da mesa. Veja a quarentena e o roteiro do ajuste manual")]
    private static partial void Stuck(ILogger logger, Guid userId, int hours);

    [LoggerMessage(EventId = 4733, EventName = "AccountDeletionStepFailed", Level = LogLevel.Warning,
        Message = "Exclusão da conta {UserId}: tentativa falhou; a próxima rodada repete")]
    private static partial void StepFailed(ILogger logger, Guid userId, Exception ex);

    [LoggerMessage(EventId = 4734, EventName = "AccountDeletionRequestDropped", Level = LogLevel.Information,
        Message = "Exclusão pedida pela web para {UserId} descartada no vencimento: a conta foi usada na espera e o pedido veio sem o código dela")]
    private static partial void RequestDropped(ILogger logger, Guid userId);

    [LoggerMessage(EventId = 4735, EventName = "AccountDeletionRoundFailed", Level = LogLevel.Error, Message = "Exclusão de contas: rodada falhou; a próxima repete")]
    private static partial void RoundFailed(ILogger logger, Exception ex);
}
