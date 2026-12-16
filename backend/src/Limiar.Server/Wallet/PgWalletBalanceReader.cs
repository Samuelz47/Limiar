using Limiar.Server.Projections;
using Limiar.Server.Tables;

namespace Limiar.Server.Wallet;

/// <summary>
/// <see cref="IWalletBalanceReader"/> do <see cref="Projector"/> (<c>RebuyOffer.walletBalance</c>) com a carteira
/// PostgreSQL: <c>playerId</c> → <c>userId</c> pelo <see cref="TableRegistry"/> → último saldo conhecido no
/// <see cref="PgWalletService"/> (o buy-in já o preenche). Chamado na thread da mesa, então nunca vai ao banco.
/// </summary>
public sealed class PgWalletBalanceReader(TableRegistry tables, PgWalletService wallet) : IWalletBalanceReader
{
    public long GetBalance(string playerId)
    {
        foreach (var table in tables.Tables)
        {
            if (table.Seats.FirstOrDefault(s => s is not null && s.PlayerId == playerId) is not { } seat) continue;
            return seat.UserId is not null && wallet.TryGetCachedBalance(seat.UserId, out var balance) ? balance : 0;
        }
        return 0;
    }
}
