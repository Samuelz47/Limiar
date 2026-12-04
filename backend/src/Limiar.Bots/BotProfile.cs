using Limiar.Engine.Rng;

namespace Limiar.Bots;

/// <summary>Perfil do bot (01 §9.1, 01 §9.3). Nunca sai do servidor (04 A2: "é bot" e perfil são ocultos).</summary>
public enum BotProfile
{
    Conservative,
    Aggressive,
    Bluffer,
}

/// <summary>Sorteio do perfil ao criar o bot, com os pesos de <c>bots.json</c> <c>profileWeights</c> (01 §9.1).</summary>
public static class BotProfilePicker
{
    private const int Resolution = 1_000_000;

    public static BotProfile Pick(IRandomSource rng, ProfileWeights weights)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(weights);

        var total = weights.Conservative + weights.Aggressive + weights.Bluffer;
        var roll = rng.NextInt(Resolution) / (double)Resolution * total;
        if (roll < weights.Conservative)
            return BotProfile.Conservative;
        if (roll < weights.Conservative + weights.Aggressive)
            return BotProfile.Aggressive;
        return BotProfile.Bluffer;
    }
}
