using System.Security.Cryptography;
using System.Text;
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
    private static partial void TableMismatchCore(ILogger logger, string method, string userId, string requestedTableId, string? seatedTableId);

    /// <summary>4101 com o <c>tableId</c> do cliente saneado (<see cref="ClientValue"/>, SEC-T12-04).</summary>
    public static void TableMismatch(ILogger logger, string method, string userId, string requestedTableId, string? seatedTableId) =>
        TableMismatchCore(logger, method, userId, ClientValue(requestedTableId), seatedTableId);

    /// <summary>Tamanho máximo de um valor vindo do cliente gravado literalmente no log.</summary>
    public const int MaxClientValueLength = 64;

    /// <summary>
    /// Valor vindo do cliente pronto para log (SEC-T12-04): curto (≤ <see cref="MaxClientValueLength"/>) e só com
    /// <c>[A-Za-z0-9_-]</c> sai como está; senão vira <c>sha256:&lt;16 hex&gt;(len=N)</c> — tamanho fixo, sem quebra
    /// de linha nem caractere de controle, e ainda correlacionável entre linhas.
    /// </summary>
    public static string ClientValue(string? value)
    {
        if (value is null) return "(null)";
        if (value.Length <= MaxClientValueLength && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            return value;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return $"sha256:{Convert.ToHexStringLower(hash.AsSpan(0, 8))}(len={value.Length})";
    }

    [LoggerMessage(EventId = 4102, EventName = "SecurityRateLimitDisconnect", Level = LogLevel.Warning,
        Message = "Segurança: {UserId} excedeu o rate limit repetidamente; conexão {ConnectionId} fechada")]
    public static partial void RateLimitDisconnect(ILogger logger, string userId, string connectionId);

    [LoggerMessage(EventId = 4103, EventName = "ClientOutdated", Level = LogLevel.Information,
        Message = "Cliente de {UserId} com pv={ProtocolVersion} abaixo do mínimo {MinProtocolVersion}; conexão fechada")]
    public static partial void ClientOutdated(ILogger logger, string userId, int protocolVersion, int minProtocolVersion);

    [LoggerMessage(EventId = 4104, EventName = "UnknownErrorCode", Level = LogLevel.Error,
        Message = "Gateway devolveu código de erro fora de 03 §3.4: {Code}; enviado como WRONG_PHASE")]
    public static partial void UnknownErrorCode(ILogger logger, string code);

    // SEC-T12-04: Debug (não Information) — o volume é do cliente; o abuso aparece no 4102 via rate limit.
    [LoggerMessage(EventId = 4105, EventName = "InvalidCommand", Level = LogLevel.Debug,
        Message = "Comando {Method} de {UserId} recusado na validação: {Reason}")]
    public static partial void InvalidCommand(ILogger logger, string method, string userId, string reason);

    [LoggerMessage(EventId = 4106, EventName = "ReplacedConnectionCommand", Level = LogLevel.Debug,
        Message = "Comando {Method} de {UserId} na conexão substituída {ConnectionId}; recusado e conexão fechada")]
    public static partial void ReplacedConnectionCommand(ILogger logger, string method, string userId, string connectionId);

    // P-03: no máximo 1 linha por minuto e por chave (KeyedRateLimiter); o IP não vai para o log.
    [LoggerMessage(EventId = 4109, EventName = "SecurityConnectRateLimited", Level = LogLevel.Warning,
        Message = "Segurança: conexões demais por minuto ({Scope}); a de {UserId} foi recusada com 429")]
    public static partial void ConnectRateLimited(ILogger logger, string userId, string scope);

    // SEC-H40-01: erro real do hub (não HubException), numa categoria Limiar.* — a do SignalR fica em Critical.
    [LoggerMessage(EventId = 4107, EventName = "UnexpectedHubMethodError", Level = LogLevel.Error,
        Message = "Erro inesperado no método {Method} do hub: {ExceptionType}")]
    public static partial void UnexpectedHubMethodError(ILogger logger, string method, string exceptionType, Exception exception);

    [LoggerMessage(EventId = 4108, EventName = "UnexpectedHubLifetimeError", Level = LogLevel.Error,
        Message = "Erro inesperado em {Hook} do hub: {ExceptionType}")]
    public static partial void UnexpectedHubLifetimeError(ILogger logger, string hook, string exceptionType, Exception exception);
}
