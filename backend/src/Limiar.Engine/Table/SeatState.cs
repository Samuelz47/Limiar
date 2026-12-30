namespace Limiar.Engine.Table;

/// <summary>Situação de um assento ocupado, entre mãos e durante a mão (01 §8, 03 §3.5 <c>status</c>).</summary>
public enum SeatStatus
{
    /// <summary>Entrou com a mão em andamento: só joga a partir da próxima (CASH-03).</summary>
    Waiting,

    /// <summary>Pronto para receber cartas na próxima mão (ou participando da mão em curso).</summary>
    Active,

    /// <summary>Zerou ao fim da mão: "sentado fora", com <c>RebuyOffer</c> aberta (01 §8, CASH-04).</summary>
    SittingOut,

    /// <summary>
    /// Saiu ou foi removido durante a mão: o cash-out já foi feito, mas o assento só fica livre no
    /// <c>HandCleanup</c> (01 §8, CASH-01).
    /// </summary>
    Leaving,
}

/// <summary>
/// Um assento ocupado (03 §2.3 <c>SeatState</c>). Imutável. <c>Stack</c> é o stack entre mãos; durante a
/// mão, o stack vivo de quem participa está em <c>HandState.Players[seat].Stack</c> e <c>Stack</c> aqui
/// guarda o valor do início da mão até a liquidação. <c>AfkStrikes</c> atravessa mãos (01 §7).
/// </summary>
public sealed record SeatState(
    int Seat,
    string PlayerId,
    bool IsBot,
    long Stack,
    SeatStatus Status,
    int AfkStrikes,
    long? RebuyDeadlineMs)
{
    /// <summary>Intenção privada do ocupante, válida só para esta mão (D-305).</summary>
    public bool LeaveAfterHand { get; init; }
}
