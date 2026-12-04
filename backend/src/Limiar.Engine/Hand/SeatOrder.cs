using System.Collections.Immutable;

namespace Limiar.Engine.Hand;

/// <summary>Ordem de ação (01 §4): do primeiro assento ocupado após o botão, no sentido horário.</summary>
public static class SeatOrder
{
    public static ImmutableArray<int> FromButton(int buttonSeat, IEnumerable<int> seats)
    {
        var set = seats.ToHashSet();
        var order = ImmutableArray.CreateBuilder<int>(set.Count);
        for (var i = 1; i <= HandRules.SeatCount; i++)
        {
            var seat = (buttonSeat + i) % HandRules.SeatCount;
            if (set.Contains(seat)) order.Add(seat);
        }
        return order.MoveToImmutable();
    }
}
