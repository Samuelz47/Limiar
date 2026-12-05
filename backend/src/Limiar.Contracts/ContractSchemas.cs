using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Limiar.Contracts.Commands;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;

namespace Limiar.Contracts;

/// <summary>
/// Catálogo e gerador dos JSON Schemas (docs/03 §6: `Contracts/schemas/*.json`). Um arquivo por comando,
/// por payload de evento (variante pública e privada), por objeto comum e por envelope/ack:
/// `command.PlaceBet.json`, `event.TurnStarted.json`, `event.TurnStarted.private.json`, `common.Seat.json`,
/// `envelope.EventEnvelope.json`. Gerado por `tools/Limiar.Contracts.SchemaGen` após o build.
/// </summary>
public static class ContractSchemas
{
    public static IReadOnlyDictionary<string, Type> Catalog { get; } = BuildCatalog();

    private static SortedDictionary<string, Type> BuildCatalog()
    {
        var c = new SortedDictionary<string, Type>(StringComparer.Ordinal);

        foreach (var t in typeof(JoinMatchmakingCommand).Assembly.GetTypes()
                     .Where(t => t.Namespace == typeof(JoinMatchmakingCommand).Namespace && t.Name.EndsWith("Command", StringComparison.Ordinal)))
            c[$"command.{t.Name[..^"Command".Length]}"] = t;

        void Event(string name, Type? pub, Type? priv = null)
        {
            if (pub is not null) c[$"event.{name}"] = pub;
            if (priv is not null) c[$"event.{name}.private"] = priv;
        }

        Event(EventTypes.TableSnapshot, null, typeof(TableSnapshotPayload));
        Event(EventTypes.SeatChanged, typeof(SeatChangedPayload));
        Event(EventTypes.HandStarted, typeof(HandStartedPayload));
        Event(EventTypes.AntesPosted, typeof(AntesPostedPayload));
        Event(EventTypes.LimitRolled, typeof(LimitRolledPayload));
        Event(EventTypes.CardsDealt, null, typeof(CardsDealtPayload));
        Event(EventTypes.RevealPhaseStarted, typeof(RevealPhaseStartedPayload));
        Event(EventTypes.PlayerReady, typeof(PlayerReadyPayload));
        Event(EventTypes.CardsRevealed, typeof(CardsRevealedPayload), typeof(OwnCardsRevealedPayload));
        Event(EventTypes.TurnStarted, typeof(TurnStartedPayload), typeof(OwnTurnStartedPayload));
        Event(EventTypes.BetPlaced, typeof(BetPlacedPayload));
        Event(EventTypes.BettingRoundEnded, typeof(BettingRoundEndedPayload));
        Event(EventTypes.PlayerHit, typeof(PlayerHitPayload));
        Event(EventTypes.PlayerStayed, typeof(PlayerStayedPayload));
        Event(EventTypes.HitPhaseEnded, typeof(HitPhaseEndedPayload));
        Event(EventTypes.ShowdownRevealed, typeof(ShowdownRevealedPayload));
        Event(EventTypes.PotsAwarded, typeof(PotsAwardedPayload));
        Event(EventTypes.HandEnded, typeof(HandEndedPayload));
        Event(EventTypes.AfkStrike, typeof(AfkStrikePayload));
        Event(EventTypes.PlayerRemoved, typeof(PlayerRemovedPayload));
        Event(EventTypes.RebuyOffer, null, typeof(RebuyOfferPayload));
        Event(EventTypes.ServerNotice, typeof(ServerNoticePayload));
        Event(EventTypes.ClientOutdated, typeof(ClientOutdatedPayload));
        Event(EventTypes.SessionReplaced, typeof(SessionReplacedPayload));

        c["common.Seat"] = typeof(SeatDto);
        c["common.Pot"] = typeof(PotDto);
        c["common.Card.hidden"] = typeof(HiddenCardDto);
        c["common.Card.public"] = typeof(PublicCardDto);
        c["common.Card.own"] = typeof(OwnCardDto);
        c["common.Legal.betting"] = typeof(BettingLegalDto);
        c["common.Legal.hitOrStay"] = typeof(HitOrStayLegalDto);
        c["envelope.EventEnvelope"] = typeof(EventEnvelope<JsonElement>);
        c["envelope.CommandAck"] = typeof(CommandAck);
        c["envelope.ResyncAck"] = typeof(CommandAck<EventEnvelope<TableSnapshotPayload>>);
        c["envelope.SyncClockAck"] = typeof(CommandAck<SyncClockResult>);
        return c;
    }

    /// <summary>Gera todos os schemas como texto (LF, indentado, determinístico), indexados pelo nome do arquivo.</summary>
    public static IReadOnlyDictionary<string, string> Generate()
    {
        JsonSchemaExporterOptions exporter = null!;
        exporter = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (ctx, node) => Transform(ctx, node),
        };

        var write = new JsonSerializerOptions { WriteIndented = true };
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, type) in Catalog)
        {
            var schema = (JsonObject)JsonSchemaExporter.GetJsonSchemaAsNode(ContractJson.Options, type, exporter);
            var ordered = new JsonObject
            {
                ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
                ["title"] = name,
            };
            foreach (var kv in schema.ToArray())
            {
                schema.Remove(kv.Key);
                ordered[kv.Key] = kv.Value;
            }

            result[$"{name}.json"] = ordered.ToJsonString(write).Replace("\r\n", "\n") + "\n";
        }

        return result;

        JsonNode Transform(JsonSchemaExporterContext ctx, JsonNode node)
        {
            if (ctx.TypeInfo.Type == typeof(NoLegal))
                return new JsonObject { ["type"] = "null" };

            IReadOnlyList<Type>? variants = ctx.TypeInfo.Type == typeof(CardDtoBase) ? CardDtoConverter.Variants
                : ctx.TypeInfo.Type == typeof(LegalDtoBase) ? LegalDtoConverter.Variants
                : null;
            if (variants is null) return node;

            var oneOf = new JsonArray();
            foreach (var v in variants)
                oneOf.Add(JsonSchemaExporter.GetJsonSchemaAsNode(ContractJson.Options, v, exporter));
            return new JsonObject { ["oneOf"] = oneOf };
        }
    }

    /// <summary>Grava os schemas em <paramref name="directory"/> e remove `*.json` órfãos. Só reescreve se mudou.</summary>
    public static void WriteTo(string directory)
    {
        Directory.CreateDirectory(directory);
        var generated = Generate();
        foreach (var (file, text) in generated)
        {
            var path = Path.Combine(directory, file);
            if (!File.Exists(path) || File.ReadAllText(path) != text)
                File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
        }

        foreach (var orphan in Directory.GetFiles(directory, "*.json").Where(p => !generated.ContainsKey(Path.GetFileName(p))))
            File.Delete(orphan);
    }
}
