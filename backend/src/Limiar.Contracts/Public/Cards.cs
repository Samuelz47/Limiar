using System.Text.Json.Serialization;

namespace Limiar.Contracts.Public;

/// <summary>
/// Base das 3 formas de carta (docs/03 §3.5). A união é resolvida por <see cref="ContractJson"/>
/// (conversor registrado nas opções, não por atributo, para que `Public` não dependa de `Private`).
/// </summary>
public abstract record CardDtoBase
{
    public bool FaceUp { get; init; }
}

/// <summary>
/// Carta fechada de outro jogador (04 A2.2). Propositalmente SEM `Value`, `Slot`, `Origin` ou qualquer
/// campo que carregue o valor. Serializa como `{ "faceUp": false }`.
/// </summary>
public sealed record HiddenCardDto : CardDtoBase
{
    public static HiddenCardDto Instance { get; } = new();

    public HiddenCardDto() => FaceUp = false;
}

/// <summary>Carta aberta (revelada, comprada ou de showdown). Só se constrói por <see cref="Open"/>.</summary>
public sealed record PublicCardDto : CardDtoBase
{
    [JsonConstructor]
    private PublicCardDto(int value, CardOrigin origin)
    {
        FaceUp = true;
        Value = value;
        Origin = origin;
    }

    public int Value { get; init; }

    public CardOrigin Origin { get; init; }

    public static PublicCardDto Open(int value, CardOrigin origin) => new(value, origin);
}
