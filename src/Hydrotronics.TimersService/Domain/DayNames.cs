using Hydrotronics.TimersService.Exceptions;

namespace Hydrotronics.TimersService.Domain;

public static class DayNames
{
    public static readonly string[] All =
    [
        "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"
    ];

    private static readonly Dictionary<string, DayOfWeek> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sunday"] = DayOfWeek.Sunday,
        ["sun"] = DayOfWeek.Sunday,
        ["monday"] = DayOfWeek.Monday,
        ["mon"] = DayOfWeek.Monday,
        ["tuesday"] = DayOfWeek.Tuesday,
        ["tue"] = DayOfWeek.Tuesday,
        ["wednesday"] = DayOfWeek.Wednesday,
        ["wed"] = DayOfWeek.Wednesday,
        ["thursday"] = DayOfWeek.Thursday,
        ["thu"] = DayOfWeek.Thursday,
        ["friday"] = DayOfWeek.Friday,
        ["fri"] = DayOfWeek.Friday,
        ["saturday"] = DayOfWeek.Saturday,
        ["sat"] = DayOfWeek.Saturday
    };

    public static List<string> Normalize(IReadOnlyList<string>? days)
    {
        if (days is null)
        {
            return [.. All];
        }

        if (days.Count == 0)
        {
            throw new TimersValidationException("daysOfWeek must include at least one day, or be omitted for every day.");
        }

        var set = new HashSet<DayOfWeek>();
        foreach (var day in days)
        {
            if (!TryParse(day, out var parsed))
            {
                throw new TimersValidationException($"Unknown day '{day}'.");
            }

            set.Add(parsed);
        }

        if (set.Count == 0)
        {
            throw new TimersValidationException("daysOfWeek must include at least one day, or be omitted for every day.");
        }

        return All.Where(name => set.Contains(Enum.Parse<DayOfWeek>(name))).ToList();
    }

    public static bool Includes(IReadOnlyList<string> days, DayOfWeek day)
        => days.Any(name => TryParse(name, out var parsed) && parsed == day);

    public static bool TryParse(string? value, out DayOfWeek day)
    {
        day = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        if (Aliases.TryGetValue(text, out day))
        {
            return true;
        }

        if (int.TryParse(text, out var number))
        {
            // ISO-8601: Monday=1 … Sunday=7. Also accept 0 as Sunday.
            day = number switch
            {
                0 or 7 => DayOfWeek.Sunday,
                1 => DayOfWeek.Monday,
                2 => DayOfWeek.Tuesday,
                3 => DayOfWeek.Wednesday,
                4 => DayOfWeek.Thursday,
                5 => DayOfWeek.Friday,
                6 => DayOfWeek.Saturday,
                _ => default
            };
            return number is >= 0 and <= 7;
        }

        return Enum.TryParse(text, ignoreCase: true, out day) && Enum.IsDefined(day);
    }
}
