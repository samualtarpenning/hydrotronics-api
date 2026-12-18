using Hydrotronics.Application.Exceptions;

namespace Hydrotronics.Application.Stages;

public static class SetpointValidator
{
    public static void Validate(
        string key,
        double? target,
        double? rangeLow,
        double? rangeHigh,
        double? warnLow,
        double? warnHigh,
        double? critLow,
        double? critHigh,
        double? hysteresis,
        int? persistenceSeconds,
        int? criticalPersistenceSeconds)
    {
        Ordered(key, "range", rangeLow, rangeHigh);
        Ordered(key, "warning", warnLow, warnHigh);
        Ordered(key, "critical", critLow, critHigh);
        var chain = new (string Name, double? Value)[]
        {
            ("critical low", critLow),
            ("warning low", warnLow),
            ("range low", rangeLow),
            ("target", target),
            ("range high", rangeHigh),
            ("warning high", warnHigh),
            ("critical high", critHigh)
        };
        (string Name, double Value)? previous = null;
        foreach (var item in chain)
        {
            if (item.Value is not double value)
            {
                continue;
            }

            if (previous is { } prior && value < prior.Value)
            {
                throw new AppValidationException($"{key}: {item.Name} ({value}) is below {prior.Name} ({prior.Value}).");
            }

            previous = (item.Name, value);
        }

        if (hysteresis is < 0)
        {
            throw new AppValidationException($"{key}: hysteresis cannot be negative.");
        }

        if (persistenceSeconds is < 0 || criticalPersistenceSeconds is < 0)
        {
            throw new AppValidationException($"{key}: persistence cannot be negative.");
        }
    }

    private static void Ordered(string key, string name, double? low, double? high)
    {
        if (low is double left && high is double right && left > right)
        {
            throw new AppValidationException($"{key}: {name} low is above {name} high.");
        }
    }
}
