namespace Limiar.Server.Wallet;

/// <summary>Dono das fichas de um assento (03 §5 <c>table_escrow.owner_type</c>).</summary>
public enum EscrowOwnerType
{
    User,
    Bot,
}

/// <summary>Dono de um escrow: um usuário (carteira) ou um bot (banca <c>house</c> do tier, 02 §6).</summary>
public readonly record struct EscrowOwner(EscrowOwnerType Type, string? UserId)
{
    public static EscrowOwner User(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return new EscrowOwner(EscrowOwnerType.User, userId);
    }

    public static EscrowOwner Bot { get; } = new(EscrowOwnerType.Bot, null);
}

/// <summary>
/// Fichas de um assento em mesa (03 §5 <c>table_escrow</c>): base da recuperação após crash. <c>Stack</c> é o
/// stack no fim da última mão persistida (<c>HandNumber</c>), ou o buy-in (+ recompras) se ainda não houve mão.
/// </summary>
public sealed record EscrowEntry(
    string TableId, int Seat, string Tier, EscrowOwner Owner, long Stack, long HandNumber);

/// <summary>
/// Stack de um assento no fim de uma mão (para <see cref="IEscrowStore.PersistHandAsync"/>).
/// <para>
/// <b>Absoluto</b> (<paramref name="BaseHand"/> <c>null</c>, o caso comum): grava <c>stack = Stack</c> onde
/// <c>hand_number &lt; handNumber</c>.
/// </para>
/// <para>
/// <b>Delta</b> (<paramref name="BaseHand"/> preenchido; assento retido por recompra incerta, P-146/SEC-R112-01): soma
/// <paramref name="Stack"/> (pode ser negativo) ao stack gravado, só se o escrow do assento está exatamente na mão
/// <paramref name="BaseHand"/> (&lt; <c>handNumber</c>). Assim o débito incerto que o escrow pode guardar continua lá, e o
/// estorno (<c>stack − débito</c>, outra transação) comuta com esta soma. O mesmo assento pode vir em mais de uma linha
/// delta, uma por mão-base candidata (a gravação anterior falhou sem saber se aplicou): no máximo uma casa com o banco.
/// </para>
/// </summary>
public readonly record struct EscrowStack(int Seat, long Stack, long? BaseHand = null);

/// <summary>
/// O escrow <b>recusou</b> a gravação de um fim de mão (P-183, SEC-R122-05): uma linha delta deixaria um stack negativo
/// (<c>CHECK (stack &gt;= 0)</c>). Erro não transitório: nada foi gravado (a instrução é uma só) e repetir dá o mesmo erro.
/// Só acontece com bug no espelho do escrow do Matchmaker; quem chama não repete e suspende a mesa (04 A7).
/// </summary>
public sealed class EscrowRejectedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Escrow das fichas em mesa (03 §5). Criação e remoção acontecem só junto com a carteira, numa operação
/// atômica de <see cref="IWalletService"/> (buy-in, recompra, cash-out); aqui ficam a consulta e a
/// persistência dos stacks a cada mão. M2: <see cref="InMemoryEscrowStore"/>; M4: PostgreSQL, sem mudar quem usa.
/// </summary>
public interface IEscrowStore
{
    ValueTask<EscrowEntry?> GetAsync(string tableId, int seat, CancellationToken ct = default);

    /// <summary>O escrow do usuário (no máximo um: 1 assento por usuário, <c>ux_escrow_user</c>).</summary>
    ValueTask<EscrowEntry?> FindByUserAsync(string userId, CancellationToken ct = default);

    /// <summary>Todos os escrows (crash recovery, auditoria).</summary>
    ValueTask<IReadOnlyList<EscrowEntry>> ListAsync(CancellationToken ct = default);

    /// <summary>
    /// Fim de mão (03 §5 regra 2): grava o stack de cada assento que tem escrow, só onde
    /// <c>hand_number &lt; handNumber</c> (reaplicar a mesma mão não muda nada), numa operação atômica. Linhas delta
    /// (<see cref="EscrowStack.BaseHand"/>) somam ao stack gravado só onde <c>hand_number = BaseHand</c>; um resultado
    /// negativo recusa a operação inteira (<see cref="EscrowRejectedException"/>). Devolve quantos assentos mudaram.
    /// </summary>
    ValueTask<int> PersistHandAsync(string tableId, long handNumber, IReadOnlyList<EscrowStack> stacks, CancellationToken ct = default);

    /// <summary>
    /// O id de mesa já foi usado (SEC-M4L-02)? As chaves de cash-out e de bot levam o id da mesa, que só é único dentro do
    /// processo; o Matchmaker confere aqui antes de criar a mesa. PostgreSQL: qualquer escrow, operação ou lançamento com
    /// esse id (inclusive de boots anteriores). Memória: os ids que esta instância já viu.
    /// </summary>
    ValueTask<bool> IsTableIdUsedAsync(string tableId, CancellationToken ct = default);
}
