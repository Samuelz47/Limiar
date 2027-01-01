using Limiar.Persistence;

namespace Limiar.Server.Matchmaking;

/// <summary>
/// Opções da partida privada (03 §3.12.10, <c>Social:PrivateTables:*</c>). Só é registrada com a chave ligada; sem ela,
/// <see cref="IPrivateTables.StartAsync"/> recusa tudo.
/// </summary>
public sealed record PrivateTableOptions
{
    /// <summary>Partidas ao mesmo tempo.</summary>
    public int MaxTables { get; init; } = 50;

    /// <summary>Segundos sem conseguir começar uma mão até a partida acabar.</summary>
    public int StallSeconds { get; init; } = 15;

    /// <summary>Trocas de bot por partida: no total entram até <c>2 + MaxBotReplacements</c>.</summary>
    public int MaxBotReplacements { get; init; } = 2;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxTables, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(StallSeconds, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxBotReplacements, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxBotReplacements, 4);
    }
}

/// <summary>Recusas do começo que não vêm da conferência (<see cref="PrivateEntryCodes"/>).</summary>
public static class PrivateStartCodes
{
    /// <summary>Recurso desligado ou parado, ou servidor em drain.</summary>
    public const string NotAvailable = "NOT_AVAILABLE";
    public const string RoomsFull = "ROOMS_FULL";

    /// <summary>A conta de <see cref="PrivateStartResult.Account"/> está numa mesa ou na fila.</summary>
    public const string Seated = "SEATED";
}

/// <summary>
/// Desfecho do começo. <c>Code</c> nulo: todos sentados. Com código, ninguém sentou: <c>Account</c> nulo vale para todos;
/// preenchido, <c>Code</c> e <c>RetryAt</c> só vão a essa pessoa, e os outros leem <c>START_FAILED</c> (03 §3.12.10).
/// </summary>
public sealed record PrivateStartResult(string? Code, Guid? Account = null, DateTimeOffset? RetryAt = null)
{
    public bool Ok => Code is null;
    public static PrivateStartResult Started { get; } = new((string?)null);

    /// <summary>Recusa do grupo ou banco sem resposta: igual para todos.</summary>
    public static PrivateStartResult Failed { get; } = new(PrivateEntryCodes.StartFailed);
}

public enum PrivateEndReason
{
    /// <summary>Faltou gente, ou a mesa não conseguiu começar uma mão (<c>MATCH_FEW_PEOPLE</c>).</summary>
    FewPeople,

    /// <summary>Parada, drain ou mesa suspensa (<c>MATCH_STOPPED</c>).</summary>
    Stopped,
}

/// <summary>
/// A partida acabou e todos já saíram da mesa. <c>Returned</c>: quanto a mesa devolveu à carteira de quem ainda estava sentado
/// quando ela acabou; quem saiu antes não aparece.
/// </summary>
public sealed record PrivateTableEnded(string TableId, PrivateEndReason Reason, IReadOnlyDictionary<Guid, long> Returned);

/// <summary><c>Available</c>: dá para começar agora (ligado, sem parada, sem drain e com vaga).</summary>
public sealed record PrivateTablesStatus(bool Enabled, bool Stopped, bool Draining, bool Full, int Tables)
{
    public bool Available => Enabled && !Stopped && !Draining && !Full;
}

/// <summary>A partida privada vista pela sala (03 §3.12.3). Implementada pelo Matchmaker.</summary>
public interface IPrivateTables
{
    /// <summary>
    /// Debita todos numa transação só, senta todos e solta a primeira mão, ou recusa sem sentar ninguém. Não lança: banco sem
    /// resposta vira <see cref="PrivateStartResult.Failed"/>, com o estorno de cada assento fora do laço.
    /// </summary>
    Task<PrivateStartResult> StartAsync(PrivateStart start);

    /// <summary>
    /// Saída decidida pelo servidor: sem mão em curso, na hora; senão, no fim dela, com o stack todo. A pessoa não a desfaz nem
    /// recompra. Repetir não tem efeito. <c>false</c>: ela não está nesta mesa.
    /// </summary>
    Task<bool> RemoveAfterHandAsync(string tableId, Guid userId);

    /// <summary>Nenhuma partida nova; cada mesa privada termina a mão e paga todos. Devolve quantas havia.</summary>
    Task<int> StopAsync();

    /// <summary>Desfaz a parada.</summary>
    void Resume();

    /// <summary>
    /// A conta está sentada, na fila ou num assento em quarentena. De memória, de qualquer thread, sem esperar o Matchmaker: só
    /// aviso cedo, porque quem decide é o <see cref="StartAsync"/>.
    /// </summary>
    bool IsBusy(Guid account);

    /// <summary>De memória, sem esperar o Matchmaker.</summary>
    PrivateTablesStatus Status { get; }

    /// <summary>
    /// Uma vez por partida que começou, fora da thread do Matchmaker. Pode chegar antes de quem chamou <see cref="StartAsync"/>
    /// receber a resposta. Começo recusado não avisa.
    /// </summary>
    event Action<PrivateTableEnded>? Ended;
}

/// <summary>Recusa tudo.</summary>
public sealed class ClosedPrivateTables : IPrivateTables
{
    public Task<PrivateStartResult> StartAsync(PrivateStart start) =>
        Task.FromResult(new PrivateStartResult(PrivateStartCodes.NotAvailable));
    public Task<bool> RemoveAfterHandAsync(string tableId, Guid userId) => Task.FromResult(false);
    public Task<int> StopAsync() => Task.FromResult(0);
    public void Resume() { }
    public bool IsBusy(Guid account) => false;
    public PrivateTablesStatus Status { get; } = new(Enabled: false, Stopped: false, Draining: false, Full: false, Tables: 0);
    public event Action<PrivateTableEnded>? Ended { add { } remove { } }
}
