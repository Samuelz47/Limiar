using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tables;

/// <summary>
/// Alerta da reação à violação da INV-02 (04 A7.3, M4-T20, D-079): log estruturado com <c>EventId</c> fixo e mensagem
/// começando por <c>ALERTA INV-02</c>. Página o operador: 4401, 4402 e 4404 (<c>Critical</c>). Nada aqui leva carta ou token.
/// <para>
/// Também o alerta da mesa travada (P-362): 4405 (<c>Critical</c>, página o operador pelo mesmo monitor) e 4406 quando ela
/// volta. Não é violação da INV-02, então a mensagem começa por <c>ALERTA MESA TRAVADA</c>.
/// </para>
/// </summary>
public static partial class IntegrityLog
{
    /// <summary>Gatilhos de 04 A7.1.</summary>
    public const string TableInv02 = "INV-02";
    public const string LedgerInv02 = "INV-02-LEDGER";
    public const string CashOutRefused = "CASHOUT-RECUSADO";
    public const string RevertRefused = "ESTORNO-RECUSADO";

    public static readonly EventId ViolationId = new(4401, "IntegrityViolation");
    public static readonly EventId TableSuspendedId = new(4402, "IntegrityTableSuspended");
    public static readonly EventId EscrowRefundId = new(4403, "IntegrityEscrowRefund");
    public static readonly EventId ManualAdjustId = new(4404, "IntegrityManualAdjust");
    public static readonly EventId TableStuckId = new(4405, "TableStuck");
    public static readonly EventId TableUnstuckId = new(4406, "TableUnstuck");

    /// <summary>4401: um gatilho de 04 A7.1 disparou (<paramref name="details"/> leva os números).</summary>
    [LoggerMessage(EventId = 4401, EventName = "IntegrityViolation", Level = LogLevel.Critical,
        Message = "ALERTA INV-02 [{Trigger}] mesa {TableId}: {Details}")]
    public static partial void Violation(ILogger log, string trigger, string tableId, string details);

    /// <summary>4402: mesa suspensa (04 A7.2), uma vez por mesa.</summary>
    [LoggerMessage(EventId = 4402, EventName = "IntegrityTableSuspended", Level = LogLevel.Critical,
        Message = "ALERTA INV-02 [{Trigger}] mesa {TableId} suspensa: sem mão nova, escrow congelado, cash-out pelo escrow (04 A7.2)")]
    public static partial void TableSuspended(ILogger log, string trigger, string tableId);

    /// <summary>4403: cash-out da mesa suspensa pago pelo escrow (valor pago × valor que a mesa decidiu).</summary>
    [LoggerMessage(EventId = 4403, EventName = "IntegrityEscrowRefund", Level = LogLevel.Warning,
        Message = "ALERTA INV-02 mesa {TableId} assento {Seat}: devolução pelo escrow {Key} de {Paid} (a mesa dizia {TableAmount})")]
    public static partial void EscrowRefund(ILogger log, string tableId, int seat, string key, long paid, long tableAmount);

    /// <summary>4404: fichas que a reação não devolve; ajuste manual (<c>admin_adjust</c>).</summary>
    [LoggerMessage(EventId = 4404, EventName = "IntegrityManualAdjust", Level = LogLevel.Critical,
        Message = "ALERTA INV-02 mesa {TableId} assento {Seat}: {Amount} fichas para ajuste manual ({Key}): {Reason}")]
    public static partial void ManualAdjust(ILogger log, string tableId, int seat, string key, long amount, string reason);

    /// <summary>
    /// 4404 da mesa inteira (gatilho 2, P-160): <c>ledger − escrow</c> da mesa suspensa, que a devolução pelo escrow não
    /// acerta. Positivo: fichas debitadas que o escrow não tem (não voltam; inclui o que quem saiu no meio da mão anulada
    /// deixou no pote). Negativo: escrow sem débito no ledger (a devolução paga).
    /// </summary>
    public static void TableManualAdjust(ILogger log, string tableId, long amount, string reason) =>
        log.Log(LogLevel.Critical, ManualAdjustId,
            "ALERTA INV-02 mesa {TableId}: {Amount} fichas para ajuste manual (ledger − escrow da mesa): {Reason}", tableId, amount, reason);

    /// <summary>
    /// 4404 da mesa que ficou <b>sem conferência</b> (P-217, SEC-R128-04, SEC-R155-01): a leitura do ledger dela não teve
    /// resposta e ninguém mais a confere. Sem valor de propósito: a diferença é desconhecida, não é "diferença de N" nem mesa
    /// certa. Quem opera confere o ledger da mesa à mão.
    /// </summary>
    public static void TableNotAudited(ILogger log, string tableId, string reason, Exception? exception = null) =>
        log.Log(LogLevel.Critical, ManualAdjustId, exception,
            "ALERTA INV-02 mesa {TableId}: ledger não conferido, diferença desconhecida; conferir a mesa à mão: {Reason}", tableId, reason);

    /// <summary>4405: a mesa trava aplicando um comando do Matchmaker, que espera sem prazo (P-362). Uma vez por travamento.</summary>
    [LoggerMessage(EventId = 4405, EventName = "TableStuck", Level = LogLevel.Critical,
        Message = "ALERTA MESA TRAVADA mesa {TableId}: aplicando \"{What}\" há {WaitedMs} ms; o Matchmaker espera por ela e ninguém " +
                  "entra, sai nem recompra em mesa nenhuma. Nenhuma ficha em risco; se não sair o 4406, reiniciar a api (P-362)")]
    public static partial void TableStuck(ILogger log, string tableId, string what, long waitedMs);

    /// <summary>4406: a mesa do 4405 respondeu e o Matchmaker voltou a atender.</summary>
    [LoggerMessage(EventId = 4406, EventName = "TableUnstuck", Level = LogLevel.Warning,
        Message = "ALERTA MESA TRAVADA mesa {TableId}: destravou depois de {WaitedMs} ms (\"{What}\"); o Matchmaker voltou a atender")]
    public static partial void TableUnstuck(ILogger log, string tableId, string what, long waitedMs);
}
