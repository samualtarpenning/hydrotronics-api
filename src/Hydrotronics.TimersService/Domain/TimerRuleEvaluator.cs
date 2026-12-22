namespace Hydrotronics.TimersService.Domain;

public static class TimerRuleEvaluator
{
    public static Photoperiod ResolvePhotoperiod(IReadOnlyList<EvaluatedRule> rules, DateOnly date, TimeOnly time)
    {
        var lights = rules
            .Where(rule => rule.Enabled
                && rule.DeviceKind == DeviceKinds.Lights
                && rule.Mode == TimerModes.Window
                && rule.DesiredOn
                && rule.StartTime is not null
                && rule.EndTime is not null
                && TimeMath.DayMatchesWindow(rule.DaysOfWeek, date, time, rule.StartTime.Value, rule.EndTime.Value))
            .OrderByDescending(rule => rule.Priority)
            .ThenByDescending(rule => rule.UpdatedAtUtc)
            .ThenBy(rule => rule.Id)
            .FirstOrDefault();

        if (lights?.StartTime is TimeOnly start && lights.EndTime is TimeOnly end)
        {
            return new Photoperiod(start, end);
        }

        var daytime = rules
            .Where(rule => rule.Enabled
                && rule.DeviceKind == DeviceKinds.Lights
                && rule.Mode == TimerModes.Window
                && rule.DesiredOn
                && rule.StartTime is not null
                && rule.EndTime is not null
                && DayNames.Includes(rule.DaysOfWeek, date.DayOfWeek))
            .OrderByDescending(rule => rule.Priority)
            .ThenByDescending(rule => rule.UpdatedAtUtc)
            .FirstOrDefault();

        if (daytime?.StartTime is TimeOnly dayStart && daytime.EndTime is TimeOnly dayEnd)
        {
            return new Photoperiod(dayStart, dayEnd);
        }

        return new Photoperiod(TimeMath.DefaultPhotoperiodStart, TimeMath.DefaultPhotoperiodEnd);
    }

    public static RuleContribution Contribute(EvaluatedRule rule, DateOnly date, TimeOnly time, Photoperiod photoperiod)
    {
        if (!rule.Enabled)
        {
            return default;
        }

        if (rule.Mode == TimerModes.Window)
        {
            if (rule.StartTime is not TimeOnly start || rule.EndTime is not TimeOnly end)
            {
                return default;
            }

            if (!TimeMath.DayMatchesWindow(rule.DaysOfWeek, date, time, start, end))
            {
                return default;
            }

            return new RuleContribution(true, rule.DesiredOn, rule.Id, rule.Name, rule.Mode, rule.Priority, rule.UpdatedAtUtc);
        }

        if (rule.Mode != TimerModes.Interval || rule.OnSeconds < 1 || rule.OffSeconds < 1)
        {
            return default;
        }

        if (!TryIntervalWindow(rule, date, time, photoperiod, out var windowStart, out var windowEnd, out var windowDate))
        {
            return default;
        }

        var elapsed = ElapsedSeconds(windowDate, windowStart, date, time);
        var period = rule.OnSeconds + rule.OffSeconds;
        var into = elapsed % period;
        var on = into < rule.OnSeconds;
        return new RuleContribution(true, on, rule.Id, rule.Name, rule.Mode, rule.Priority, rule.UpdatedAtUtc);
    }

    public static RuleContribution? Winner(IEnumerable<EvaluatedRule> rules, string deviceKind, DateOnly date, TimeOnly time, Photoperiod photoperiod)
    {
        RuleContribution? winner = null;
        foreach (var rule in rules.Where(item => item.DeviceKind == deviceKind))
        {
            var contribution = Contribute(rule, date, time, photoperiod);
            if (!contribution.Applies)
            {
                continue;
            }

            if (winner is null || Beats(contribution, winner.Value))
            {
                winner = contribution;
            }
        }

        return winner;
    }

