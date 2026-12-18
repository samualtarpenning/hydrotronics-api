using Hydrotronics.Domain;

namespace Hydrotronics.Application.Aggregation;

public sealed record ReadingSample(
    Guid DeviceId,
    SensorMetric Metric,
    double Value,
    DateTimeOffset RecordedAt,
    ReadingQuality Quality);

public sealed record HourlyBucket(
    Guid DeviceId,
    SensorMetric Metric,
    DateTimeOffset HourStart,
    double Min,
    double Max,
    double Average,
    int SampleCount);

public static class HourlyAggregator
{
    public static IReadOnlyList<HourlyBucket> Aggregate(IEnumerable<ReadingSample> readings)
    {
        return readings
            .Where(r => r.Quality is ReadingQuality.Valid or ReadingQuality.Derived)
            .GroupBy(r => (r.DeviceId, r.Metric, Hour: FloorToHour(r.RecordedAt)))
            .Select(g => new HourlyBucket(
                g.Key.DeviceId,
                g.Key.Metric,
                g.Key.Hour,
                g.Min(x => x.Value),
                g.Max(x => x.Value),
                g.Average(x => x.Value),
                g.Count()))
            .OrderBy(b => b.HourStart)
            .ThenBy(b => b.Metric)
            .ToList();
    }

    public static DateTimeOffset FloorToHour(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }
}
