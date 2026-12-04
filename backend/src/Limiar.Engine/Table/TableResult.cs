using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;

namespace Limiar.Engine.Table;

/// <summary>Motivo de rejeição de um comando de mesa.</summary>
public enum TableError
{
    /// <summary>O assento pedido já está ocupado (o Matchmaker reserva antes; não deve ocorrer).</summary>
    SeatOccupied,
    AlreadySeated,
    NotSeated,
    InvalidBuyIn,
    InvalidAmount,
    WrongPhase,
    /// <summary>Menos de 4 prontos para iniciar a mão (01 §4).</summary>
    NotEnoughPlayers,
    /// <summary><see cref="RebuyTimeout"/> obsoleto: o assento recomprou, saiu ou o prazo ainda não passou.</summary>
    StaleTimeout,
    /// <summary>A mão recusou o comando; o motivo está em <see cref="TableResult.HandError"/>.</summary>
    Hand,
}

/// <summary>
/// Saída de <see cref="TableEngine"/>: novo estado + eventos, ou erro. Em caso de erro o estado é o mesmo
/// objeto recebido e não há eventos.
/// </summary>
public sealed record TableResult(
    TableState State, ImmutableArray<DomainEvent> Events, TableError? Error, EngineError? HandError = null)
{
    public bool Ok => Error is null;

    /// <summary>Código de 03 §3.4, ou <c>null</c> se ok.</summary>
    public string? Code => Error switch
    {
        null => null,
        TableError.Hand => HandError!.Value.ToCode(),
        TableError.SeatOccupied or TableError.AlreadySeated => "ALREADY_SEATED",
        TableError.NotSeated => "NOT_SEATED",
        TableError.InvalidBuyIn => "INVALID_BUYIN",
        TableError.InvalidAmount => "INVALID_AMOUNT",
        TableError.StaleTimeout => "STALE_TURN",
        _ => "WRONG_PHASE",
    };

    internal static TableResult Success(TableState state, ImmutableArray<DomainEvent> events) => new(state, events, null);
    internal static TableResult Fail(TableState state, TableError error, EngineError? hand = null) => new(state, [], error, hand);
}
