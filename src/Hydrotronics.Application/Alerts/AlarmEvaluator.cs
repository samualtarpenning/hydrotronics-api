namespace Hydrotronics.Application.Alerts;

public enum LatchSeverity
{
    Clear = 0,
    Warning = 1,
    Critical = 2
}

public enum AlarmDirection
{
    None = 0,
    Low = 1,
    High = 2
}

public enum AlarmTransition
{
    None,
    RaiseWarning,
    RaiseCritical,
    EscalateToCritical,
    DropToWarning,
    Clear
}

public readonly record struct ThresholdBand(double? Low, double? High);

public sealed record SetpointLimits(
    ThresholdBand Warning,
    ThresholdBand Critical,
    double Hysteresis,
    int WarningPersistenceSeconds,
    int CriticalPersistenceSeconds);

public sealed record AlarmMemory(
    LatchSeverity Severity,
    AlarmDirection Direction,
    DateTimeOffset? WarningSince,
    DateTimeOffset? CriticalSince)
{
    public static AlarmMemory Fresh() => new(LatchSeverity.Clear, AlarmDirection.None, null, null);
}

public sealed record AlarmEvaluation(AlarmMemory Memory, AlarmTransition Transition, string? Message);

public static class AlarmEvaluator
{
    public static AlarmEvaluation Evaluate(AlarmMemory previous, double value, SetpointLimits limits, DateTimeOffset now)
    {
        if (previous.Severity != LatchSeverity.Clear)
        {
            return EvaluateLatched(previous, value, limits, now);
        }

        var classified = Classify(value, limits);
        if (classified.Severity == LatchSeverity.Clear)
        {
            return new AlarmEvaluation(AlarmMemory.Fresh(), AlarmTransition.None, null);
        }

        var sameDirection = previous.Direction == classified.Direction;
        var warningSince = sameDirection ? previous.WarningSince ?? now : now;
        var criticalSince = classified.Severity == LatchSeverity.Critical
            ? (sameDirection ? previous.CriticalSince ?? now : now)
            : (DateTimeOffset?)null;

        if (classified.Severity == LatchSeverity.Critical
            && Elapsed(criticalSince!.Value, now) >= limits.CriticalPersistenceSeconds)
        {
            return new AlarmEvaluation(
                new AlarmMemory(LatchSeverity.Critical, classified.Direction, warningSince, criticalSince),
                AlarmTransition.RaiseCritical,
                "Critical.");
        }

        if (Elapsed(warningSince, now) >= limits.WarningPersistenceSeconds)
        {
            return new AlarmEvaluation(
                new AlarmMemory(LatchSeverity.Warning, classified.Direction, warningSince, criticalSince),
                AlarmTransition.RaiseWarning,
                "Warning.");
        }

        return new AlarmEvaluation(
            new AlarmMemory(LatchSeverity.Clear, classified.Direction, warningSince, criticalSince),
            AlarmTransition.None,
            null);
    }

    private static AlarmEvaluation EvaluateLatched(AlarmMemory previous, double value, SetpointLimits limits, DateTimeOffset now)
    {
        if (StillLatched(previous, value, limits))
        {
            var instant = Classify(value, limits);
            if (previous.Severity == LatchSeverity.Warning
                && instant.Severity == LatchSeverity.Critical
                && instant.Direction == previous.Direction)
            {
                var since = previous.CriticalSince ?? now;
                var tracked = previous with { CriticalSince = since };
                if (Elapsed(since, now) >= limits.CriticalPersistenceSeconds)
                {
                    return new AlarmEvaluation(
                        tracked with { Severity = LatchSeverity.Critical },
                        AlarmTransition.EscalateToCritical,
                        "Escalated to critical.");
                }

                return new AlarmEvaluation(tracked, AlarmTransition.None, null);
            }

            if (instant.Severity != LatchSeverity.Critical && previous.CriticalSince is not null)
            {
                return new AlarmEvaluation(previous with { CriticalSince = null }, AlarmTransition.None, null);
            }

            return new AlarmEvaluation(previous, AlarmTransition.None, null);
        }

        if (previous.Severity == LatchSeverity.Critical && WouldLatchWarning(previous.Direction, value, limits))
        {
            return new AlarmEvaluation(
                new AlarmMemory(LatchSeverity.Warning, previous.Direction, previous.WarningSince ?? now, null),
                AlarmTransition.DropToWarning,
                "Critical cleared; warning still latched.");
        }

        return new AlarmEvaluation(AlarmMemory.Fresh(), AlarmTransition.Clear, "Cleared.");
    }

    public static (LatchSeverity Severity, AlarmDirection Direction) Classify(double value, SetpointLimits limits)
    {
        if (limits.Critical.High is double criticalHigh && value > criticalHigh)
        {
            return (LatchSeverity.Critical, AlarmDirection.High);
        }

        if (limits.Critical.Low is double criticalLow && value < criticalLow)
        {
            return (LatchSeverity.Critical, AlarmDirection.Low);
        }

        if (limits.Warning.High is double warningHigh && value > warningHigh)
        {
            return (LatchSeverity.Warning, AlarmDirection.High);
        }

        if (limits.Warning.Low is double warningLow && value < warningLow)
        {
            return (LatchSeverity.Warning, AlarmDirection.Low);
        }

        return (LatchSeverity.Clear, AlarmDirection.None);
    }

    private static bool StillLatched(AlarmMemory previous, double value, SetpointLimits limits)
    {
        var band = previous.Severity == LatchSeverity.Critical ? limits.Critical : limits.Warning;
        if (previous.Direction == AlarmDirection.High && band.High is double high)
        {
            return value > high - limits.Hysteresis;
        }

        if (previous.Direction == AlarmDirection.Low && band.Low is double low)
        {
            return value < low + limits.Hysteresis;
        }

        return false;
    }

    private static bool WouldLatchWarning(AlarmDirection direction, double value, SetpointLimits limits)
    {
        if (direction == AlarmDirection.High && limits.Warning.High is double high)
        {
            return value > high - limits.Hysteresis;
        }

        if (direction == AlarmDirection.Low && limits.Warning.Low is double low)
        {
            return value < low + limits.Hysteresis;
        }

        return false;
    }

    private static double Elapsed(DateTimeOffset since, DateTimeOffset now) => (now - since).TotalSeconds;
}