    public static bool Beats(RuleContribution candidate, RuleContribution current)
    {
        if (candidate.Priority != current.Priority)
        {
            return candidate.Priority > current.Priority;
        }

        if (candidate.UpdatedAtUtc != current.UpdatedAtUtc)
        {
            return candidate.UpdatedAtUtc > current.UpdatedAtUtc;
        }

        return candidate.RuleId.CompareTo(current.RuleId) < 0;
    }

    public static List<(int StartSecond, int EndSecond, RuleContribution Contribution)> PreviewDay(
        IReadOnlyList<EvaluatedRule> rules,
        string deviceKind,
        DateOnly date)
    {
        var edges = new SortedSet<int> { 0, 86400 };
        var photoperiodNoon = ResolvePhotoperiod(rules, date, new TimeOnly(12, 0, 0));
        AddPhotoperiodEdges(edges, photoperiodNoon);

        foreach (var rule in rules.Where(item => item.Enabled && item.DeviceKind == deviceKind || item.DeviceKind == DeviceKinds.Lights))
        {
            AddRuleEdges(edges, rule, date, rules);
        }

        var points = edges.ToList();
        var raw = new List<(int StartSecond, int EndSecond, RuleContribution Contribution)>();
        for (var i = 0; i < points.Count - 1; i++)
        {
            var start = points[i];
            var end = points[i + 1];
            if (end <= start)
            {
                continue;
            }

            var time = TimeMath.FromSeconds(start);
            var photoperiod = ResolvePhotoperiod(rules, date, time);
            var winner = Winner(rules, deviceKind, date, time, photoperiod);
            if (winner is { Applies: true } contribution)
            {
                raw.Add((start, end, contribution));
            }
        }

        return Merge(raw);
    }

