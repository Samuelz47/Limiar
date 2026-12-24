using Limiar.Engine.Table;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Persistence;
using Limiar.Server.Tests.Projections;
using Limiar.Server.Wallet;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Revisão do #225 (D-179): o <c>admin_adjust</c> de mesa fora das fichas novas não esconde criação de fichas. A soma acusa o
/// que for criado com o id de uma mesa, com ou sem pendente nela.
/// </summary>
public sealed class Review225SecurityTests(ManualAdjustFixture fx) : IClassFixture<ManualAdjustFixture>
{
    [Fact]
    public async Task Chips_minted_as_a_table_adjustment_break_the_conservation_check()
    {
        await using var db = new PgDatabase(fx.AppConnectionString);
        var user = await db.NewUserAsync(1_000);
        Assert.True((await db.Wallet.BuyInAsync(new BuyInRequest("m225", 0, "rookie", EscrowOwner.User(user), 400, "k-m225"))).Ok);
        Assert.Equal((0L, true), await DifferenceAsync());

        // Sem pendente: SQL à mão cria 500 com o id da mesa. Antes do #225 isso contava como ficha nova legítima.
        await MintAsync(db, user, 500, "m225", "k-mint-1");
        Assert.Equal((500L, false), await DifferenceAsync());

        // Com pendente de 100: pagar 300 deixa 200 a mais, e a soma acusa os 200 (mais os 500 de antes).
        await db.ExecAsync("UPDATE table_escrow SET stack = stack - 100 WHERE table_id = 'm225'");
        Assert.Equal((400L, false), await DifferenceAsync());
        await MintAsync(db, user, 300, "m225", "k-mint-2");
        Assert.Equal((700L, false), await DifferenceAsync());

        // Id que não é de mesa, ou nulo: ajuste comum, contado como ficha nova e à vista em "faucets".
        await MintAsync(db, user, 50, "naoexiste", "k-mint-3");
        await MintAsync(db, user, 50, null, "k-mint-4");
        Assert.Equal((700L, false), await DifferenceAsync());
    }

    private static async Task MintAsync(PgDatabase db, string user, long value, string? refId, string key)
    {
        await db.ExecAsync($"UPDATE wallets SET balance = balance + {value} WHERE user_id = '{user}'");
        await db.ExecAsync("INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key) " +
            $"SELECT user_id, {value}, balance, 'admin_adjust', {(refId is null ? "NULL" : $"'{refId}'")}, '{key}' FROM wallets WHERE user_id = '{user}'");
    }

    private async Task<(long Difference, bool Ok)> DifferenceAsync()
    {
        var (exit, text) = await fx.RunAsync("conservation.sql", []);
        Assert.True(exit == 0, text);
        var v = text.Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        return (long.Parse(v["system"]) - long.Parse(v["external"]), v["ok"] == "true");
    }
}
