using System.Globalization;
using Hydrotronics.TimersService.Exceptions;

namespace Hydrotronics.TimersService.Domain;

public static class TimeMath
{
    public static readonly TimeOnly DefaultPhotoperiodStart = new(6, 0, 0);
    public static readonly TimeOnly DefaultPhotoperiodEnd = new(22, 0, 0);

    public static TimeOnly ParseClock(string? text, string label)
    {
        if (!string.IsNullOrWhiteSpace(text)
            && TimeOnly.TryParseExact(text.Trim(), ["HH:mm:ss", "HH:mm", "H:mm:ss", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return time;
        }

        throw new TimersValidationException($"{label} must be HH:mm:ss.");
    }

    public static string FormatClock(TimeOnly time) => time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public static bool Contains(TimeOnly now, TimeOnly start, TimeOnly end)
    {
        if (start == end)
        {
            return false;
        }

        if (start < end)
        {
            return now >= start && now < end;
        }

        return now >= start || now < end;
    }

    public static bool Wraps(TimeOnly start, TimeOnly end) => start > end;

    public static int SecondsOfDay(TimeOnly time) => (int)time.ToTimeSpan().TotalSeconds;

    public static TimeOnly FromSeconds(int seconds)
    {
        var wrapped = ((seconds % 86400) + 86400) % 86400;
        return TimeOnly.FromTimeSpan(TimeSpan.FromSeconds(wrapped));
    }

    public static bool DayMatchesWindow(IReadOnlyList<string> days, DateOnly date, TimeOnly now, TimeOnly start, TimeOnly end)
    {
        if (!Wraps(start, end))
        {
            return DayNames.Includes(days, date.DayOfWeek) && Contains(now, start, end);
        }

        if (now >= start)
        {
            return DayNames.Includes(days, date.DayOfWeek);
        }

        if (now < end)
        {
            return DayNames.Includes(days, date.AddDays(-1).DayOfWeek);
        }

        return false;
    }
}
