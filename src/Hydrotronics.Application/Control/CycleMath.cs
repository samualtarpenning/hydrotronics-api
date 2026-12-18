using Hydrotronics.Domain;

namespace Hydrotronics.Application.Control;

public readonly record struct CyclePhase(bool InWindow, bool On, int? RemainingSeconds);

public static class CycleMath
{
    public static CyclePhase Evaluate(LocalClock clock, DateTimeOffset nowUtc, CycleSignal cycle)
    {
        if (!cycle.Enabled || !Weekdays.Includes(cycle.Days, clock.Day))
        {
            return new CyclePhase(false, false, null);
        }

        var hasWindow = cycle.WindowStart is not null && cycle.WindowEnd is not null;
        if (hasWindow && !ScheduleWindow.Contains(clock.Time, cycle.WindowStart!.Value, cycle.WindowEnd!.Value))
        {
            return new CyclePhase(false, false, ScheduleWindow.SecondsUntil(clock.Time, cycle.WindowStart!.Value));
        }

        if (cycle.OnSeconds <= 0)
        {
            return new CyclePhase(true, false, null);
        }

        var period = (long)cycle.OnSeconds + Math.Max(0, cycle.OffSeconds);
        if (period <= 0)
        {
            return new CyclePhase(true, false, null);
        }

        long elapsed;
        if (hasWindow)
        {
            var startDt = clock.Date.ToDateTime(cycle.WindowStart!.Value);
            var nowDt = clock.Date.ToDateTime(clock.Time);
            if (nowDt < startDt)
            {
                startDt = startDt.AddDays(-1);
            }

            elapsed = (long)(nowDt - startDt).TotalSeconds;
            if (elapsed < 0)
            {
                elapsed = 0;
            }
        }
        else
        {
            elapsed = (long)Math.Floor((nowUtc - cycle.AnchorUtc).TotalSeconds);
            if (elapsed < 0)
            {
                return new CyclePhase(true, false, (int)Math.Ceiling((cycle.AnchorUtc - nowUtc).TotalSeconds));
            }
        }

        var into = elapsed % period;
        var on = into < cycle.OnSeconds;
        var phaseRemaining = on ? cycle.OnSeconds - (int)into : (int)(period - into);
        var remaining = phaseRemaining;
        if (hasWindow)
        {
            remaining = Math.Min(phaseRemaining, ScheduleWindow.SecondsUntil(clock.Time, cycle.WindowEnd!.Value));
        }

        return new CyclePhase(true, on, remaining);
    }
}
