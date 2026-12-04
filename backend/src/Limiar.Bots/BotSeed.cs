using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Limiar.Bots;

/// <summary>
/// Semente reprodutível da decisão: <c>hash(handId, seat, turnId)</c> (01 §9.1). Estável entre
/// processos e plataformas (não usa <c>GetHashCode</c>). <paramref name="secret"/> é uma chave do
/// servidor: como o <c>handId</c> é público (03 §3.5), sem chave um cliente poderia prever os blefes.
/// </summary>
public static class BotSeed
{
    public static ulong Compute(Guid handId, int seat, long turnId, ReadOnlySpan<byte> secret = default)
    {
        Span<byte> data = stackalloc byte[16 + 4 + 8];
        if (!handId.TryWriteBytes(data[..16], bigEndian: true, out _))
            throw new InvalidOperationException("Falha ao serializar o handId.");
        BinaryPrimitives.WriteInt32BigEndian(data.Slice(16, 4), seat);
        BinaryPrimitives.WriteInt64BigEndian(data.Slice(20, 8), turnId);

        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(secret, data, hash);
        return BinaryPrimitives.ReadUInt64BigEndian(hash);
    }
}
