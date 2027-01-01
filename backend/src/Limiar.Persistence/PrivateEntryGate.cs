using Npgsql;

namespace Limiar.Persistence;

/// <summary>Como a pessoa entrou na sala (03 §3.12.8, <c>private_table_entries.entry_via</c>).</summary>
public enum PrivateEntryVia { Host, Link, Invite }

/// <summary>
/// Uma pessoa no começo da partida privada. <c>Devices</c>: os hashes, em hexadecimal maiúsculo (<see cref="RoomPerson.Devices"/>),
/// do aparelho do cadastro, das sessões vivas e da confirmação. <c>Network</c>: rede da confirmação, só para registro; não impede
/// ninguém de sentar (03 §3.12.7). Nada daqui além do nick sai do servidor.
/// </summary>
public sealed record PrivatePlayer(
    Guid Account, string Nickname, PrivateEntryVia Via, IReadOnlyCollection<string> Devices, string? Network);

/// <summary>
/// Pedido de começo, com todos já confirmados (03 §3.12.2). <c>Players</c> vai na ordem da sala, que é a dos assentos.
/// <c>TableId</c> é sorteado por quem pede (<see cref="NewTableId"/>), para reconhecer o aviso de fim desde o primeiro instante.
/// </summary>
public sealed record PrivateStart(Guid StartId, string TableId, Guid Host, bool FillWithBots, IReadOnlyList<PrivatePlayer> Players)
{
    /// <summary>Id novo de mesa, no mesmo formato da mesa pública. O Matchmaker recusa um que o banco já conheça.</summary>
    public static string NewTableId() =>
        "t" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6));
}

/// <summary>Códigos de recusa da entrada e da recompra na mesa privada (03 §3.12.3 e §3.12.10).</summary>
public static class PrivateEntryCodes
{
    /// <summary>Recusa do grupo, sem dizer quem nem por quê.</summary>
    public const string StartFailed = "START_FAILED";

    /// <summary>Conta, suspensão, nick, regras ou (na recompra) aparelho. Sem motivo.</summary>
    public const string EntryNotAllowed = "ENTRY_NOT_ALLOWED";
    public const string StoreAccountRequired = "STORE_ACCOUNT_REQUIRED";
    public const string ChipDebt = "CHIP_DEBT";
    public const string PrivateLossLimit = "PRIVATE_LOSS_LIMIT";
    public const string InsufficientBalance = "INSUFFICIENT_BALANCE";
}

/// <summary>
/// Recusa da conferência. <c>Account</c> nulo: recusa do grupo, e ninguém fica sabendo de quem foi. Preenchido: <c>Code</c> e
/// <c>RetryAt</c> só vão a essa pessoa. <c>RetryAt</c> só em <see cref="PrivateEntryCodes.PrivateLossLimit"/>, na entrada.
/// </summary>
public sealed record PrivateEntryRefusal(Guid? Account, string Code, DateTimeOffset? RetryAt = null)
{
    public static PrivateEntryRefusal Group { get; } = new(null, PrivateEntryCodes.StartFailed);
}

/// <summary>
/// Conferência única de toda ficha que entra numa mesa privada (03 §3.12.3). Roda na conexão e na transação do
/// <see cref="LedgerService"/>, depois de todas as travas e antes de gravar. <b>Não trava linha nenhuma</b>, não abre outra
/// conexão e não confirma nem desfaz a transação. Uma exceção desfaz tudo.
/// </summary>
public interface IPrivateEntryGate
{
    /// <summary>
    /// Entrada do grupo: confere e, se todos podem, grava <c>private_table_entries</c>. <c>null</c>: pode. O saldo é do ledger, que
    /// o confere depois. Havendo várias pessoas recusadas, devolve a primeira na ordem da sala.
    /// </summary>
    Task<PrivateEntryRefusal?> CheckStartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PrivateStart start, CancellationToken ct);

    /// <summary>Recompra: só confere. Os outros da mesa são lidos sem trava.</summary>
    Task<PrivateEntryRefusal?> CheckRebuyAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string tableId, Guid userId, long amount, CancellationToken ct);
}

/// <summary>Sem conferência registrada, ninguém entra nem recompra.</summary>
public sealed class ClosedPrivateEntryGate : IPrivateEntryGate
{
    public static ClosedPrivateEntryGate Instance { get; } = new();

    public Task<PrivateEntryRefusal?> CheckStartAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PrivateStart start, CancellationToken ct) =>
        Task.FromResult<PrivateEntryRefusal?>(PrivateEntryRefusal.Group);

    public Task<PrivateEntryRefusal?> CheckRebuyAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string tableId, Guid userId, long amount, CancellationToken ct) =>
        Task.FromResult<PrivateEntryRefusal?>(new(userId, PrivateEntryCodes.EntryNotAllowed));
}
