using Hydrotronics.Domain;

namespace Hydrotronics.Application.Restart;

public static class RestartRecovery
{
    public static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(2);

    public static string Classify(bool hadRuntime, bool cleanShutdown, DateTimeOffset? lastSeenUtc, DateTimeOffset now)
    {
        if (!hadRuntime)
        {
            return "service_restart";
        }

        if (cleanShutdown)
        {
            return "clean_shutdown";
        }

        if (lastSeenUtc is null || now - lastSeenUtc.Value > CrashWindow)
        {
            return "power_loss";
        }

        return "crash";
    }

    public static string DoseAbortCause(string restartReason)
        => restartReason == "power_loss" ? "power_loss" : "server_restart";

    public static bool Expired(DateTimeOffset expiresUtc, DateTimeOffset now, bool timeTrusted)
        => timeTrusted && expiresUtc <= now;

    public static (bool On, string Source) Hold(ActuatorKind kind, bool continuous, bool? previousDesired, bool actualOn)
    {
        if (!continuous && kind == ActuatorKind.Light)
        {
            return (previousDesired ?? actualOn, "hold");
        }

        return (false, "no_trusted_time");
    }

    public static OutputPlan Plan(
        bool timeTrusted,
        ActuatorKind kind,
        bool continuous,
        bool? previousDesired,
        bool actualOn,
        bool? engineOn,
        string engineSource,
        string engineReason,
        DateTimeOffset? engineExpires,
        string? latchReason)
    {
        if (!timeTrusted)
        {
            var held = Hold(kind, continuous, previousDesired, actualOn);
            var reason = held.Source == "hold"
                ? "No trusted time; holding the last light state."
                : "No trusted time; this output stays off.";
            var plan = new OutputPlan(held.On, held.Source, reason, null, true);
            return latchReason is null ? plan : Latched(latchReason);
        }

        if (latchReason is not null)
        {
            return Latched(latchReason);
        }

        if (engineOn is bool on)
        {
            return new OutputPlan(on, engineSource, engineReason, on ? engineExpires : null, true);
        }

        return new OutputPlan(actualOn, "hold", engineReason, null, false);
    }

    private static OutputPlan Latched(string latchReason) => new(false, "interlock", latchReason, null, true);
}

public readonly record struct OutputPlan(bool On, string Source, string Reason, DateTimeOffset? ExpiresUtc, bool Command);
