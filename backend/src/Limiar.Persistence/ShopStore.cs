using Npgsql;
using NpgsqlTypes;

namespace Limiar.Persistence;

public sealed record ShopItem(string Sku, string Type, string Name, string Rarity, long Price, bool Owned);

public enum PurchaseStatus { Purchased, AlreadyOwned, InsufficientBalance, UnknownItem, KeyConflict, NoAccount }

/// <param name="Balance">Saldo da carteira depois (ou o atual em <c>AlreadyOwned</c>/<c>InsufficientBalance</c>).</param>
/// <param name="Replayed">A chave já tinha sido usada para este item: nada mudou agora.</param>
public sealed record PurchaseResult(PurchaseStatus Status, long Balance = 0, bool Replayed = false);

/// <summary><c>NoAccount</c>: sem linha em <c>users</c>. <c>Unavailable</c>: a conta não tem <c>user_equipped</c> e ele não pôde
/// ser criado (falta um item padrão no catálogo): nada foi equipado.</summary>
public enum EquipStatus { Equipped, NotOwned, UnknownItem, WrongType, NoAccount, Unavailable }

/// <summary>
/// Loja de cosméticos no PostgreSQL (02 §4, 03 §3.7 e §5, regra de ouro 5). A compra é <b>uma transação só</b>: trava da
/// linha de <c>wallets</c> (<c>FOR UPDATE</c>, serializa compras da mesma conta: LED-01), débito em <c>wallets</c> +
/// <c>chip_ledger(shop_purchase)</c> e <c>user_cosmetics</c>. A chave do ledger é presa à conta e ao item
/// (<c>shop:{userId}:{key}</c>, ref <c>sku</c>); o <c>UNIQUE</c> do ledger é a última barreira. Só carteira, nunca stack.
/// </summary>
public sealed class PgShopStore(NpgsqlDataSource dataSource)
{
    private readonly NpgsqlDataSource _db = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    public const string FreeTheme = "theme_graphite", FreeBack = "back_plain", FreeAvatar = "avatar_fox";

    public static string PurchaseKey(Guid userId, Guid key) => $"shop:{userId:D}:{key:D}";

