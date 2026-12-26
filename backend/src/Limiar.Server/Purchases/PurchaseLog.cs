using Limiar.Persistence;

namespace Limiar.Server.Purchases;

/// <summary>
/// Log da compra (03 §3.9.12, faixa 4801 a 4814). Só o id interno e números: nunca token, JWS, abertura nem número da transação. Os
/// <c>Critical</c> são lidos pelo <c>infra/monitor/integrity-watch.sh</c>.
/// </summary>
internal static partial class PurchaseLog
{
    [LoggerMessage(EventId = 4801, EventName = "PurchaseCredited", Level = LogLevel.Information, Message = "Compra {Id} creditada: {Chips} fichas, {DebtPaid} abateram dívida")]
    public static partial void Credited(ILogger logger, long id, long chips, long debtPaid);

    [LoggerMessage(EventId = 4802, EventName = "PurchaseNotCredited", Level = LogLevel.Critical, Message = "ALERTA COMPRA: a compra {Id} foi paga e não creditada ({Reason})")]
    public static partial void NotCredited(ILogger logger, long id, string reason);

    [LoggerMessage(EventId = 4802, EventName = "PurchaseUnknownSku", Level = LogLevel.Critical, Message = "ALERTA COMPRA: compra na loja {Store} de um SKU fora do economy.json; nada foi gravado, corrija a tabela")]
    public static partial void UnknownSku(ILogger logger, string store);

    [LoggerMessage(EventId = 4802, EventName = "PurchaseWithoutPrice", Level = LogLevel.Critical, Message = "ALERTA COMPRA: compra paga na loja {Store} sem o valor; nada foi gravado, e o servidor tenta de novo")]
    public static partial void WithoutPrice(ILogger logger, string store);

    [LoggerMessage(EventId = 4803, EventName = "PurchaseForged", Level = LogLevel.Warning, Message = "Compra: {Count} {What} da loja {Store} não autênticos desde o último registro")]
    public static partial void Forged(ILogger logger, int count, string what, string store);

    [LoggerMessage(EventId = 4804, EventName = "PurchaseLargeDebt", Level = LogLevel.Critical, Message = "ALERTA COMPRA: o reembolso da compra {Id} fez a dívida da conta cruzar o limite")]
    public static partial void LargeDebt(ILogger logger, long id);

    [LoggerMessage(EventId = 4805, EventName = "PurchaseRefundStuck", Level = LogLevel.Critical, Message = "ALERTA COMPRA: o reembolso da compra {Id} está em curso há mais de 48 h")]
    public static partial void RefundStuck(ILogger logger, long id);

    [LoggerMessage(EventId = 4806, EventName = "PurchaseRefundedTwice", Level = LogLevel.Critical, Message = "ALERTA COMPRA: a compra {Id} foi devolvida por fora e também pela loja")]
    public static partial void RefundedTwice(ILogger logger, long id);

    [LoggerMessage(EventId = 4807, EventName = "PurchaseTransferSuspect", Level = LogLevel.Critical, Message = "ALERTA COMPRA: a compra {Id} foi reembolsada e há repasse suspeito de fichas; veja a fila do anti-abuso")]
    public static partial void TransferSuspect(ILogger logger, long id);

    [LoggerMessage(EventId = 4808, EventName = "PurchaseNotConsumed", Level = LogLevel.Critical, Message = "ALERTA COMPRA: a compra {Id} está creditada e não consumida há mais de 24 h; o Google a devolve em 3 dias")]
    public static partial void NotConsumed(ILogger logger, long id);

    [LoggerMessage(EventId = 4809, EventName = "PurchaseSweepLate", Level = LogLevel.Critical, Message = "ALERTA COMPRA: loja {Store} sem varredura completa ({Reason})")]
    public static partial void SweepLate(ILogger logger, string store, string reason);

    [LoggerMessage(EventId = 4810, EventName = "PurchasePartialRefund", Level = LogLevel.Critical, Message = "ALERTA COMPRA: a loja devolveu só parte da compra {Id}; nenhuma ficha mudou")]
    public static partial void PartialRefund(ILogger logger, long id);

    [LoggerMessage(EventId = 4811, EventName = "PurchasePaidAfterRefund", Level = LogLevel.Warning, Message = "Compra {Id}: o Google diz paga depois de reembolsada; nada mudou")]
    public static partial void PaidAfterRefund(ILogger logger, long id);

    [LoggerMessage(EventId = 4812, EventName = "PurchaseGuardBypass", Level = LogLevel.Critical, Message = "ALERTA COMPRA: a compra {Id} foi creditada apesar de uma trava fechada; veja a fila do anti-abuso")]
    public static partial void GuardBypass(ILogger logger, long id);

    [LoggerMessage(EventId = 4813, EventName = "PurchaseStoreUnexpected", Level = LogLevel.Error, Message = "Compra: a loja {Store} recusou a credencial do servidor ou respondeu fora do esperado ({Reason})")]
    public static partial void StoreUnexpected(ILogger logger, string store, string reason);

    [LoggerMessage(EventId = 4814, EventName = "PurchaseSweepFailed", Level = LogLevel.Error, Message = "Compra: a varredura falhou; a próxima tenta de novo")]
    public static partial void SweepFailed(ILogger logger, Exception ex);

    /// <summary>Um log por alerta devido.</summary>
    public static void Write(ILogger log, PurchaseAlert a)
    {
        if (a.Due.HasFlag(PurchaseAlerts.NotCredited)) NotCredited(log, a.Id, a.Reason ?? "no_account");
        if (a.Due.HasFlag(PurchaseAlerts.LargeDebt)) LargeDebt(log, a.Id);
        if (a.Due.HasFlag(PurchaseAlerts.RefundStuck)) RefundStuck(log, a.Id);
        if (a.Due.HasFlag(PurchaseAlerts.RefundedTwice)) RefundedTwice(log, a.Id);
        if (a.Due.HasFlag(PurchaseAlerts.TransferSuspect)) TransferSuspect(log, a.Id);
        if (a.Due.HasFlag(PurchaseAlerts.NotConsumed)) NotConsumed(log, a.Id);
        if (a.Due.HasFlag(PurchaseAlerts.PartialRefund)) PartialRefund(log, a.Id);
        if (a.Due.HasFlag(PurchaseAlerts.GuardBypass)) GuardBypass(log, a.Id);
    }
}
