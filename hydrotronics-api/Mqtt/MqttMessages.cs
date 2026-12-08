using System.Globalization;
using System.Text.Json;
using HydrotronicsApi.Garden;

namespace HydrotronicsApi.Mqtt;

public sealed record InboundUpdate(
    string? NodeId,
    IReadOnlyDictionary<string, double>? Moisture,
    double? ReservoirPercent,
    IReadOnlyDictionary<string, bool>? Lights)
{
    public static readonly InboundUpdate None = new(null, null, null, null);
}

public static class MqttMessages
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static (string Topic, string Payload) PumpCommand(string prefix, string? levelId)
    {
        var payload = JsonSerializer.Serialize(new PumpCommandBody(levelId is not null, levelId), Json);
        return ($"{Normalize(prefix)}/reservoir/pump/set", payload);
    }

    public static (string Topic, string Payload) LightCommand(string prefix, string levelId, bool on)
    {
        var payload = JsonSerializer.Serialize(new LightCommandBody(on), Json);
        return ($"{Normalize(prefix)}/lights/{levelId}/set", payload);
    }

    public static InboundUpdate Parse(string? topic, string? payload, string? topicPrefix)
    {
        var prefix = Normalize(topicPrefix);
        var text = (topic ?? "").Trim().Trim('/');
        if (prefix.Length == 0 || !text.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            return InboundUpdate.None;

        var parts = text[(prefix.Length + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts[^1].Equals("set", StringComparison.OrdinalIgnoreCase))
            return InboundUpdate.None;

        var node = parts[0].ToLowerInvariant() switch
        {
            "tower" => "tower",
            "reservoir" => "reservoir",
            "lights" => "lights",
            _ => null,
        };
        if (node is null)
            return InboundUpdate.None;

        var body = payload ?? "";
        return node switch
        {
            "tower" => ParseTower(parts, body),
            "reservoir" => ParseReservoir(parts, body),
            _ => ParseLights(parts, body),
        };
    }

    public static string Normalize(string? prefix)
    {
        var text = (prefix ?? "").Trim().Trim('/');
        return text.Length == 0 ? "hydrotronics" : text;
    }

    private static InboundUpdate ParseTower(string[] parts, string body)
    {
        if (parts.Length == 2 && parts[1].Equals("moisture", StringComparison.OrdinalIgnoreCase))
            return new InboundUpdate("tower", ReadMoistureObject(body), null, null);

        if (parts.Length == 3 && parts[2].Equals("moisture", StringComparison.OrdinalIgnoreCase))
        {
            var id = PlantingLevels.Canonical(parts[1]);
            if (id is not null && TryReadNumber(body, out var value, "moisture", "value"))
            {
                return new InboundUpdate(
                    "tower",
                    new Dictionary<string, double> { [id] = value },
                    null,
                    null);
            }

            return new InboundUpdate("tower", null, null, null);
        }

        return new InboundUpdate("tower", null, null, null);
    }

    private static InboundUpdate ParseReservoir(string[] parts, string body)
    {
        if (parts.Length == 2 && parts[1].Equals("level", StringComparison.OrdinalIgnoreCase)
            && TryReadNumber(body, out var value, "levelPercent", "percent", "level", "value"))
        {
            return new InboundUpdate("reservoir", null, value, null);
        }

        return new InboundUpdate("reservoir", null, null, null);
    }

    private static InboundUpdate ParseLights(string[] parts, string body)
    {
        if (parts.Length == 2 && parts[1].Equals("state", StringComparison.OrdinalIgnoreCase))
            return new InboundUpdate("lights", null, null, ReadLightObject(body));

        if (parts.Length == 3 && parts[2].Equals("state", StringComparison.OrdinalIgnoreCase))
        {
            var id = PlantingLevels.Canonical(parts[1]);
            if (id is not null && TryReadBool(body, out var on, "on"))
            {
                return new InboundUpdate(
                    "lights",
                    null,
                    null,
                    new Dictionary<string, bool> { [id] = on });
            }

            return new InboundUpdate("lights", null, null, null);
        }

        return new InboundUpdate("lights", null, null, null);
    }

    private static Dictionary<string, double>? ReadMoistureObject(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            var root = doc.RootElement;
            if (TryProperty(root, "levels", out var levels) && levels.ValueKind == JsonValueKind.Object)
                root = levels;

            var found = new Dictionary<string, double>();
            foreach (var prop in root.EnumerateObject())
            {
                var id = PlantingLevels.Canonical(prop.Name);
                if (id is null || !TryElementNumber(prop.Value, out var value))
                    continue;

                found[id] = value;
            }

            return found.Count == 0 ? null : found;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, bool>? ReadLightObject(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            var found = new Dictionary<string, bool>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var id = PlantingLevels.Canonical(prop.Name);
                if (id is null || !TryElementBool(prop.Value, out var on))
                    continue;

                found[id] = on;
            }

            return found.Count == 0 ? null : found;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryReadNumber(string body, out double value, params string[] names)
    {
        value = 0;
        var text = body.Trim();
        if (text.Length == 0)
            return false;

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return true;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Number && root.TryGetDouble(out value))
                return true;

            if (root.ValueKind == JsonValueKind.String
                && double.TryParse(root.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            if (root.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var name in names)
            {
                if (!TryProperty(root, name, out var element))
                    continue;

                if (TryElementNumber(element, out value))
                    return true;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }

    private static bool TryReadBool(string body, out bool value, params string[] names)
    {
        value = false;
        var text = body.Trim();
        if (TryPlainBool(text, out value))
            return true;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (TryElementBool(root, out value) && root.ValueKind is not JsonValueKind.Object)
                return true;

            if (root.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var name in names)
            {
                if (TryProperty(root, name, out var element) && TryElementBool(element, out value))
                    return true;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }

    private static bool TryElementNumber(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value))
            return true;

        if (element.ValueKind == JsonValueKind.String
            && double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryElementBool(JsonElement element, out bool value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                value = false;
                return true;
            case JsonValueKind.Number when element.TryGetInt32(out var number):
                value = number != 0;
                return true;
            case JsonValueKind.String:
                return TryPlainBool(element.GetString(), out value);
            default:
                value = false;
                return false;
        }
    }

    private static bool TryPlainBool(string? text, out bool value)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "true" or "1" or "on":
                value = true;
                return true;
            case "false" or "0" or "off":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    private static bool TryProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private sealed record PumpCommandBody(bool On, string? LevelId);

    private sealed record LightCommandBody(bool On);
}
