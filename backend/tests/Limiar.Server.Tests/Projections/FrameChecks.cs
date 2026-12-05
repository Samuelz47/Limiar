using System.Text.Json;
using System.Text.Json.Serialization;
using Limiar.Contracts;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;
using Limiar.Server.Projections;

namespace Limiar.Server.Tests.Projections;

/// <summary>
/// Verificações sobre o JSON exato de cada frame (04 B2: PROJ-01, PROJ-02 e correlatas), na visão de uma conexão.
/// Dono de uma carta = o <c>seat</c> numérico do objeto mais próximo que o contém (assento do snapshot, mão do
/// showdown, <c>PlayerHit</c>); carta sem dono (<c>CardsDealt.yourCards</c>) é do destinatário e só pode vir num
/// frame <see cref="FrameRecipient.Player"/> para ele.
/// </summary>
internal static class FrameChecks
{
    private static readonly string[] SettlementKeys = ["total", "busted", "rank"];

    /// <summary>Opções do contrato + rejeição de campos desconhecidos (nenhum campo a mais no fio).</summary>
    private static readonly JsonSerializerOptions Strict = new(ContractJson.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static void AssertAll(OutboundFrame f, TestConnection c)
    {
        AssertEnvelope(f);
        AssertNoHiddenInfoOfOthers(f, c);
        AssertNoSettlementKeysOutsideShowdown(f);
        AssertLegalOnlyForTurnPlayer(f, c);
        AssertMatchesContract(f);
    }

    public static void AssertEnvelope(OutboundFrame f)
    {
        var e = f.Envelope;
        Assert.Equal(f.Type, e.GetProperty("type").GetString());
        Assert.Equal(f.StateVersion, e.GetProperty("stateVersion").GetInt64());
        Assert.Equal(ProjectionTable.TableId, e.GetProperty("tableId").GetString());
        Assert.True(e.GetProperty("serverTime").GetInt64() > 0);
        Assert.Equal(["type", "tableId", "handId", "stateVersion", "serverTime", "payload"], e.EnumerateObject().Select(p => p.Name));
    }

    /// <summary>PROJ-01: carta fechada de assento ≠ S sem <c>value</c> nem <c>slot</c>; <c>slot</c> só do próprio S.</summary>
    public static void AssertNoHiddenInfoOfOthers(OutboundFrame f, TestConnection c)
    {
        var personal = f.Recipient is FrameRecipient.Player p && p.PlayerId == c.PlayerId;
        Walk(f.Envelope.GetProperty("payload"), owner: null, (obj, owner) =>
        {
            var mine = owner is null ? personal : personal && owner == c.Seat;
            if (obj.TryGetProperty("faceUp", out var faceUp))
            {
                if (faceUp.ValueKind == JsonValueKind.False && !mine)
                    Assert.True(obj.EnumerateObject().Select(x => x.Name).SequenceEqual(["faceUp"]),
                        $"PROJ-01: carta fechada do assento {owner} com dados para {c.Name}: {obj.GetRawText()} em {f.Type}");
                if (obj.TryGetProperty("origin", out var origin) && origin.GetString() == "showdown")
                    Assert.True(f.Type is EventTypes.ShowdownRevealed or EventTypes.TableSnapshot,
                        $"carta de showdown fora do showdown: {f.Type}");
            }
            if (obj.TryGetProperty("slot", out _))
                Assert.True(mine, $"slot do assento {owner} para {c.Name} em {f.Type}: {obj.GetRawText()}");
        });
    }

    /// <summary>PROJ-02: <c>total</c>, <c>busted</c> e <c>rank</c> só existem no <c>ShowdownRevealed</c>.</summary>
    public static void AssertNoSettlementKeysOutsideShowdown(OutboundFrame f)
    {
        if (f.Type == EventTypes.ShowdownRevealed) return;
        Walk(f.Envelope.GetProperty("payload"), null, (obj, owner) =>
        {
            foreach (var key in SettlementKeys)
                Assert.False(obj.TryGetProperty(key, out _), $"PROJ-02: chave {key} em {f.Type}");
        });
    }

    /// <summary>Só o jogador da vez recebe <c>legal</c> ≠ null (04 A2.1).</summary>
    public static void AssertLegalOnlyForTurnPlayer(OutboundFrame f, TestConnection c)
    {
        var payload = f.Envelope.GetProperty("payload");
        JsonElement turn;
        int? you;
        if (f.Type == EventTypes.TurnStarted)
            (turn, you) = (payload, f.Recipient is FrameRecipient.Player p ? p.Seat : null);
        else if (f.Type == EventTypes.TableSnapshot && payload.GetProperty("turn").ValueKind == JsonValueKind.Object)
            (turn, you) = (payload.GetProperty("turn"), payload.GetProperty("yourSeat").GetInt32());
        else
            return;

        if (turn.TryGetProperty("legal", out var legal) && legal.ValueKind != JsonValueKind.Null)
        {
            Assert.Equal(turn.GetProperty("seat").GetInt32(), you);
            Assert.Equal(c.Seat, you);
        }
    }

    /// <summary>O payload desserializa no tipo do contrato sem campo sobrando (catálogo de <see cref="ContractSchemas"/>).</summary>
    public static void AssertMatchesContract(OutboundFrame f)
    {
        var payload = f.Envelope.GetProperty("payload");
        var type = PayloadType(f.Type, payload);
        var dto = payload.Deserialize(type, Strict);
        Assert.NotNull(dto);
        Assert.Equal(payload.GetRawText(), JsonSerializer.Serialize(dto, type, ContractJson.Options));
    }

    private static Type PayloadType(string wireType, JsonElement payload) => wireType switch
    {
        EventTypes.TurnStarted => payload.TryGetProperty("legal", out var l) && l.ValueKind != JsonValueKind.Null
            ? typeof(OwnTurnStartedPayload) : typeof(TurnStartedPayload),
        EventTypes.CardsRevealed => payload.GetRawText().Contains("\"slot\"", StringComparison.Ordinal)
            ? typeof(OwnCardsRevealedPayload) : typeof(CardsRevealedPayload),
        _ => ContractSchemas.Catalog.TryGetValue($"event.{wireType}", out var pub) ? pub : ContractSchemas.Catalog[$"event.{wireType}.private"],
    };

    /// <summary>Visita todo objeto JSON com o dono (último <c>seat</c> numérico) em vigor.</summary>
    public static void Walk(JsonElement e, int? owner, Action<JsonElement, int?> visit)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (e.TryGetProperty("seat", out var s) && s.ValueKind == JsonValueKind.Number)
                    owner = s.GetInt32();
                visit(e, owner);
                foreach (var p in e.EnumerateObject())
                    Walk(p.Value, owner, visit);
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    Walk(item, owner, visit);
                break;
        }
    }

    /// <summary>Cada conexão recebe as versões em sequência, sem buraco e sem repetição (03 §3.2).</summary>
    public static void AssertContiguous(IReadOnlyList<OutboundFrame> frames, string connection)
    {
        for (var i = 1; i < frames.Count; i++)
            Assert.True(frames[i].StateVersion == frames[i - 1].StateVersion + 1,
                $"{connection}: versão {frames[i - 1].StateVersion} seguida de {frames[i].StateVersion} ({frames[i].Type})");
    }
}
