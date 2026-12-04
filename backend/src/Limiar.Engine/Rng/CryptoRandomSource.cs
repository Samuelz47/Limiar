using System.Security.Cryptography;

namespace Limiar.Engine.Rng;

/// <summary>CSPRNG de produção (<see cref="RandomNumberGenerator"/>).</summary>
public sealed class CryptoRandomSource : IRandomSource
{
    public int NextInt(int maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExclusive);
        return RandomNumberGenerator.GetInt32(maxExclusive);
    }
}
