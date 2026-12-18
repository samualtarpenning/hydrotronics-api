using Hydrotronics.Domain;

namespace Hydrotronics.Application.Alerts;

public static class ParameterSensors
{
    public static bool IsMeasurable(string parameterKey, IReadOnlySet<SensorMetric> installed) => parameterKey switch
    {
        "air_temp_day_c" or "air_temp_night_c" or "air_temp_24h_avg_c" => installed.Contains(SensorMetric.Temperature),
        "rh_day_pct" or "rh_night_pct" => installed.Contains(SensorMetric.Humidity),
        "vpd_day_kpa" or "vpd_night_kpa" => installed.Contains(SensorMetric.Temperature) && installed.Contains(SensorMetric.Humidity),
        "ph" => installed.Contains(SensorMetric.Ph),
        "ec_ms_cm" => installed.Contains(SensorMetric.Ec),
        "drain_ec_ms_cm" => installed.Contains(SensorMetric.DrainEc),
        "do_mg_l" => installed.Contains(SensorMetric.DissolvedOxygen),
        "co2_ppm" => installed.Contains(SensorMetric.Co2),
        "voc_index" => installed.Contains(SensorMetric.VocIndex),
        "solution_temp_c" => installed.Contains(SensorMetric.SolutionTemperature),
        "substrate_temp_c" => installed.Contains(SensorMetric.SubstrateTemperature),
        "reservoir_level_pct" => installed.Contains(SensorMetric.ReservoirLevel),
        "nft_flow_l_min" => installed.Contains(SensorMetric.FlowRate),
        "ppfd_umol" or "dli_mol" => installed.Contains(SensorMetric.Ppfd),
        _ => false
    };

    public static DayPhase PhaseOf(string parameterKey)
    {
        if (parameterKey.Contains("_day_", StringComparison.Ordinal))
        {
            return DayPhase.Day;
        }

        if (parameterKey.Contains("_night_", StringComparison.Ordinal))
        {
            return DayPhase.Night;
        }

        return DayPhase.Any;
    }

    public static SensorMetric? PrimaryMetric(string parameterKey) => parameterKey switch
    {
        "air_temp_day_c" or "air_temp_night_c" or "air_temp_24h_avg_c" => SensorMetric.Temperature,
        "rh_day_pct" or "rh_night_pct" => SensorMetric.Humidity,
        "vpd_day_kpa" or "vpd_night_kpa" => SensorMetric.Vpd,
        "ph" => SensorMetric.Ph,
        "ec_ms_cm" => SensorMetric.Ec,
        "drain_ec_ms_cm" => SensorMetric.DrainEc,
        "do_mg_l" => SensorMetric.DissolvedOxygen,
        "co2_ppm" => SensorMetric.Co2,
        "voc_index" => SensorMetric.VocIndex,
        "solution_temp_c" => SensorMetric.SolutionTemperature,
        "substrate_temp_c" => SensorMetric.SubstrateTemperature,
        "reservoir_level_pct" => SensorMetric.ReservoirLevel,
        "nft_flow_l_min" => SensorMetric.FlowRate,
        "ppfd_umol" or "dli_mol" => SensorMetric.Ppfd,
        _ => null
    };

    public static bool PhaseApplies(DayPhase phase, bool isDay) => phase switch
    {
        DayPhase.Day => isDay,
        DayPhase.Night => !isDay,
        _ => true
    };
}
