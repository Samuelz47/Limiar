using System.Collections.Immutable;
using System.Text.Json;

namespace Limiar.Server.Projections;

/// <summary>
/// Para quem vai um <see cref="OutboundFrame"/> (04 A2.2 item 4). A entrega é do <see cref="IFrameDispatcher"/>
/// (SignalR na M2-T6); aqui só fica a decisão de visibilidade. Semântica que o dispatcher precisa respeitar para
/// que cada conexão receba <b>exatamente uma</b> versão de cada <c>stateVersion</c> (03 §3.2):
/// <list type="bullet">
/// <item><see cref="Group"/>: toda conexão no grupo da mesa.</item>
/// <item><see cref="Player"/>: só a conexão do jogador <c>PlayerId</c> (esteja ou não no grupo).</item>
/// <item><see cref="GroupExcept"/>: o grupo da mesa menos as conexões dos jogadores listados.</item>
/// </list>
/// Todo jogador sentado (exceto quem já saiu) deve estar no grupo. <c>PlayerId</c> é o id interno do assento
/// (<c>SeatState.PlayerId</c>): endereço de entrega, nunca vai para o fio.
/// </summary>
public abstract record FrameRecipient
{
    private FrameRecipient() { }

    /// <summary>Grupo inteiro da mesa (evento sem dado privado: projetado uma vez).</summary>
    public sealed record Group : FrameRecipient
    {
        public static Group Instance { get; } = new();

        private Group() { }

        public override string ToString() => "Group";
    }

    /// <summary>Um jogador (humano ou bot) pelo id interno do assento.</summary>
    public sealed record Player(int Seat, string PlayerId) : FrameRecipient
    {
        public override string ToString() => $"Player({Seat})";
    }

    /// <summary>Grupo da mesa sem os jogadores listados (que receberam a própria versão por <see cref="Player"/>).</summary>
    public sealed record GroupExcept(ImmutableArray<string> PlayerIds) : FrameRecipient
    {
        public bool Excludes(string playerId) => PlayerIds.Contains(playerId, StringComparer.Ordinal);

        public bool Equals(GroupExcept? other) =>
            other is not null && PlayerIds.SequenceEqual(other.PlayerIds, StringComparer.Ordinal);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var id in PlayerIds) hash.Add(id, StringComparer.Ordinal);
            return hash.ToHashCode();
        }

        public override string ToString() => $"GroupExcept({PlayerIds.Length})";
    }
}

/// <summary>
/// Um envelope pronto para o fio (03 §3.2), já serializado com <c>ContractJson.Options</c>: <see cref="Envelope"/>
/// é exatamente o JSON que o método de cliente <c>Event</c> recebe. <see cref="Type"/> e <see cref="StateVersion"/>
/// repetem campos do envelope para roteamento e log (sem precisar ler o JSON).
/// </summary>
public sealed record OutboundFrame(FrameRecipient Recipient, string Type, long StateVersion, JsonElement Envelope)
{
    /// <summary>Texto JSON exato do envelope (o que vai para o fio).</summary>
    public string Json => Envelope.GetRawText();
}
