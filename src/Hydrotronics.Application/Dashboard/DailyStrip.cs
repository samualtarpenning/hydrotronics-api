using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Application.Dashboard;

/// <summary>
/// Agreed Home cell-strip rule. noData when the local day has no valid reading. Otherwise critical when a critical alarm for that metric overlaps the day, otherwise warning when a warning overlaps the day, otherwise within.
/// </summary>
public static class DailyStrip
{
    public const int Length = 14;
    public const string Rule = "agreed";

    public static bool Overlaps(DateTimeOffset started, DateTimeOffset? ended, DateTimeOffset dayStart, DateTimeOffset dayEnd)
        => started < dayEnd && (ended is null || ended.Value > dayStart);

    public static List<DailyStatusDto> Build(DateOnly today, IReadOnlySet<DateOnly> daysWithReadings, IReadOnlySet<DateOnly> warningDays, IReadOnlySet<DateOnly> criticalDays)
    {
        var days = new List<DailyStatusDto>(Length);
        for (var offset = Length - 1; offset >= 0; offset--)
        {
            var date = today.AddDays(-offset);
            var status = !daysWithReadings.Contains(date)
                ? "noData"
                : criticalDays.Contains(date)
                    ? "critical"
                    : warningDays.Contains(date)
                        ? "warning"
                        : "within";
            days.Add(new DailyStatusDto { Date = date.ToString("yyyy-MM-dd"), Status = status });
        }

        return days;
    }
}
