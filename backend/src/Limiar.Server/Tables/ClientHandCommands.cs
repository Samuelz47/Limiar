using Limiar.Engine.Table;
using ContractBetAction = Limiar.Contracts.BetAction;
using ContractHitDecision = Limiar.Contracts.HitDecision;
using EngineBetAction = Limiar.Engine.Betting.BetAction;
using EngineChooseReveal = Limiar.Engine.Hand.ChooseReveal;
using EngineHitDecision = Limiar.Engine.Hand.HitDecision;
using EngineHitOrStay = Limiar.Engine.Hand.HitOrStay;
using EnginePlaceBet = Limiar.Engine.Betting.PlaceBet;

namespace Limiar.Server.Tables;

/// <summary>
/// Fronteira entre o hub e a mão do motor (04 A2.2 item 3, SEC-T12-01): <c>Limiar.Server.Hubs</c> não referencia
/// <c>Limiar.Engine.Hand</c>, então a tradução das intenções de jogo para o comando do motor e a leitura do
/// <c>handId</c> atual moram aqui. As assinaturas só usam tipos do contrato e de <c>Limiar.Engine.Table</c>: nenhum
/// comando do motor, estado de mão ou carta atravessa para o hub (<c>ArchitectureSecurityTests</c>).
/// </summary>
/// <remarks>
/// O assento vem sempre do servidor (04 A1, regra 5). <c>null</c> = valor de enum fora do contrato; quem chama recusa.
/// </remarks>
internal static class ClientHandCommands
{
    public static TableCommand ChooseReveal(int seat, int slot) => new PlayHand(new EngineChooseReveal(seat, slot));

    public static TableCommand? PlaceBet(int seat, long turnId, ContractBetAction action, long? amount) =>
        Map(action) is { } mapped ? new PlayHand(new EnginePlaceBet(seat, turnId, mapped, amount)) : null;

    public static TableCommand? HitOrStay(int seat, long turnId, ContractHitDecision decision) =>
        Map(decision) is { } mapped ? new PlayHand(new EngineHitOrStay(seat, turnId, mapped)) : null;

    /// <summary><c>handId</c> da mão em andamento em <paramref name="state"/>, ou <c>null</c> (<c>STALE_TURN</c>).</summary>
    public static Guid? CurrentHandId(TableState state) => state.Hand?.HandId;

    private static EngineBetAction? Map(ContractBetAction action) => action switch
    {
        ContractBetAction.Check => EngineBetAction.Check,
        ContractBetAction.Call => EngineBetAction.Call,
        ContractBetAction.Bet => EngineBetAction.Bet,
        ContractBetAction.Raise => EngineBetAction.Raise,
        ContractBetAction.AllIn => EngineBetAction.AllIn,
        ContractBetAction.Fold => EngineBetAction.Fold,
        _ => null,
    };

    private static EngineHitDecision? Map(ContractHitDecision decision) => decision switch
    {
        ContractHitDecision.Hit => EngineHitDecision.Hit,
        ContractHitDecision.Stay => EngineHitDecision.Stay,
        _ => null,
    };
}
