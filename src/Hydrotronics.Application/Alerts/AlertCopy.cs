using System.Globalization;
using Hydrotronics.Domain;

namespace Hydrotronics.Application.Alerts;

public sealed record CropAlertCopy(string Title, string Detail, string Message, double? Threshold, string? TargetText);

public static class AlertCopy
{
    public static CropAlertCopy ForCrop(string parameterKey, string? unit, double? rangeLow, double? rangeHigh, double? warnLow, double? warnHigh, double? critLow, double? critHigh, LatchSeverity severity, AlarmDirection direction, DateTimeOffset? since, DateTimeOffset now)
    {
        var critical = severity == LatchSeverity.Critical;
        var bound = direction == AlarmDirection.Low
            ? critical ? critLow : warnLow
            : critical ? critHigh : warnHigh;
        var title = $"{ShortName(parameterKey)} {(direction == AlarmDirection.Low ? "low" : "high")}";
        var side = direction == AlarmDirection.Low ? "Below" : "Above";
        var level = critical ? "critical" : "warning";
        var shown = DisplayUnit(unit);
        var boundText = bound is double value
            ? string.IsNullOrEmpty(shown) ? Format(value) : $"{Format(value)} {shown}"
            : "the bound";
        var detail = $"{side} {level} {boundText} for {Duration(since ?? now, now)}";
        return new CropAlertCopy(title, detail, $"{title}. {detail}", bound, RangeText(rangeLow, rangeHigh, shown));
    }

    public static string FaultTitle(SensorMetric metric, SensorFaultKind kind)
    {
        var name = metric switch
        {
            SensorMetric.Ph => "pH probe",
            SensorMetric.Ec or SensorMetric.DrainEc => "EC probe",
            SensorMetric.DissolvedOxygen => "Dissolved oxygen probe",
            SensorMetric.Temperature => "Temperature sensor",
            SensorMetric.Humidity => "Humidity sensor",
            SensorMetric.SolutionTemperature => "Water temperature sensor",
            SensorMetric.ReservoirLevel => "Reservoir sensor",
            SensorMetric.Co2 => "CO2 sensor",
            SensorMetric.AirQuality => "Air quality sensor",
            SensorMetric.VocIndex => "VOC sensor",
            _ => "Sensor"
        };
        return kind == SensorFaultKind.Stale ? $"{name} not responding" : $"{name} fault";
    }

    public static string FaultDetail(SensorFaultKind kind) => kind switch
    {
        SensorFaultKind.Stale => "No valid reading within the stale limit.",
        SensorFaultKind.OutOfRange => "The latest sample is outside the plausible range.",
        SensorFaultKind.Stuck => "The reading has not moved.",
        SensorFaultKind.RateOfChange => "The reading changed faster than the allowed rate.",
        _ => kind.ToString()
    };

    public static string? AlarmWhen(double? low, double? high)
    {
        if (low is double lower && high is double upper)
        {
            return $"value < {Format(lower)} or value > {Format(upper)}";
        }

        if (low is double onlyLow)
        {
            return $"value < {Format(onlyLow)}";
        }

        return high is double onlyHigh ? $"value > {Format(onlyHigh)}" : null;
    }

    public static string? WithoutStage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        foreach (var suffix in new[] { " · Vegetative", " · Propagation", " · Flowering", " · Fruiting" })
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                return text[..^suffix.Length];
            }
        }

        return text;
    }

    public static string DisplayUnit(string? unit) => unit?.Trim() switch
    {
        "C" or "degC" or "°C" => "°C",
        "%" or "%RH" or "pct" => "%",
        "kPa" => "kPa",
        "pH" => "pH",
        "mS/cm" => "mS/cm",
        "ppm" => "ppm",
        "mg/L" => "mg/L",
        "mol" => "mol",
        null or "" => "",
        var other => other
    };

    public static string Duration(DateTimeOffset since, DateTimeOffset now)
    {
        var elapsed = now - since;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed.TotalSeconds < 60)
        {
            return $"{(int)elapsed.TotalSeconds} s";
        }

        var minutes = (int)elapsed.TotalMinutes;
        if (minutes < 60)
        {
            return $"{minutes} min";
        }

        var hours = minutes / 60;
        var remain = minutes % 60;
        return remain == 0 ? $"{hours} h" : $"{hours} h {remain} min";
    }

    private static string? RangeText(double? low, double? high, string unit)
    {
        if (low is not double lower || high is not double upper)
        {
            return null;
        }

        var range = $"{Format(lower)}–{Format(upper)}";
        return string.IsNullOrEmpty(unit) ? range : $"{range} {unit}";
    }

    private static string ShortName(string parameterKey) => parameterKey switch
    {
        "air_temp_day_c" or "air_temp_night_c" or "air_temp_24h_avg_c" => "Air temperature",
        "rh_day_pct" or "rh_night_pct" => "Humidity",
        "vpd_day_kpa" or "vpd_night_kpa" => "VPD",
        "ph" => "pH",
        "ec_ms_cm" or "drain_ec_ms_cm" => "EC",
        "co2_ppm" => "CO2",
        "solution_temp_c" or "substrate_temp_c" => "Water temperature",
        "reservoir_level_pct" => "Reservoir level",
        "do_mg_l" => "Dissolved oxygen",
        "dli_mol" or "ppfd_umol" => "DLI",
        _ => "Reading"
    };

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
