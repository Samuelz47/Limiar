namespace Limiar.Engine.Rng;

/// <summary>Fonte de aleatoriedade injetada no engine (regra de ouro 2 e 7).</summary>
public interface IRandomSource
{
    /// <summary>Inteiro uniforme em [0, <paramref name="maxExclusive"/>), sem viés de módulo.</summary>
    int NextInt(int maxExclusive);
}
