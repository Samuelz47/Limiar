using Limiar.Contracts;
using Limiar.Contracts.Private;
using Limiar.Engine.Table;

namespace Limiar.Server.Hubs;

/// <summary>
/// Porta do <see cref="TableHub"/> para mesas e matchmaking (D-023). O hub só traduz mensagem ↔ comando
/// (AGENTS.md regra 1): toda regra de jogo, saldo e assento fica atrás desta interface. A implementação real
/// sobre <c>Matchmaker</c>/<c>TableRegistry</c> é da M2-T6; os testes do hub usam um fake.
/// </summary>
/// <remarks>
/// Contrato para quem implementar:
/// <list type="bullet">
/// <item>Toda chamada é thread-safe: conexões diferentes do mesmo usuário podem chamar em paralelo.</item>
/// <item>O hub já garante identidade (<c>userId</c> do JWT), que o <c>tableId</c> do comando é o da mesa onde o
/// usuário está sentado (04 A1, regra 2), rate limit e idempotência por <c>commandId</c>. O gateway não repete
/// essas checagens, mas decide todo o resto (fase, turno, saldo, assento).</item>
/// <item>Erros voltam como <see cref="GatewayResult"/> com um código de <see cref="ErrorCodes"/>; exceção só para
/// falha inesperada (o cliente recebe erro genérico e o <c>commandId</c> pode ser repetido).</item>
/// </list>
/// </remarks>
public interface ITableGateway
{
    /// <summary>Mesa/assento onde <paramref name="userId"/> está sentado agora, ou <c>null</c>.</summary>
    ValueTask<SeatLocation?> FindSeatAsync(string userId, CancellationToken cancellationToken);

    /// <summary>
    /// Envia um comando de jogador à mesa de <paramref name="seat"/> (<see cref="LeaveTable"/>, <see cref="SetLeaveAfterHand"/>,
    /// <see cref="LeaveSettledHand"/>, <see cref="Rebuy"/> ou <see cref="PlayHand"/> com <c>ChooseReveal</c>/<c>PlaceBet</c>/<c>HitOrStay</c>), com o assento já
    /// preenchido pelo hub a partir de <paramref name="seat"/> (nunca do payload, 04 A1 regra 5). O <see cref="PlayHand"/>
    /// vem montado de <c>Tables/ClientHandCommands</c> (o hub não vê o comando do motor, 04 A2.2 item 3).
    /// </summary>
    /// <param name="commandId">
    /// <c>commandId</c> do comando (já conferido pelo hub: não vazio). A recompra leva a chave dela até o ledger
    /// (<c>rebuy:{userId}:{commandId:D}</c>, 03 §5 regra 5, C1 da M4-T18): a repetição depois da janela de 60 s do hub, ou
    /// depois de reconectar, devolve o desfecho gravado sem débito novo.
    /// </param>
    /// <param name="handId">
    /// <c>handId</c> do comando, para <c>PlayHand</c>; <c>null</c> nos demais. Se não for a mão atual da mesa, o
    /// gateway devolve <see cref="ErrorCodes.StaleTurn"/> sem efeito (04 A1, regra 3).
    /// </param>
    /// <remarks>
    /// <see cref="Rebuy"/> movimenta carteira: debitar/estornar pelo ledger é responsabilidade da implementação
    /// (M2-T6/M4), assim como o cash-out de <see cref="LeaveTable"/>. Use <see cref="GatewayResult.FromTable"/>
    /// para converter o <see cref="TableResult"/> da mesa.
    /// </remarks>
    Task<GatewayResult> SubmitAsync(SeatLocation seat, TableCommand command, Guid commandId, Guid? handId, CancellationToken cancellationToken);

    /// <summary>Entra na fila da sala <paramref name="tier"/> (03 §4). Assento, saldo e buy-in são validados aqui.</summary>
    Task<GatewayResult> JoinMatchmakingAsync(PlayerContext player, string tier, long buyIn, CancellationToken cancellationToken);

    /// <summary>Sai da fila de matchmaking.</summary>
    Task<GatewayResult> CancelMatchmakingAsync(PlayerContext player, CancellationToken cancellationToken);

    /// <summary>
    /// <c>TableSnapshot</c> projetado para o dono de <paramref name="seat"/> (ack do <c>Resync</c>, 03 §3.3), ou
    /// <c>null</c> se o assento não existe mais. Deve ser consistente com a sequência de eventos já enviada
    /// (ler pela fila da mesa, <c>TableActor.InvokeFromClientAsync</c>).
    /// </summary>
    /// <exception cref="Tables.TableBusyException">Pedidos de clientes demais na fila da mesa (P-03 b): o hub responde
    /// <c>RATE_LIMITED</c>, e não <c>NOT_SEATED</c>, que faria o app esquecer a mesa.</exception>
    Task<EventEnvelope<TableSnapshotPayload>?> GetSnapshotAsync(SeatLocation seat, CancellationToken cancellationToken);
}

/// <summary>Onde o usuário está sentado. <c>PlayerId</c> é o id público opaco por mesa (03 §3.5), ≠ <c>userId</c>.</summary>
public sealed record SeatLocation(string TableId, int Seat, string PlayerId);

/// <summary>Quem está pedindo matchmaking (dados para anti-abuso: 04, colusão/farming).</summary>
/// <param name="UserId">Do claim <c>sub</c> do JWT.</param>
/// <param name="DisplayName">Do claim <c>name</c>, se houver.</param>
/// <param name="DeviceHash">Do claim <see cref="HubClaims.DeviceHash"/>, se houver (auth guest, M4).</param>
/// <param name="RemoteIp">IP remoto da conexão (atrás do proxy, depende de ForwardedHeaders no <c>Program</c>).</param>
/// <param name="SignupDeviceHash">Do claim <see cref="HubClaims.SignupDeviceHash"/>: o aparelho do cadastro (03 §3.8.5).</param>
public sealed record PlayerContext(string UserId, string? DisplayName, string? DeviceHash, string? RemoteIp, string? SignupDeviceHash = null);

/// <summary>
/// Resultado de uma operação do gateway: sucesso (com <c>stateVersion</c> quando há mesa) ou código de erro, com o
/// <c>error.reason</c> (<see cref="ErrorReasons"/>) quando houver.
/// </summary>
public sealed record GatewayResult(string? ErrorCode, long? StateVersion, string? Reason = null)
{
    public bool Ok => ErrorCode is null;

    public static GatewayResult Success(long? stateVersion = null) => new(null, stateVersion);

    public static GatewayResult Fail(string errorCode, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        return new GatewayResult(errorCode, null, reason);
    }

    /// <summary>
    /// Converte o resultado da mesa: sucesso → <paramref name="stateVersion"/> (versão do último evento do lote,
    /// ou a atual se não houve evento); erro → <see cref="TableResult.Code"/> (03 §3.4).
    /// </summary>
    public static GatewayResult FromTable(TableResult result, long stateVersion)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Ok ? Success(stateVersion) : Fail(result.Code!);
    }
}

/// <summary>Claims lidas pelo hub.</summary>
public static class HubClaims
{
    /// <summary>Identidade (04 A1, regra 1).</summary>
    public const string UserId = "sub";
    public const string DisplayName = "name";
    /// <summary>Hash do aparelho da sessão (auth guest). Ausente no token de tester e no <c>/dev/token</c>.</summary>
    public const string DeviceHash = "device_hash";
    /// <summary>Hash do aparelho do cadastro (03 §3.8.5).</summary>
    public const string SignupDeviceHash = "signup_device_hash";
}
