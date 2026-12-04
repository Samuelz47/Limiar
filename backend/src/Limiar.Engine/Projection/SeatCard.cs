using Limiar.Engine.Cards;

namespace Limiar.Engine.Projection;

/// <summary>De onde veio uma carta aberta (03 §3.5 <c>origin</c>).</summary>
public enum CardOrigin
{
    /// <summary>A carta escolhida para mostrar, aberta na revelação simultânea (01 §5.1).</summary>
    Reveal,
    /// <summary>Carta comprada (Puxar), sempre aberta para todos (01 §5.3).</summary>
    Hit,
    /// <summary>Carta fechada aberta no showdown, só de quem chegou ao showdown (01 §5.4).</summary>
    Showdown,
}

/// <summary>
/// Carta como um assento a enxerga (04 A2.2 item 1). As 3 formas são <b>tipos distintos</b>:
/// <see cref="HiddenCard"/> não tem valor, slot nem id. Só <see cref="SeatViewProjector"/> cria
/// instâncias (construtores internos), então ninguém fora do engine fabrica uma carta "aberta".
/// </summary>
public abstract record SeatCard
{
    private protected SeatCard() { }

    public abstract bool FaceUp { get; }
}

/// <summary>Carta fechada de <b>outro</b> assento: sem valor, sem slot, sem id.</summary>
public sealed record HiddenCard : SeatCard
{
    internal static readonly HiddenCard Instance = new();

    private HiddenCard() { }

    public override bool FaceUp => false;
}

/// <summary>Carta fechada do <b>próprio</b> assento: valor e slot (0..2) só para o dono.</summary>
public sealed record OwnClosedCard : SeatCard
{
    internal OwnClosedCard(Card card, int slot)
    {
        Card = card;
        Slot = slot;
    }

    public override bool FaceUp => false;
    public Card Card { get; }
    public int Slot { get; }
}

/// <summary>
/// Carta aberta (revelada, comprada ou aberta no showdown). <c>Slot</c> só é preenchido para o
/// dono e só para cartas iniciais; para os outros é sempre <c>null</c> (04 A2.1: o slot escolhido
/// não é enviado).
/// </summary>
public sealed record OpenCard : SeatCard
{
    internal OpenCard(Card card, CardOrigin origin, int? slot)
    {
        Card = card;
        Origin = origin;
        Slot = slot;
    }

    public override bool FaceUp => true;
    public Card Card { get; }
    public CardOrigin Origin { get; }
    public int? Slot { get; }
}
