using Microsoft.Extensions.Logging;

namespace Limiar.Server.Hubs;

/// <summary>
/// Logs do hub. Os de segurança (faixa 4100–4199, categoria <c>Limiar.Server.Hubs.TableHub</c>) são o "log de
/// suspeito" de 04 A1 e alimentam as heurísticas de abuso; nunca levam token, carta ou payload bruto.
/// </summary>
internal static partial class HubLog
{
    public static readonly EventId TableMismatchId = new(4101, "SecurityTableMismatch");
    public static readonly EventId RateLimitDisconnectId = new(4102, "SecurityRateLimitDisconnect");

    [LoggerMessage(EventId = 4101, EventName = "SecurityTableMismatch", Level = LogLevel.Warning,
        Message = "Segurança: comando {Method} de {UserId} para a mesa {RequestedTableId}, mas o assento atual é {SeatedTableId}")]
    public static partial void TableMismatch(ILogger logger, string method, string userId, string requestedTableId, string? seatedTableId);

    [LoggerMessage(EventId = 4102, EventName = "SecurityRateLimitDisconnect", Level = LogLevel.Warning,
        Message = "Segurança: {UserId} excedeu o rate limit repetidamente; conexão {ConnectionId} fechada")]
    public static partial void RateLimitDisconnect(ILogger logger, string userId, string connectionId);

    [LoggerMessage(EventId = 4103, EventName = "ClientOutdated", Level = LogLevel.Information,
        Message = "Cliente de {UserId} com pv={ProtocolVersion} abaixo do mínimo {MinProtocolVersion}; conexão fechada")]
    public static partial void ClientOutdated(ILogger logger, string userId, int protocolVersion, int minProtocolVersion);

    [LoggerMessage(EventId = 4104, EventName = "UnknownErrorCode", Level = LogLevel.Error,
        Message = "Gateway devolveu código de erro fora de 03 §3.4: {Code}; enviado como WRONG_PHASE")]
    public static partial void UnknownErrorCode(ILogger logger, string code);

    [LoggerMessage(EventId = 4105, EventName = "InvalidCommand", Level = LogLevel.Information,
        Message = "Comando {Method} de {UserId} recusado na validação: {Reason}")]
    public static partial void InvalidCommand(ILogger logger, string method, string userId, string reason);
}
