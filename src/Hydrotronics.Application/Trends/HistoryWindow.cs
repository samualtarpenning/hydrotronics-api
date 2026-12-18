using Hydrotronics.Application.Exceptions;

namespace Hydrotronics.Application.Trends;

public static class HistoryWindow
{
    public static (DateTimeOffset From, DateTimeOffset To, string? Range, string? Day) Resolve(
        DateTimeOffset now,
        TimeZoneInfo zone,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? range,
        string? day)
    {
        if (string.IsNullOrWhiteSpace(range))
        {
            var end = to ?? now;
            var start = from ?? end.AddHours(-24);
            if (end < start)
            {
                throw new AppValidationException("History 'to' is before 'from'.");
            }

            return (start, end, null, null);
        }

        var normalized = range.Trim().ToLowerInvariant();
        var span = normalized switch
        {
            "24h" => TimeSpan.FromHours(24),
            "7d" => TimeSpan.FromDays(7),
            "30d" => TimeSpan.FromDays(30),
            _ => throw new AppValidationException($"Unknown history range '{range}'.")
        };
        var calendar = string.Equals(day, "calendar", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(day) && !calendar && !string.Equals(day, "rolling", StringComparison.OrdinalIgnoreCase))
        {
            throw new AppValidationException($"Unknown history day mode '{day}'.");
        }

        if (calendar && normalized == "24h")
        {
            var local = TimeZoneInfo.ConvertTime(now, zone);
            var startLocal = DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified);
            var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(startLocal, zone), TimeSpan.Zero);
            return (start, start.AddDays(1), normalized, "calendar");
        }

        return (now - span, now, normalized, "rolling");
    }
}

public readonly record struct ActuatorSample(DateTimeOffset At, bool On);

public static class ActuatorRuns
{
    public static List<(DateTimeOffset From, DateTimeOffset To)> Build(IEnumerable<ActuatorSample> samples, DateTimeOffset windowStart, DateTimeOffset windowEnd)
    {
        var ordered = samples.OrderBy(sample => sample.At).ToList();
        var on = false;
        foreach (var sample in ordered.Where(sample => sample.At <= windowStart))
        {
            on = sample.On;
        }

        var cursor = windowStart;
        var runs = new List<(DateTimeOffset From, DateTimeOffset To)>();
        foreach (var sample in ordered.Where(sample => sample.At > windowStart && sample.At < windowEnd))
        {
            if (on)
            {
                runs.Add((cursor, sample.At));
            }

            on = sample.On;
            cursor = sample.At;
        }

        if (on && cursor < windowEnd)
        {
            runs.Add((cursor, windowEnd));
        }

        return runs;
    }
}
