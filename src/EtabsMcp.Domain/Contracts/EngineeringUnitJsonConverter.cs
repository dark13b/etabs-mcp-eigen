using System.Text.Json;
using System.Text.Json.Serialization;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.Domain.Contracts;

public sealed class EngineeringUnitJsonConverter : JsonConverter<EngineeringUnit>
{
    public override EngineeringUnit Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var symbol = reader.GetString();
        return symbol is not null && EngineeringUnitSymbols.TryParse(symbol, out var unit)
            ? unit
            : throw new JsonException($"Unsupported engineering unit symbol: {symbol}.");
    }

    public override void Write(Utf8JsonWriter writer, EngineeringUnit value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToSymbol());
}
