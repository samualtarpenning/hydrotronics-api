using Hydrotronics.Domain;

namespace Hydrotronics.Application.Control;

public static class ScheduleWindow
{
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

    public static bool InWindow(LocalClock clock, Weekday days, TimeOnly start, TimeOnly end)
        => Weekdays.Includes(days, clock.Day) && Contains(clock.Time, start, end);

    public static int DurationSeconds(TimeOnly start, TimeOnly end)
    {
        if (start == end)
        {
            return 0;
        }

        if (start < end)
        {
            return (int)(end.ToTimeSpan() - start.ToTimeSpan()).TotalSeconds;
        }

        return (int)(TimeSpan.FromHours(24) - (start.ToTimeSpan() - end.ToTimeSpan())).TotalSeconds;
    }

    public static int SecondsUntil(TimeOnly now, TimeOnly target)
    {
        var delta = target.ToTimeSpan() - now.ToTimeSpan();
        if (delta <= TimeSpan.Zero)
        {
            delta += TimeSpan.FromHours(24);
        }

        return (int)delta.TotalSeconds;
    }
}

public static class PhotoperiodWindow
{
    public static (TimeOnly Start, TimeOnly End) FromHours(TimeOnly start, double hours)
    {
        if (hours <= 0)
        {
            return (start, start);
        }

        if (hours >= 24)
        {
            return (start, start.Add(TimeSpan.FromMinutes(-1)));
        }

        var end = start.Add(TimeSpan.FromMinutes(Math.Round(hours * 60)));
        return (start, end);
    }
}

public static class IrrigationCycle
{
    public static int OffSeconds(int windowSeconds, int eventsPerDay, int onSeconds)
    {
        if (eventsPerDay < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(eventsPerDay));
        }

        if (onSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(onSeconds));
        }

        var period = Math.Max(onSeconds + 60, windowSeconds / eventsPerDay);
        return period - onSeconds;
    }
}

public static class TimerMath
{
    public static bool IsActive(DateTimeOffset endsAt, DateTimeOffset? cancelledAt, DateTimeOffset now)
        => cancelledAt is null && endsAt > now;

    public static int RemainingSeconds(DateTimeOffset endsAt, DateTimeOffset now)
    {
        if (endsAt <= now)
        {
            return 0;
        }

        return (int)Math.Ceiling((endsAt - now).TotalSeconds);
    }

    public static DateTimeOffset Extend(DateTimeOffset endsAt, TimeSpan additional) => endsAt + additional;
}
