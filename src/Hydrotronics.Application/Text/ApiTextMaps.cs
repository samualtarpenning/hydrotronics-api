using Hydrotronics.Application.Exceptions;
using Hydrotronics.Domain;

namespace Hydrotronics.Application.Text;

public static class ApiTextMaps
{
    public static string RoleToken(DeviceRole role) => role switch
    {
        DeviceRole.SensorNode => "sensor",
        DeviceRole.RelayNode => "relay",
        _ => "combined"
    };

    public static DeviceRole ParseRole(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "sensor" or "sensornode" => DeviceRole.SensorNode,
        "relay" or "relaynode" => DeviceRole.RelayNode,
        "combined" => DeviceRole.Combined,
        _ => throw new AppValidationException($"Unknown device role '{text}'.")
    };

    public static string Camel<TEnum>(TEnum value) where TEnum : struct, Enum
        => char.ToLowerInvariant(value.ToString()[0]) + value.ToString()[1..];

    public static TEnum ParseEnum<TEnum>(string? text, string label) where TEnum : struct, Enum
    {
        if (!string.IsNullOrWhiteSpace(text) && Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        throw new AppValidationException($"Unknown {label} '{text}'.");
    }

    public static Weekday ParseDays(IReadOnlyList<string>? days)
    {
        if (days is null)
        {
            return Weekday.All;
        }

        if (days.Count == 0)
        {
            throw new AppValidationException("Select at least one day.");
        }

        var mask = Weekday.None;
        foreach (var day in days)
        {
            if (!Enum.TryParse<DayOfWeek>(day, ignoreCase: true, out var dow))
            {
                throw new AppValidationException($"Unknown day '{day}'.");
            }

            mask |= Weekdays.From(dow);
        }

        return mask;
    }

    public static List<string> FormatDays(Weekday mask)
    {
        var list = new List<string>();
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            if (Weekdays.Includes(mask, day))
            {
                list.Add(day.ToString().ToLowerInvariant());
            }
        }

        return list;
    }

    public static TimeOnly ParseTime(string? text, string label)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && TimeOnly.TryParseExact(text.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], out var time))
        {
            return time;
        }

        throw new AppValidationException($"{label} must be HH:mm.");
    }

    public static string FormatTime(TimeOnly time) => time.ToString("HH:mm");
}
