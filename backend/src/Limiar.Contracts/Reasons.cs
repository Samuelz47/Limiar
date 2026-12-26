namespace Limiar.Contracts;

/// <summary>
/// <c>error.reason</c> (docs/03 §3.4, D-228): detalha um código sem mudá-lo, para o app antigo seguir funcionando.
/// </summary>
public static class ErrorReasons
{
    /// <summary>A carteira não confirmou a recompra: nada entrou na mesa e, se houve débito, ele volta sozinho (P-142).</summary>
    public const string RebuyPending = "REBUY_PENDING";

    /// <summary>A mesa está suspensa e encerra no fim da mão (04 A7.2, P-151).</summary>
    public const string TableSuspended = "TABLE_SUSPENDED";
}

/// <summary><c>ServerNotice.code</c> de uma mesa (docs/03 §3.6). O <c>DRAINING</c> do deploy é do comando de drain.</summary>
public static class NoticeCodes
{
    /// <summary>Só para as conexões da mesa suspensa (P-151).</summary>
    public const string TableSuspended = "TABLE_SUSPENDED";
}
