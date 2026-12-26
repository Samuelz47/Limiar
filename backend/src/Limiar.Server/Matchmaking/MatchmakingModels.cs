using Limiar.Engine.Table;
using Limiar.Server.Tables;

namespace Limiar.Server.Matchmaking;

/// <summary>
/// Quem pede para jogar (mesmos campos do <c>PlayerContext</c> da porta <c>ITableGateway</c> do hub, M2-T5).
/// <c>DeviceHash</c> = aparelho da sessão, <c>SignupDeviceHash</c> = o do cadastro (03 §3.8.5) e <c>RemoteIp</c> = IP remoto da
/// conexão: usados só para não sentar contas do mesmo aparelho/rede juntas (03 §4 passo 2). Nunca saem do servidor.
/// </summary>
public sealed record MatchmakingPlayer(string UserId, string DisplayName, string? DeviceHash, string? RemoteIp, string? SignupDeviceHash = null)
{
    /// <summary>Os conjuntos {cadastro, sessão} dos dois se cruzam (SEC-R222-03)?</summary>
    public bool SharesDeviceWith(MatchmakingPlayer other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Has(other.DeviceHash) || Has(other.SignupDeviceHash);
        bool Has(string? device) => device is not null
            && (string.Equals(device, DeviceHash, StringComparison.Ordinal) || string.Equals(device, SignupDeviceHash, StringComparison.Ordinal));
    }
}

/// <summary>
/// <c>JoinMatchmaking</c> (03 §3.3). Sem chave do cliente (P-136, D-074, SEC-FX-03): a chave do buy-in no ledger é só do
/// servidor, <c>buyin:{mesa}:{assento}:{nonce}</c>, com nonce novo a cada pedido. Repassar o <c>commandId</c> ao buy-in
/// exige nova revisão do Security.
/// </summary>
public sealed record JoinRequest(MatchmakingPlayer Player, string Tier, long BuyIn);

public enum JoinStatus
{
    /// <summary>Sentado agora (buy-in feito). O assento está em <see cref="JoinResult.Seat"/>.</summary>
    Seated,

    /// <summary>
    /// Na fila do tier esperando um bot sair no próximo <c>HandCleanup</c> (03 §4 passo 5). O resultado chega
    /// depois por <see cref="IMatchmakingListener"/> (<c>OnSeated</c> ou <c>OnQueueFailed</c>).
    /// </summary>
    Queued,

    Rejected,
}

/// <summary>
/// Resposta de <see cref="Matchmaker.JoinAsync"/>. <c>ErrorCode</c> vem de <c>Limiar.Contracts.ErrorCodes</c>;
/// <c>StateVersion</c> é a versão da mesa logo depois de sentar (para o <c>CommandAck</c>, 03 §3.3).
/// </summary>
public sealed record JoinResult(JoinStatus Status, SeatAssignment? Seat, string? ErrorCode, long? StateVersion = null)
{
    public bool Ok => Status != JoinStatus.Rejected;

    public static JoinResult Seated(SeatAssignment seat, long stateVersion) => new(JoinStatus.Seated, seat, null, stateVersion);
    public static JoinResult Queued() => new(JoinStatus.Queued, null, null);
    public static JoinResult Rejected(string code) => new(JoinStatus.Rejected, null, code);
}

/// <summary>
/// Resposta de <c>CancelAsync</c>, <c>LeaveAsync</c> e <c>RebuyAsync</c> (mesmos dados do <c>GatewayResult</c> do hub:
/// <c>ErrorCode</c> nulo = ok; <c>StateVersion</c> da mesa depois do comando, quando houve mesa).
/// </summary>
/// <param name="ErrorCode">Código da recusa, ou nulo.</param>
/// <param name="StateVersion">Versão da mesa.</param>
/// <param name="Reason"><c>error.reason</c> da recusa (<c>Limiar.Contracts.ErrorReasons</c>), se o código sozinho não basta.</param>
public sealed record MatchmakingResult(string? ErrorCode, long? StateVersion = null, string? Reason = null)
{
    public bool Ok => ErrorCode is null;

    public static MatchmakingResult Success(long? stateVersion = null) => new(null, stateVersion);
    public static MatchmakingResult Fail(string code, string? reason = null) => new(code, Reason: reason);
}

/// <summary>
/// Notificações do Matchmaker para a camada de conexão (M2-T6: grupos SignalR, <c>TableSnapshot</c>). Chamadas
/// na thread do Matchmaker: a implementação não pode bloquear nem lançar.
/// </summary>
public interface IMatchmakingListener
{
    /// <summary>O usuário sentou (direto no <c>JoinAsync</c> ou ao sair da fila).</summary>
    void OnSeated(SeatAssignment seat);

    /// <summary>O usuário saiu da mesa (cash-out feito para a carteira).</summary>
    void OnUnseated(SeatAssignment seat, RemovalReason reason, long cashOut);

    /// <summary>Saiu da fila sem sentar (ex.: saldo acabou antes da vaga abrir).</summary>
    void OnQueueFailed(string userId, string errorCode);

    /// <summary>A mesa foi suspensa (04 A7.2, P-151). Chamado uma vez por mesa, antes de ela mandar todos sair.</summary>
    void OnTableSuspended(string tableId) { }
}

/// <summary>Não notifica ninguém.</summary>
public sealed class NullMatchmakingListener : IMatchmakingListener
{
    public static readonly NullMatchmakingListener Instance = new();
    public void OnSeated(SeatAssignment seat) { }
    public void OnUnseated(SeatAssignment seat, RemovalReason reason, long cashOut) { }
    public void OnQueueFailed(string userId, string errorCode) { }
}

/// <summary>Opções do Matchmaker.</summary>
public sealed class MatchmakingOptions
{
    /// <summary>
    /// Exclusão por rede (mesmo IPv4 /24 ou IPv6 /64, 03 §4 passo 2). Ligada em produção; em dev local todos os
    /// clientes vêm do mesmo IP, então o ambiente de dev pode desligar. A exclusão por <c>device_hash</c> vale sempre.
    /// </summary>
    public bool ExcludeSameNetwork { get; set; } = true;

    /// <summary>
    /// Quanto o laço do Matchmaker, que é global, espera uma mesa (P-08, SEC-T8-04). Uma mesa sã responde em microssegundos;
    /// 2 s só passam com ela travada ou o processo sem CPU, e ficam bem abaixo dos 10 s que o app espera por um ack.
    /// </summary>
    public long TableWaitMs { get; set; } = 2_000;
}
