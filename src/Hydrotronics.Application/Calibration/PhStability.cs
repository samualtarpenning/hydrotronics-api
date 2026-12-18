using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Application.Calibration;

public static class PhStability
{
    public const int WindowSeconds = 60;
    public const int MinimumSamples = 3;
    public const double MaxDrift = 0.02;
    public const string Rule = "Stable when at least 3 valid pH samples in the last 60 seconds differ by at most 0.02 pH. Drift is the max minus the min in that window.";

    public static PhStabilityDto Evaluate(IReadOnlyList<double> values)
    {
        var dto = new PhStabilityDto
        {
            WindowSeconds = WindowSeconds,
            MinimumSamples = MinimumSamples,
            MaxDrift = MaxDrift,
            SampleCount = values.Count,
            DriftUnit = "pH",
            Rule = Rule
        };
        if (values.Count < MinimumSamples)
        {
            dto.Label = "Waiting for readings";
            return dto;
        }

        var drift = Math.Round(values.Max() - values.Min(), 4, MidpointRounding.AwayFromZero);
        dto.Drift = drift;
        dto.Stable = drift <= MaxDrift;
        dto.ReadyToCapture = dto.Stable;
        dto.Label = dto.Stable ? "Stable · ready to capture" : $"Drifting · {drift:0.00} pH";
        return dto;
    }
}
