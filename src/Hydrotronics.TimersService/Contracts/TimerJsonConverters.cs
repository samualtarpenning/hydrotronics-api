using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hydrotronics.TimersService.Contracts;

public sealed class LenientNullableGuidConverter : JsonConverter<Guid?>
{
    public override Guid? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.String:
                var text = reader.GetString();
                return Guid.TryParse(text, out var parsed) && parsed != Guid.Empty ? parsed : null;
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, Guid? value, JsonSerializerOptions options)
    {
        if (value is Guid id)
        {
            writer.WriteStringValue(id);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

public sealed class DaysOfWeekConverter : JsonConverter<List<string>?>
{
    public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("daysOfWeek must be an array.");
        }

        var days = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            days.Add(reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString() ?? "",
                JsonTokenType.Number when reader.TryGetInt32(out var number) => number.ToString(),
                _ => throw new JsonException("daysOfWeek entries must be day names or ISO numbers.")
            });
        }

        return days;
    }

    public override void Write(Utf8JsonWriter writer, List<string>? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartArray();
        foreach (var day in value)
        {
            writer.WriteStringValue(day);
        }

        writer.WriteEndArray();
    }
}
