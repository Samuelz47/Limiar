using Limiar.Contracts;

namespace Limiar.Server.Hubs;

/// <summary>Montagem de <see cref="CommandAck"/> com mensagens genéricas por código (04 A2.3: nada de detalhe de estado).</summary>
internal static class HubAcks
{
    private static readonly Dictionary<string, string> Messages = new(StringComparer.Ordinal)
    {
        [ErrorCodes.NotSeated] = "Você não está nesta mesa.",
        [ErrorCodes.AlreadySeated] = "Você já está sentado em uma mesa.",
        [ErrorCodes.InsufficientBalance] = "Saldo insuficiente.",
        [ErrorCodes.InvalidBuyIn] = "Valor de entrada fora dos limites da sala.",
        [ErrorCodes.WrongPhase] = "Ação indisponível neste momento.",
        [ErrorCodes.NotYourTurn] = "Não é a sua vez.",
        [ErrorCodes.StaleTurn] = "Turno encerrado.",
        [ErrorCodes.IllegalAction] = "Ação não permitida.",
        [ErrorCodes.InvalidAmount] = "Valor inválido.",
        [ErrorCodes.RateLimited] = "Muitas ações em pouco tempo.",
        [ErrorCodes.ClientOutdated] = "Atualize o app para continuar.",
        [ErrorCodes.EntryNotAllowed] = "Sua conta não pode entrar numa partida privada agora.",
        [ErrorCodes.StoreAccountRequired] = "Para jogar com fichas entre amigos, salve sua conta na loja.",
        [ErrorCodes.ChipDebt] = "Sua conta tem uma dívida de fichas.",
        [ErrorCodes.PrivateLossLimit] = "Esta recompra passaria do limite de fichas perdidas em 24 horas na sala de amigos.",
        [ErrorCodes.ServerDraining] = "Servidor em atualização. Tente em instantes.",
    };

    public static bool IsKnown(string code) => Messages.ContainsKey(code);

    public static ErrorDto Error(string code, string? reason = null) => new(code, Messages[code], reason);

    public static CommandAck Ok(Guid commandId, long? stateVersion) => new(true, commandId, stateVersion);

    public static CommandAck Fail(Guid commandId, string code, string? reason = null) => new(false, commandId, null, Error(code, reason));

    public static CommandAck<T> Fail<T>(Guid commandId, string code) => new(false, commandId, default, null, Error(code));
}
