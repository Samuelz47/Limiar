using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Limiar.Bots;

/// <summary>
/// Semente reprodutível da decisão: HMAC-SHA256 de <c>(handId, seat, turnId)</c> (01 §9.1). Estável entre
/// processos e plataformas (não usa <c>GetHashCode</c>). A chave do servidor é obrigatória, com
/// pelo menos <see cref="MinSecretBytes"/> bytes: como o <c>handId</c> é público (03 §3.5), sem ela um
/// cliente poderia prever os blefes (04 A3).
/// </summary>
public static class BotSeed
{
    /// <summary>Tamanho mínimo da chave: o da saída do SHA-256.</summary>
    public const int MinSecretBytes = HMACSHA256.HashSizeInBytes;

    public static ulong Compute(Guid handId, int seat, long turnId, ReadOnlySpan<byte> secret)
    {
        if (secret.Length < MinSecretBytes)
            throw new ArgumentException($"O segredo do BotSeed precisa de pelo menos {MinSecretBytes} bytes.", nameof(secret));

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
