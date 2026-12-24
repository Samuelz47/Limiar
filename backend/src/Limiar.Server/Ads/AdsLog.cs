namespace Limiar.Server.Ads;

/// <summary>
/// Logs do Rewarded/SSV (42xx). Recusas do SSV são o sinal "SSV inválido" de 04 A5. Nunca gravam a query inteira nem a
/// assinatura; o nonce vai só com o prefixo.
/// </summary>
internal static partial class AdsLog
{
    [LoggerMessage(EventId = 4201, EventName = "SecuritySsvRejected", Level = LogLevel.Warning,
        Message = "SSV recusado antes do banco: {Verdict} (key_id {KeyId})")]
    public static partial void SsvRejected(ILogger logger, SsvVerdict verdict, long keyId);

    [LoggerMessage(EventId = 4202, EventName = "SecuritySsvRefused", Level = LogLevel.Warning,
        Message = "SSV com assinatura válida sem crédito: {Outcome} (transaction_id {TransactionId}, user_id {UserId}, nonce {NoncePrefix}…, ad_unit {AdUnit})")]
    public static partial void SsvRefused(ILogger logger, string outcome, string transactionId, string userId, string noncePrefix, string adUnit);

    [LoggerMessage(EventId = 4203, EventName = "AdRewardCredited", Level = LogLevel.Information,
        Message = "Anúncio creditado: {Amount} fichas, slot {Slot} (transaction_id {TransactionId}, user_id {UserId})")]
    public static partial void Credited(ILogger logger, long amount, int slot, string transactionId, Guid userId);

    [LoggerMessage(EventId = 4204, EventName = "SsvDuplicate", Level = LogLevel.Information,
        Message = "SSV repetido sem efeito (transaction_id {TransactionId})")]
    public static partial void Duplicate(ILogger logger, string transactionId);

    [LoggerMessage(EventId = 4205, EventName = "AdMobKeysLoaded", Level = LogLevel.Information,
        Message = "Chaves do AdMob carregadas: {Count}")]
    public static partial void KeysLoaded(ILogger logger, int count);

    [LoggerMessage(EventId = 4206, EventName = "AdMobKeysFetchFailed", Level = LogLevel.Error,
        Message = "Falha ao buscar as chaves do AdMob ({Error}); mantidas {Cached} em cache")]
    public static partial void KeysFetchFailed(ILogger logger, string error, int cached);

    [LoggerMessage(EventId = 4207, EventName = "AdMobKeysEmpty", Level = LogLevel.Error,
        Message = "O AdMob devolveu nenhuma chave EC P-256 utilizável; cache mantido")]
    public static partial void KeysEmpty(ILogger logger);

    [LoggerMessage(EventId = 4208, EventName = "AdMobAdUnitsNotConfigured", Level = LogLevel.Warning,
        Message = "Ads:AdMob:AdUnitIds ausente: o SSV aceita qualquer ad_unit assinado pelo Google (configure antes do release)")]
    public static partial void AdUnitsNotConfigured(ILogger logger);

    [LoggerMessage(EventId = 4209, EventName = "AdSessionOrphanEscrow", Level = LogLevel.Warning,
        Message = "Sessão de anúncio recusada com escrow de {UserId}: o Matchmaker não respondeu ({Error}); o próximo pedido tenta de novo (P-417)")]
    public static partial void OrphanNotReturned(ILogger logger, Guid userId, string error);

    [LoggerMessage(EventId = 4210, EventName = "AdMobAdUnitsInvalid", Level = LogLevel.Error,
        Message = "Ads:AdMob:AdUnitIds com {Invalid} item(ns) vazio(s) ou fora do formato, ignorado(s); {Valid} válido(s). Sem nenhum válido, todo anúncio é recusado (use ca-app-pub-<16 dígitos>/<10 dígitos> ou só os 10 dígitos)")]
    public static partial void AdUnitsInvalid(ILogger logger, int invalid, int valid);

    [LoggerMessage(EventId = 4211, EventName = "AdMobAdUnitsMissing", Level = LogLevel.Error,
        Message = "Ads:AdMob:AdUnitIds ausente fora de Staging/Development: todo anúncio é recusado (defina Ads__AdMob__AdUnitIds__0 e __1)")]
    public static partial void AdUnitsMissing(ILogger logger);
}