    public static bool Overlaps(EvaluatedRule left, EvaluatedRule right)
    {
        if (left.DeviceKind != right.DeviceKind)
        {
            return false;
        }

        for (var day = 0; day < 7; day++)
        {
            var date = new DateOnly(2026, 1, 4).AddDays(day); // Sunday-based sample week
            var leftCover = CoverageSeconds(left, date);
            var rightCover = CoverageSeconds(right, date);
            if (leftCover.Overlaps(rightCover) || leftCover.Any(second => rightCover.Contains(second)))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<int> CoverageSeconds(EvaluatedRule rule, DateOnly date)
    {
        var covered = new HashSet<int>();
        if (rule.Mode == TimerModes.Window && rule.StartTime is TimeOnly start && rule.EndTime is TimeOnly end)
        {
            for (var second = 0; second < 86400; second++)
            {
                if (TimeMath.DayMatchesWindow(rule.DaysOfWeek, date, TimeMath.FromSeconds(second), start, end))
                {
                    covered.Add(second);
                }
            }

            return covered;
        }

        if (rule.Mode != TimerModes.Interval)
        {
            return covered;
        }

        var photoperiod = new Photoperiod(TimeMath.DefaultPhotoperiodStart, TimeMath.DefaultPhotoperiodEnd);
        for (var second = 0; second < 86400; second++)
        {
            if (TryIntervalWindow(rule, date, TimeMath.FromSeconds(second), photoperiod, out _, out _, out _))
            {
                covered.Add(second);
            }
        }

        return covered;
    }

    private static bool TryIntervalWindow(
        EvaluatedRule rule,
        DateOnly date,
        TimeOnly time,
        Photoperiod photoperiod,
        out TimeOnly windowStart,
        out TimeOnly windowEnd,
        out DateOnly windowDate)
    {
        windowStart = TimeOnly.MinValue;
        windowEnd = TimeOnly.MinValue;
        windowDate = date;

        TimeOnly start;
        TimeOnly end;
        var allDay = false;
        if (rule.FollowPhotoperiod)
        {
            start = photoperiod.Start;
            end = photoperiod.End;
        }
        else if (rule.WindowStart is TimeOnly customStart && rule.WindowEnd is TimeOnly customEnd)
        {
            start = customStart;
            end = customEnd;
        }
        else
        {
            allDay = true;
            start = TimeOnly.MinValue;
            end = TimeOnly.MinValue;
        }

        if (allDay)
        {
            if (!DayNames.Includes(rule.DaysOfWeek, date.DayOfWeek))
            {
                return false;
            }

            windowStart = TimeOnly.MinValue;
            windowEnd = TimeOnly.MinValue;
            windowDate = date;
            return true;
        }

        if (!TimeMath.DayMatchesWindow(rule.DaysOfWeek, date, time, start, end))
        {
            return false;
        }

        windowStart = start;
        windowEnd = end;
        windowDate = TimeMath.Wraps(start, end) && time < end ? date.AddDays(-1) : date;
        return true;
    }

    private static int ElapsedSeconds(DateOnly windowDate, TimeOnly windowStart, DateOnly date, TimeOnly time)
    {
        var start = windowDate.ToDateTime(windowStart);
        var now = date.ToDateTime(time);
        var elapsed = (int)(now - start).TotalSeconds;
        return Math.Max(0, elapsed);
    }

    private static void AddPhotoperiodEdges(SortedSet<int> edges, Photoperiod photoperiod)
    {
        edges.Add(TimeMath.SecondsOfDay(photoperiod.Start));
        if (photoperiod.End != TimeOnly.MinValue)
        {
            edges.Add(TimeMath.SecondsOfDay(photoperiod.End) == 0 ? 86400 : TimeMath.SecondsOfDay(photoperiod.End));
        }
    }

    private static void AddRuleEdges(SortedSet<int> edges, EvaluatedRule rule, DateOnly date, IReadOnlyList<EvaluatedRule> allRules)
    {
        if (rule.Mode == TimerModes.Window && rule.StartTime is TimeOnly start && rule.EndTime is TimeOnly end)
        {
            AddWindowEdges(edges, rule.DaysOfWeek, date, start, end);
            return;
        }

        if (rule.Mode != TimerModes.Interval || rule.OnSeconds < 1 || rule.OffSeconds < 1)
        {
            return;
        }

        var period = rule.OnSeconds + rule.OffSeconds;
        for (var second = 0; second < 86400; second++)
        {
            var time = TimeMath.FromSeconds(second);
            var photoperiod = ResolvePhotoperiod(allRules, date, time);
            if (!TryIntervalWindow(rule, date, time, photoperiod, out var windowStart, out _, out var windowDate))
            {
                continue;
            }

            var elapsed = ElapsedSeconds(windowDate, windowStart, date, time);
            var into = elapsed % period;
            if (into == 0 || into == rule.OnSeconds)
            {
                edges.Add(second);
            }
        }
    }

    private static void AddWindowEdges(SortedSet<int> edges, IReadOnlyList<string> days, DateOnly date, TimeOnly start, TimeOnly end)
    {
        if (!TimeMath.Wraps(start, end))
        {
            if (DayNames.Includes(days, date.DayOfWeek))
            {
                edges.Add(TimeMath.SecondsOfDay(start));
                edges.Add(TimeMath.SecondsOfDay(end) == 0 ? 86400 : TimeMath.SecondsOfDay(end));
            }

            return;
        }

        if (DayNames.Includes(days, date.AddDays(-1).DayOfWeek))
        {
            edges.Add(0);
            edges.Add(TimeMath.SecondsOfDay(end) == 0 ? 86400 : TimeMath.SecondsOfDay(end));
        }

        if (DayNames.Includes(days, date.DayOfWeek))
        {
            edges.Add(TimeMath.SecondsOfDay(start));
            edges.Add(86400);
        }
    }

    private static List<(int StartSecond, int EndSecond, RuleContribution Contribution)> Merge(
        List<(int StartSecond, int EndSecond, RuleContribution Contribution)> raw)
    {
        var merged = new List<(int StartSecond, int EndSecond, RuleContribution Contribution)>();
        foreach (var item in raw)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                if (last.EndSecond == item.StartSecond
                    && last.Contribution.RuleId == item.Contribution.RuleId
                    && last.Contribution.DesiredOn == item.Contribution.DesiredOn
                    && last.Contribution.Mode == item.Contribution.Mode)
                {
                    merged[^1] = (last.StartSecond, item.EndSecond, last.Contribution);
                    continue;
                }
            }

            merged.Add(item);
        }

        return merged;
    }
}
