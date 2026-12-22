using Hydrotronics.TimersService.Exceptions;

namespace Hydrotronics.TimersService.Domain;

public static class DayNames
{
    public static readonly string[] All =
    [
        "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"
    ];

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
            if (!Enum.TryParse<DayOfWeek>(day, ignoreCase: true, out var parsed))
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
        => days.Any(name => Enum.TryParse<DayOfWeek>(name, ignoreCase: true, out var parsed) && parsed == day);
}
