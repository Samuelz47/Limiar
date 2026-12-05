using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;

namespace Limiar.Server.Hubs;

/// <summary>
/// <see cref="IWalletBalanceReader"/> do <see cref="Projector"/> (<c>RebuyOffer.walletBalance</c>) sobre a carteira em
/// memória do M2: <c>playerId</c> interno → <c>userId</c> pelo <see cref="TableRegistry"/> → saldo. Chamado na thread
/// da mesa: <see cref="InMemoryWalletService.GetBalanceAsync"/> completa na hora (lock curto, sem I/O). Na carteira
/// PostgreSQL (M4) isto precisa virar um cache em memória: a thread da mesa não pode esperar o banco.
/// </summary>
public sealed class RegistryWalletBalanceReader(TableRegistry tables, InMemoryWalletService wallet) : IWalletBalanceReader
{
    public long GetBalance(string playerId)
    {
        foreach (var table in tables.Tables)
        {
            if (table.Seats.FirstOrDefault(s => s is not null && s.PlayerId == playerId) is not { } seat) continue;
            if (seat.UserId is null) return 0; // bot: o frame dele é descartado de qualquer forma
            var balance = wallet.GetBalanceAsync(seat.UserId);
            return balance.IsCompletedSuccessfully ? balance.Result : 0;
        }
        return 0;
    }
}
