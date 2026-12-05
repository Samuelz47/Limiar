using System.Buffers.Binary;
using System.Security.Cryptography;
using Limiar.Engine.Rng;

namespace Limiar.Server.Tables;

/// <summary>
/// Aleatoriedade de <b>uma decisão</b> de bot (01 §9.1): reprodutível a partir da semente
/// <c>BotSeed.Compute(handId, seat, turnId, segredo)</c>. Fluxo SHA-256 em modo contador sobre a semente,
/// com rejeição para não ter viés de módulo. Não é o RNG do jogo: baralho, limite e botão usam o CSPRNG
/// (regra de ouro 7); esta fonte só escolhe entre ações do bot, e a semente depende do segredo do servidor.
/// </summary>
internal sealed class BotRandomSource(ulong seed) : IRandomSource
{
    private readonly byte[] _block = new byte[SHA256.HashSizeInBytes];
    private int _offset = SHA256.HashSizeInBytes;
    private ulong _counter;

    public int NextInt(int maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExclusive);
        var n = (uint)maxExclusive;
        var threshold = (0u - n) % n; // 2^32 mod n: valores abaixo dele dariam viés
        uint r;
        do r = NextUInt32();
        while (r < threshold);
        return (int)(r % n);
    }

    private uint NextUInt32()
    {
        if (_offset + sizeof(uint) > _block.Length)
        {
            Span<byte> input = stackalloc byte[16];
            BinaryPrimitives.WriteUInt64BigEndian(input[..8], seed);
            BinaryPrimitives.WriteUInt64BigEndian(input[8..], _counter++);
            SHA256.HashData(input, _block);
            _offset = 0;
        }
        var value = BinaryPrimitives.ReadUInt32BigEndian(_block.AsSpan(_offset, sizeof(uint)));
        _offset += sizeof(uint);
        return value;
    }
}
