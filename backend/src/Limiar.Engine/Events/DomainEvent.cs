namespace Limiar.Engine.Events;

/// <summary>
/// Evento de domínio emitido por <c>HandEngine</c>. É a verdade completa do servidor: pode conter
/// dados ocultos. Nunca é enviado ao cliente sem passar pela projeção por assento (04, 03 §3.6).
/// </summary>
public abstract record DomainEvent;

/// <summary>
/// Marca eventos que carregam informação oculta (valor de carta fechada, slot escolhido).
/// O Projector/SeatView só pode entregar essa parte ao dono do assento (regra de ouro 3).
/// </summary>
public interface IContainsHiddenInfo;
