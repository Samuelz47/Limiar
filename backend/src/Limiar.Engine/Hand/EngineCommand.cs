using System.Collections.Immutable;

namespace Limiar.Engine.Hand;

/// <summary>Comando aplicado a uma mão em andamento por <see cref="HandEngine.Apply"/>.</summary>
public abstract record EngineCommand;

/// <summary>Intenção do jogador: escolher a carta a mostrar (01 §5.1). Pode ser trocada até a janela fechar.</summary>
public sealed record ChooseReveal(int Seat, int Slot) : EngineCommand;

/// <summary>
/// Estouro de tempo decidido pelo servidor (regra de ouro 4). Se <c>TurnId</c> não for o turno
/// atual, é descartado com <see cref="EngineError.StaleTurn"/> sem alterar o estado.
/// </summary>
public sealed record TurnTimeout(long TurnId) : EngineCommand;

/// <summary>
/// O jogador sai da mão por decisão da mesa (sair durante a mão ou remoção AFK; 01 §7, §8, D-008):
/// fold imediato se ainda não desistiu, fora da vez e mesmo com Check disponível, e o stack restante
/// sai da mesa (cash-out). As fichas já colocadas ficam no pote. Só a mesa emite este comando; nunca
/// vem de um cliente. Aceito em <c>ChoosingReveal</c>, <c>Betting</c> e <c>HitOrStay</c>.
/// </summary>
public sealed record Forfeit(int Seat) : EngineCommand;

/// <summary>Assento participante e o stack dele no início da mão (stack &gt; 0).</summary>
public readonly record struct SeatStack(int Seat, long Stack);

/// <summary>
/// Entrada de <see cref="HandEngine.Start"/>. Quem decide participantes, botão e ids é a mesa
/// (M1-T8). <c>NowMs</c> é o relógio do servidor (epoch ms UTC), passado como dado.
/// </summary>
public sealed record HandSetup(
    Guid HandId,
    long HandNumber,
    long Ante,
    int ButtonSeat,
    ImmutableArray<SeatStack> Participants,
    long NowMs,
    long LastTurnId = 0);