    /// <summary>
    /// Concede os itens grátis (<c>price = 0</c>) e cria o equipado padrão. Idempotente; roda no cadastro (na transação do
    /// <c>AuthStore</c>) e de novo ao abrir a loja, para contas anteriores à loja ou a itens grátis novos.
    /// </summary>
    public static async Task GrantDefaultsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        await Exec(conn, tx,
            """
            INSERT INTO user_cosmetics (user_id, cosmetic_id)
            SELECT @u, id FROM cosmetics WHERE price = 0 AND active
            ON CONFLICT DO NOTHING
            """, ct, new NpgsqlParameter<Guid>("u", userId));
        await Exec(conn, tx,
            """
            INSERT INTO user_equipped (user_id, table_theme_id, card_back_id, avatar_id)
            SELECT @u, t.id, b.id, a.id
              FROM cosmetics t, cosmetics b, cosmetics a
             WHERE t.sku = @t AND b.sku = @b AND a.sku = @a
            ON CONFLICT DO NOTHING
            """, ct, new NpgsqlParameter<Guid>("u", userId), new NpgsqlParameter<string>("t", FreeTheme),
            new NpgsqlParameter<string>("b", FreeBack), new NpgsqlParameter<string>("a", FreeAvatar));
    }

    /// <summary>
    /// O equipado da conta, <c>type</c> → <c>sku</c> (03 §3.7, <c>GET /api/me</c>). Só leitura. Conta sem linha em
    /// <c>user_equipped</c> vale os padrões grátis; conta sem linha em <c>users</c> não tem nada (dicionário vazio).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> GetEquippedAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT coalesce(t.sku, @t), coalesce(b.sku, @b), coalesce(a.sku, @a)
              FROM users u
              LEFT JOIN user_equipped e ON e.user_id = u.id
              LEFT JOIN cosmetics t ON t.id = e.table_theme_id
              LEFT JOIN cosmetics b ON b.id = e.card_back_id
              LEFT JOIN cosmetics a ON a.id = e.avatar_id
             WHERE u.id = @u
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
        cmd.Parameters.Add(new NpgsqlParameter<string>("t", FreeTheme));
        cmd.Parameters.Add(new NpgsqlParameter<string>("b", FreeBack));
        cmd.Parameters.Add(new NpgsqlParameter<string>("a", FreeAvatar));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return new Dictionary<string, string>();
        return new Dictionary<string, string>
        {
            ["table_theme"] = r.GetString(0),
            ["card_back"] = r.GetString(1),
            ["avatar"] = r.GetString(2),
        };
    }

    /// <summary>O catálogo com a posse da conta; <c>null</c> = não há conta (sem linha em <c>users</c>).</summary>
    public async Task<IReadOnlyList<ShopItem>?> GetCatalogAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        if (!await AccountExistsAsync(conn, null, userId, ct)) return null; // antes do GrantDefaults: a FK daria 500
        await GrantDefaultsAsync(conn, null, userId, ct);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT c.sku, c.type::text, c.name, c.rarity, c.price, (uc.user_id IS NOT NULL)
              FROM cosmetics c LEFT JOIN user_cosmetics uc ON uc.cosmetic_id = c.id AND uc.user_id = @u
             WHERE c.active ORDER BY c.id
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
        var list = new List<ShopItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new ShopItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetBoolean(5)));
        return list;
    }

    public async Task<PurchaseResult> PurchaseAsync(Guid userId, string sku, Guid idempotencyKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        var key = PurchaseKey(userId, idempotencyKey);
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        long balance;
        await using (var cmd = new NpgsqlCommand("SELECT balance FROM wallets WHERE user_id = @u FOR UPDATE", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            if (await cmd.ExecuteScalarAsync(ct) is not long b)
            {
                await tx.RollbackAsync(ct);
                return new PurchaseResult(PurchaseStatus.NoAccount);
            }
            balance = b;
        }

        await GrantDefaultsAsync(conn, tx, userId, ct); // conta anterior à loja: o grátis já é dela antes de decidir

        short id; long price;
        await using (var cmd = new NpgsqlCommand("SELECT id, price FROM cosmetics WHERE sku = @s AND active", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<string>("s", sku));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                await r.CloseAsync();
                await tx.RollbackAsync(ct);
                return new PurchaseResult(PurchaseStatus.UnknownItem, balance);
            }
            (id, price) = (r.GetInt16(0), r.GetInt64(1));
        }

        // Repetição da mesma chave (já sob a trava da carteira): mesmo item = resultado de antes; outro item = conflito.
        await using (var cmd = new NpgsqlCommand("SELECT ref_id FROM chip_ledger WHERE idempotency_key = @k", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<string>("k", key));
            if (await cmd.ExecuteScalarAsync(ct) is string refId)
            {
                await tx.RollbackAsync(ct);
                return refId == sku
                    ? new PurchaseResult(PurchaseStatus.Purchased, balance, Replayed: true)
                    : new PurchaseResult(PurchaseStatus.KeyConflict, balance);
            }
        }

        await using (var cmd = new NpgsqlCommand(
            "SELECT 1 FROM user_cosmetics WHERE user_id = @u AND cosmetic_id = @c", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            cmd.Parameters.Add(new NpgsqlParameter<short>("c", id));
            if (await cmd.ExecuteScalarAsync(ct) is not null)
            {
                await tx.RollbackAsync(ct);
                return new PurchaseResult(PurchaseStatus.AlreadyOwned, balance);
            }
        }

        if (balance < price)
        {
            await tx.RollbackAsync(ct);
            return new PurchaseResult(PurchaseStatus.InsufficientBalance, balance);
        }

        var after = balance - price;
        if (price > 0) // item grátis não mexe em ficha (o ledger recusa delta 0)
        {
            await Exec(conn, tx, "UPDATE wallets SET balance = @b, updated_at = now() WHERE user_id = @u", ct,
                new NpgsqlParameter<long>("b", after), new NpgsqlParameter<Guid>("u", userId));
            await Exec(conn, tx,
                """
                INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
                VALUES (@u, @d, @b, 'shop_purchase', @ref, @key)
                """, ct,
                new NpgsqlParameter<Guid>("u", userId), new NpgsqlParameter<long>("d", -price),
                new NpgsqlParameter<long>("b", after), new NpgsqlParameter<string>("ref", sku),
                new NpgsqlParameter<string>("key", key));
        }
        await Exec(conn, tx, "INSERT INTO user_cosmetics (user_id, cosmetic_id) VALUES (@u, @c)", ct,
            new NpgsqlParameter<Guid>("u", userId), new NpgsqlParameter<short>("c", id));
        await tx.CommitAsync(ct);
        return new PurchaseResult(PurchaseStatus.Purchased, after);
    }

    public async Task<EquipStatus> EquipAsync(Guid userId, string type, string sku, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (!await AccountExistsAsync(conn, tx, userId, ct)) { await tx.RollbackAsync(ct); return EquipStatus.NoAccount; }
        await GrantDefaultsAsync(conn, tx, userId, ct);

        short id; string actualType; bool owned;
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT c.id, c.type::text, (uc.user_id IS NOT NULL)
              FROM cosmetics c LEFT JOIN user_cosmetics uc ON uc.cosmetic_id = c.id AND uc.user_id = @u
             WHERE c.sku = @s AND c.active
            """, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
            cmd.Parameters.Add(new NpgsqlParameter<string>("s", sku));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) { await r.CloseAsync(); await tx.RollbackAsync(ct); return EquipStatus.UnknownItem; }
            (id, actualType, owned) = (r.GetInt16(0), r.GetString(1), r.GetBoolean(2));
        }
        if (actualType != type) { await tx.RollbackAsync(ct); return EquipStatus.WrongType; }
        if (!owned) { await tx.RollbackAsync(ct); return EquipStatus.NotOwned; }

        var column = type switch
        {
            "table_theme" => "table_theme_id",
            "card_back" => "card_back_id",
            _ => "avatar_id",
        };
        var updated = await Exec(conn, tx, $"UPDATE user_equipped SET {column} = @c WHERE user_id = @u", ct,
            new NpgsqlParameter<short>("c", id), new NpgsqlParameter<Guid>("u", userId));
        if (updated != 1) { await tx.RollbackAsync(ct); return EquipStatus.Unavailable; }
        await tx.CommitAsync(ct);
        return EquipStatus.Equipped;
    }

    private static async Task<bool> AccountExistsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM users WHERE id = @u", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid>("u", userId));
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    private static async Task<int> Exec(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddRange(ps);
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
