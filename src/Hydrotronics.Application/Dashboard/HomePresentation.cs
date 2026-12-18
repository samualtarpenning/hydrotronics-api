using Hydrotronics.Domain;

namespace Hydrotronics.Application.Dashboard;

public sealed record HomeMetricReading(double? Value, bool Faulted, bool DeviceOffline, DateTimeOffset? RecordedAt);

public sealed record HomeMetricBounds(
    double? Target,
    double? RangeLow,
    double? RangeHigh,
    double? WarnLow,
    double? WarnHigh,
    double? CritLow,
    double? CritHigh);

public sealed record HomeMetricEvaluation(
    string Status,
    string? Direction,
    double? BandPosition);

public static class HomePresentation
{
    public static readonly string[] TileOrder =
    [
        "temperature", "humidity", "vpd", "ph", "ec", "co2",
        "solutionTemperature", "reservoirLevel", "dissolvedOxygen"
    ];

    public static readonly string[] InventoryOrder = [..TileOrder, "dli"];

    public static SensorMetric? MetricOfTile(string tile) => tile switch
    {
        "temperature" => SensorMetric.Temperature,
        "humidity" => SensorMetric.Humidity,
        "vpd" => SensorMetric.Vpd,
        "ph" => SensorMetric.Ph,
        "ec" => SensorMetric.Ec,
        "co2" => SensorMetric.Co2,
        "solutionTemperature" => SensorMetric.SolutionTemperature,
        "reservoirLevel" => SensorMetric.ReservoirLevel,
        "dissolvedOxygen" => SensorMetric.DissolvedOxygen,
        _ => null
    };

    public static (string? DayKey, string? NightKey, string? AlwaysKey) ParameterKeys(string tile) => tile switch
    {
        "temperature" => ("air_temp_day_c", "air_temp_night_c", null),
        "humidity" => ("rh_day_pct", "rh_night_pct", null),
        "vpd" => ("vpd_day_kpa", "vpd_night_kpa", null),
        "ph" => (null, null, "ph"),
        "ec" => (null, null, "ec_ms_cm"),
        "co2" => (null, null, "co2_ppm"),
        "solutionTemperature" => (null, null, "solution_temp_c"),
        "reservoirLevel" => (null, null, "reservoir_level_pct"),
        "dissolvedOxygen" => (null, null, "do_mg_l"),
        "dli" => (null, null, "dli_mol"),
        _ => (null, null, null)
    };

    public static bool Installed(string tile, IReadOnlySet<SensorMetric> installed)
    {
        var metric = MetricOfTile(tile);
        if (metric is null)
        {
            return false;
        }

        if (metric == SensorMetric.Vpd)
        {
            return installed.Contains(SensorMetric.Temperature) && installed.Contains(SensorMetric.Humidity);
        }

        return installed.Contains(metric.Value);
    }

    public static HomeMetricEvaluation Evaluate(bool installed, HomeMetricReading? reading, HomeMetricBounds? bounds)
    {
        if (!installed)
        {
            return new HomeMetricEvaluation("notInstalled", null, null);
        }

        if (reading?.DeviceOffline == true)
        {
            return new HomeMetricEvaluation("offline", null, null);
        }

        if (reading is null || reading.Value is null)
        {
            return new HomeMetricEvaluation(reading?.Faulted == true ? "fault" : "noData", null, null);
        }

        if (reading.Faulted)
        {
            return new HomeMetricEvaluation("fault", null, Band(reading.Value, bounds));
        }

        var value = reading.Value.Value;
        if (bounds?.CritLow is double critLow && value < critLow)
        {
            return new HomeMetricEvaluation("critical", "low", Band(value, bounds));
        }

        if (bounds?.CritHigh is double critHigh && value > critHigh)
        {
            return new HomeMetricEvaluation("critical", "high", Band(value, bounds));
        }

        if (bounds?.WarnLow is double warnLow && value < warnLow)
        {
            return new HomeMetricEvaluation("low", "low", Band(value, bounds));
        }

        if (bounds?.WarnHigh is double warnHigh && value > warnHigh)
        {
            return new HomeMetricEvaluation("high", "high", Band(value, bounds));
        }

        return new HomeMetricEvaluation("ok", null, Band(value, bounds));
    }

    public static string Overall(IEnumerable<string> metricStatuses, IEnumerable<string> alertSeverities)
    {
        var metrics = metricStatuses.ToList();
        var alerts = alertSeverities.ToList();
        if (metrics.Contains("critical") || alerts.Contains("critical"))
        {
            return "critical";
        }

        if (metrics.Any(status => status is "low" or "high" or "fault") || alerts.Any(status => status is "warning" or "sensorFault" or "maintenance"))
        {
            return "warning";
        }

        return "ok";
    }

    public static string OverallText(string overall) => overall switch
    {
        "critical" => "Critical",
        "warning" => "Needs attention",
        _ => "All readings in range"
    };

    public static int BannerRank(string severity) => severity switch
    {
        "critical" => 4,
        "warning" => 3,
        "sensorFault" => 2,
        "maintenance" => 1,
        _ => 0
    };

    public static string StageShortName(string stageKey)
        => string.IsNullOrEmpty(stageKey) ? "" : char.ToUpperInvariant(stageKey[0]) + stageKey[1..];

    public static string BasisBadge(string? basis) => basis?.Trim().ToLowerInvariant() switch
    {
        "source" => "Source",
        "source-adapted" => "Adapted",
        "derived" => "Derived",
        "engineering judgment" => "EJ",
        _ => basis ?? ""
    };

    public static string Applies(string parameterKey)
    {
        if (parameterKey.Contains("_day_", StringComparison.Ordinal))
        {
            return "day";
        }

        if (parameterKey.Contains("_night_", StringComparison.Ordinal))
        {
            return "night";
        }

        return "always";
    }

    public static string? HeldReason(string? cutoffId, bool maxRunLatched, bool reservoirInstalled = false)
    {
        if (cutoffId == "leak-cut")
        {
            return "Pump held off: leak";
        }

        if (cutoffId == "lowlow-cut")
        {
            return reservoirInstalled ? "Pump held off: reservoir low" : "Pump held off: low-low cutoff";
        }

        if (!string.IsNullOrEmpty(cutoffId))
        {
            return $"Pump held off: {cutoffId}";
        }

        return maxRunLatched ? "Pump held off: max run time" : null;
    }

    private static double? Band(double? value, HomeMetricBounds? bounds)
    {
        if (value is not double sample || bounds?.RangeLow is not double low || bounds.RangeHigh is not double high || high <= low)
        {
            return null;
        }

        var position = (sample - low) / (high - low);
        return Math.Clamp(position, 0, 1);
    }
}
