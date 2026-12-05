using System.Text.Json;
using System.Text.Json.Serialization;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;

namespace Limiar.Contracts;

/// <summary>Opções JSON do contrato (docs/03 §3.1): `System.Text.Json`, camelCase, enums em camelCase.</summary>
public static class ContractJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            NumberHandling = JsonNumberHandling.Strict,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.Converters.Add(new CardDtoConverter());
        options.Converters.Add(new LegalDtoConverter());
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>União de cartas por forma (docs/03 §3.5): `slot` → própria; `faceUp:true` → aberta; senão fechada alheia.</summary>
public sealed class CardDtoConverter : JsonConverter<CardDtoBase>
{
    public static IReadOnlyList<Type> Variants { get; } = [typeof(HiddenCardDto), typeof(PublicCardDto), typeof(OwnCardDto)];

    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(CardDtoBase);

    public override CardDtoBase? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var faceUp = root.TryGetProperty("faceUp", out var f) && f.ValueKind == JsonValueKind.True;
        var type = root.TryGetProperty("slot", out _) ? typeof(OwnCardDto)
            : faceUp ? typeof(PublicCardDto)
            : root.TryGetProperty("value", out _) ? typeof(OwnCardDto)
            : typeof(HiddenCardDto);
        return (CardDtoBase?)root.Deserialize(type, options);
    }

    public override void Write(Utf8JsonWriter writer, CardDtoBase value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, value.GetType(), options);
}

/// <summary>União de legal por forma: `canHit` → HitOrStay; senão apostas.</summary>
public sealed class LegalDtoConverter : JsonConverter<LegalDtoBase>
{
    public static IReadOnlyList<Type> Variants { get; } = [typeof(BettingLegalDto), typeof(HitOrStayLegalDto)];

    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(LegalDtoBase);

    public override LegalDtoBase? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var type = doc.RootElement.TryGetProperty("canHit", out _) ? typeof(HitOrStayLegalDto) : typeof(BettingLegalDto);
        return (LegalDtoBase?)doc.RootElement.Deserialize(type, options);
    }

    public override void Write(Utf8JsonWriter writer, LegalDtoBase value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, value.GetType(), options);
}
