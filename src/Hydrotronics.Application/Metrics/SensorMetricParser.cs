using System.Text.Json;
using Hydrotronics.Domain;

namespace Hydrotronics.Application.Metrics;

public static class SensorMetricParser
{
    public static bool TryParse(string? text, out SensorMetric metric)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "temperature" or "temp" or "air_temp":
                metric = SensorMetric.Temperature;
                return true;
            case "humidity" or "rh":
                metric = SensorMetric.Humidity;
                return true;
            case "ph":
                metric = SensorMetric.Ph;
                return true;
            case "airquality" or "air_quality" or "aqi":
                metric = SensorMetric.AirQuality;
                return true;
            case "voc" or "voc_index" or "vocindex":
                metric = SensorMetric.VocIndex;
                return true;
            case "co2":
                metric = SensorMetric.Co2;
                return true;
            case "ec":
                metric = SensorMetric.Ec;
                return true;
            case "do" or "dissolved_oxygen" or "dissolvedoxygen":
                metric = SensorMetric.DissolvedOxygen;
                return true;
            case "solution_temp" or "solutiontemperature":
                metric = SensorMetric.SolutionTemperature;
                return true;
            case "substrate_temp" or "substratetemperature":
                metric = SensorMetric.SubstrateTemperature;
                return true;
            case "reservoir" or "reservoirlevel" or "level":
                metric = SensorMetric.ReservoirLevel;
                return true;
            case "flow" or "flowrate":
                metric = SensorMetric.FlowRate;
                return true;
            case "vpd":
                metric = SensorMetric.Vpd;
                return true;
            case "ppfd" or "par":
                metric = SensorMetric.Ppfd;
                return true;
            case "drain_ec" or "drainec":
                metric = SensorMetric.DrainEc;
                return true;
            default:
                metric = default;
                return false;
        }
    }

    public static string Canonical(SensorMetric metric) => JsonNamingPolicy.CamelCase.ConvertName(metric.ToString());

    public static string Unit(SensorMetric metric) => metric switch
    {
        SensorMetric.Temperature or SensorMetric.SolutionTemperature or SensorMetric.SubstrateTemperature => "C",
        SensorMetric.Humidity => "%",
        SensorMetric.Ph => "pH",
        SensorMetric.Ec or SensorMetric.DrainEc => "mS/cm",
        SensorMetric.DissolvedOxygen => "mg/L",
        SensorMetric.Co2 => "ppm",
        SensorMetric.VocIndex => "index",
        SensorMetric.AirQuality => "counts",
        SensorMetric.ReservoirLevel => "%",
        SensorMetric.FlowRate => "L/min",
        SensorMetric.Vpd => "kPa",
        SensorMetric.Ppfd => "umol/m2/s",
        _ => ""
    };

    /// <summary>
    /// Unit written on a stored sample. Air quality is always counts, including when the node omits a unit or sends ppm or index.
    /// </summary>
    public static string StoredUnit(SensorMetric metric, string? sent)
    {
        if (metric == SensorMetric.AirQuality)
        {
            return Unit(metric);
        }

        return string.IsNullOrWhiteSpace(sent) ? Unit(metric) : sent!;
    }

    public static IReadOnlyList<string> Names { get; } =
    [
        "temperature", "humidity", "ph", "airQuality", "voc", "co2", "ec", "dissolvedOxygen",
        "solutionTemperature", "substrateTemperature", "reservoirLevel", "flow", "vpd", "ppfd", "drainEc"
    ];
}
