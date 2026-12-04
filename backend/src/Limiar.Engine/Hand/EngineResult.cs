using System.Collections.Immutable;
using Limiar.Engine.Events;

namespace Limiar.Engine.Hand;

/// <summary>
/// Saída de <see cref="HandEngine"/>: novo estado + eventos, ou erro. Em caso de erro o estado é
/// o mesmo objeto recebido e não há eventos (comando inválido nunca altera o estado).
/// </summary>
public sealed record EngineResult(HandState State, ImmutableArray<DomainEvent> Events, EngineError? Error)
{
    public bool Ok => Error is null;

    internal static EngineResult Success(HandState state, ImmutableArray<DomainEvent> events) => new(state, events, null);
    internal static EngineResult Fail(HandState state, EngineError error) => new(state, [], error);
}
