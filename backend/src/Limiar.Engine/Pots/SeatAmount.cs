namespace Limiar.Engine.Pots;

/// <summary>Quantidade de fichas associada a um assento (contribuição, devolução ou pagamento).</summary>
public readonly record struct SeatAmount(int Seat, long Amount);
