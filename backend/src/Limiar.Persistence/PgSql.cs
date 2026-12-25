using System.Buffers.Binary;
using Npgsql;

namespace Limiar.Persistence;

/// <summary>SQL explícito dentro de uma transação, comum ao cadastro e à conta (<see cref="PgAuthStore"/>, <see cref="PgAccountStore"/>).</summary>
internal static class PgSql
{
    // Espaços das travas consultivas de 2 argumentos (pg_advisory_xact_lock(int, int)): "LMa1", "LMa2" e "LMa3".
    // Ordem fixa (03 §5.1): perfil da loja → IP → aparelho → linha de users.
    public const int IpLockSpace = 0x4C4D6131;
    public const int DeviceLockSpace = 0x4C4D6132;
    public const int StoreLockSpace = 0x4C4D6133;

    /// <summary>"LMs1": o assento no buy-in (03 §5 regra 5, P-581).</summary>
    public const int SeatLockSpace = 0x4C4D7331;

    /// <summary>Trava consultiva da transação; a chave são os 4 primeiros bytes do hash (colisão só serializa à toa).</summary>
    public static Task<int> LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int space, byte[] hash, CancellationToken ct) =>
        ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(@space, @key)", ct,
            P("space", space), P("key", BinaryPrimitives.ReadInt32BigEndian(hash)));

    /// <summary>
    /// A conta pode mexer em ficha, item ou recompensa (03 §3.8.6)? <c>FOR SHARE</c> na linha de <c>users</c>, <b>antes</b> de
    /// qualquer outra trava da operação: espera a marcação da exclusão em andamento, e ela espera esta operação. Conta
    /// suspensa também não passa (P-566 a). Devolver ficha da mesa nunca chama isto.
    /// </summary>
    public static async Task<bool> LockActiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, "SELECT status = 'active' FROM users WHERE id = @u FOR SHARE", P("u", userId));
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>
    /// Abate a dívida de fichas (03 §3.9.8) logo depois de um crédito, na mesma transação: devolve o saldo final. Todo caminho que
    /// credita usuário passa por aqui (IAP-38), com a chave do lançamento que creditou.
    /// </summary>
    public static async Task<long> SettleDebtAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, string creditKey, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, "SELECT limiar_settle_chip_debt(@u, @k)", P("u", userId), P("k", creditKey));
        return await cmd.ExecuteScalarAsync(ct) is long b ? b : throw new InvalidOperationException($"Carteira inexistente para {userId}.");
    }

    public static NpgsqlParameter P<T>(string name, T value) => new NpgsqlParameter<T>(name, value);

    public static NpgsqlCommand Command(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params NpgsqlParameter[] ps)
    {
        var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddRange(ps);
        return cmd;
    }

    public static async Task<int> ExecAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = Command(conn, tx, sql, ps);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = Command(conn, tx, sql, ps);
        return (T)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
