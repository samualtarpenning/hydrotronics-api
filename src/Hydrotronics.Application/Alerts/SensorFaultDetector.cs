using System.Text.Json;
using Hydrotronics.Domain;

namespace Hydrotronics.Application.Alerts;

public enum SensorFaultKind
{
    Stale,
    OutOfRange,
    Stuck,
    RateOfChange
}

public sealed record SamplePoint(DateTimeOffset At, double Value);

public sealed class SensorFaultPolicy
{
    public Dictionary<string, int> StaleSeconds { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, (double Min, double Max)> Plausible { get; init; } = new(StringComparer.Ordinal);
    public int StuckWindowMinutes { get; set; } = 60;
    public Dictionary<string, double> StuckMinChange { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> RatePerMinute { get; init; } = new(StringComparer.Ordinal);

    public int StaleFor(SensorMetric metric)
    {
        var key = metric switch
        {
            SensorMetric.Temperature or SensorMetric.Humidity => "air_temp_rh",
            SensorMetric.AirQuality => "air_quality",
            SensorMetric.Co2 => "co2",
            SensorMetric.Ph => "ph",
            SensorMetric.Ec or SensorMetric.DrainEc => "ec",
            SensorMetric.DissolvedOxygen => "do",
            SensorMetric.SolutionTemperature or SensorMetric.SubstrateTemperature => "solution_temp",
            SensorMetric.ReservoirLevel => "level",
            SensorMetric.FlowRate => "flow",
            _ => "air_temp_rh"
        };
        return StaleSeconds.TryGetValue(key, out var seconds) ? seconds : 120;
    }

    public (double? Min, double? Max) PlausibleFor(SensorMetric metric)
    {
        var key = metric switch
        {
            SensorMetric.Temperature => "air_temp_c",
            SensorMetric.Humidity => "rh_pct",
            SensorMetric.SolutionTemperature or SensorMetric.SubstrateTemperature => "solution_temp_c",
            SensorMetric.Ph => "ph",
            SensorMetric.Ec or SensorMetric.DrainEc => "ec_ms_cm",
            SensorMetric.DissolvedOxygen => "do_mg_l",
            SensorMetric.Co2 => "co2_ppm",
            SensorMetric.ReservoirLevel => "reservoir_level_pct",
            _ => ""
        };
        return key.Length > 0 && Plausible.TryGetValue(key, out var range) ? range : (null, null);
    }

    public double? RateFor(SensorMetric metric)
    {
        var key = metric switch
        {
            SensorMetric.Temperature => "air_temp_c",
            SensorMetric.Ph => "ph",
            SensorMetric.Ec or SensorMetric.DrainEc => "ec_ms_cm",
            SensorMetric.Co2 => "co2_ppm",
            _ => ""
        };
        return key.Length > 0 && RatePerMinute.TryGetValue(key, out var rate) ? rate : null;
    }

    public double StuckMinChangeFor(SensorMetric metric, SensorInterface iface)
    {
        var key = metric switch
        {
            SensorMetric.Temperature => "air_temp_c",
            SensorMetric.Ph => "ph",
            SensorMetric.Ec or SensorMetric.DrainEc => "ec_ms_cm",
            _ => ""
        };
        var configured = key.Length > 0 && StuckMinChange.TryGetValue(key, out var value) ? value : 0.05;
        if (iface == SensorInterface.Dht11 && metric is SensorMetric.Temperature or SensorMetric.Humidity)
        {
            return Math.Max(configured, 1);
        }

        return configured;
    }
}

public sealed record FaultInput(
    SensorMetric Metric,
    double? LatestValue,
    DateTimeOffset? LastValidAt,
    DateTimeOffset Now,
    DateTimeOffset AvailableSince,
    int StaleAfterSeconds,
    double? PlausibleMin,
    double? PlausibleMax,
    IReadOnlyList<SamplePoint> WindowSamples,
    bool ExpectChange,
    double StuckMinChange,
    int StuckWindowMinutes,
    double? MaxRatePerMinute);

public static class SensorFaultDetector
{
    /// <summary>
    /// Shortest span used when applying a per-minute rate limit.
    /// A 5-second poll of one 0.2 °F step is 0.111 °C, which is 1.33 °C/min if you
    /// divide by the gap. That is above the 1 °C/min air-temperature limit even
    /// though the sensor only moved one quantization tick. The limit is therefore
    /// applied across at least one minute when history is shorter than that, and
    /// against the sample about one minute earlier when history is longer.
    /// A jump that already exceeds a full minute of the limit is still a fault,
    /// as is a rise that exceeds the limit across a real minute or more.
    /// </summary>
    public static readonly TimeSpan MinimumRateWindow = TimeSpan.FromMinutes(1);

    public static SensorFaultKind? Detect(FaultInput input)
    {
        if (input.LatestValue is double value
            && ((input.PlausibleMin is double min && value < min) || (input.PlausibleMax is double max && value > max)))
        {
            return SensorFaultKind.OutOfRange;
        }

        if (input.MaxRatePerMinute is double rate && input.WindowSamples.Count >= 2)
        {
            var ordered = input.WindowSamples.OrderBy(sample => sample.At).ToList();
            var current = ordered[^1];
            if (IsRateOfChangeFault(ordered.Take(ordered.Count - 1).ToList(), current.At, current.Value, rate))
            {
                return SensorFaultKind.RateOfChange;
            }
        }

        var stale = input.LastValidAt is DateTimeOffset last
            ? (input.Now - last).TotalSeconds > input.StaleAfterSeconds
            : (input.Now - input.AvailableSince).TotalSeconds > input.StaleAfterSeconds;
        if (stale)
        {
            return SensorFaultKind.Stale;
        }

        if (input.ExpectChange && input.WindowSamples.Count >= 2)
        {
            var span = input.WindowSamples.Max(s => s.At) - input.WindowSamples.Min(s => s.At);
            if (span.TotalMinutes >= input.StuckWindowMinutes)
            {
                var delta = input.WindowSamples.Max(s => s.Value) - input.WindowSamples.Min(s => s.Value);
                if (delta < input.StuckMinChange)
                {
                    return SensorFaultKind.Stuck;
                }
            }
        }

        return null;
    }

    public static bool IsRateOfChangeFault(
        IReadOnlyList<SamplePoint> earlierSamples,
        DateTimeOffset currentAt,
        double currentValue,
        double ratePerMinute)
    {
        if (!double.IsFinite(ratePerMinute) || earlierSamples.Count == 0)
        {
            return false;
        }

        var earlier = earlierSamples.Where(sample => sample.At < currentAt).OrderBy(sample => sample.At).ToList();
        if (earlier.Count == 0)
        {
            return false;
        }

        var windowStart = currentAt - MinimumRateWindow;
        var baseline = earlier.LastOrDefault(sample => sample.At <= windowStart) ?? earlier[0];
        return IsImplausibleRate(baseline.At, baseline.Value, currentAt, currentValue, ratePerMinute);
    }

    public static bool IsImplausibleRate(
        DateTimeOffset previousAt,
        double previousValue,
        DateTimeOffset currentAt,
        double currentValue,
        double ratePerMinute)
    {
        var minutes = (currentAt - previousAt).TotalMinutes;
        if (minutes <= 0 || !double.IsFinite(minutes) || !double.IsFinite(ratePerMinute) || !double.IsFinite(previousValue) || !double.IsFinite(currentValue))
        {
            return false;
        }

        var span = Math.Max(minutes, MinimumRateWindow.TotalMinutes);
        return Math.Abs(currentValue - previousValue) / span > ratePerMinute;
    }
}

public static class SensorFaultPolicyParser
{
    public static SensorFaultPolicy Parse(JsonElement root)
    {
        var policy = new SensorFaultPolicy();
        if (root.TryGetProperty("stale_reading_s", out var stale) && stale.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in stale.EnumerateObject())
            {
                if (property.Name.StartsWith('_') || property.Value.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                policy.StaleSeconds[property.Name] = property.Value.GetInt32();
            }
        }

        if (root.TryGetProperty("plausible_range", out var plausible) && plausible.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in plausible.EnumerateObject())
            {
                if (property.Name.StartsWith('_') || property.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var items = property.Value.EnumerateArray().ToList();
                if (items.Count >= 2 && items[0].ValueKind == JsonValueKind.Number && items[1].ValueKind == JsonValueKind.Number)
                {
                    policy.Plausible[property.Name] = (items[0].GetDouble(), items[1].GetDouble());
                }
            }
        }

        if (root.TryGetProperty("stuck_value", out var stuck) && stuck.ValueKind == JsonValueKind.Object)
        {
            if (stuck.TryGetProperty("window_min", out var window) && window.ValueKind == JsonValueKind.Number)
            {
                policy.StuckWindowMinutes = window.GetInt32();
            }

            if (stuck.TryGetProperty("min_change", out var minChange) && minChange.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in minChange.EnumerateObject())
                {
                    if (!property.Name.StartsWith('_') && property.Value.ValueKind == JsonValueKind.Number)
                    {
                        policy.StuckMinChange[property.Name] = property.Value.GetDouble();
                    }
                }
            }
        }

        if (root.TryGetProperty("rate_of_change_limits_per_min", out var rate) && rate.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in rate.EnumerateObject())
            {
                if (!property.Name.StartsWith('_') && property.Value.ValueKind == JsonValueKind.Number)
                {
                    policy.RatePerMinute[property.Name] = property.Value.GetDouble();
                }
            }
        }

        return policy;
    }
}
