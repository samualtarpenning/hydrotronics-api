using Hydrotronics.Domain;

namespace Hydrotronics.Application.Control;

/// <summary>
/// Precedence, highest first:
/// safety interlock (including relay-node offline and max-run latch),
/// manual override and one-shot timer (later issue time wins; a tie prefers the one-shot),
/// v2 timer rules when any enabled v2 rule owns the actuator (no matching rule is off),
/// daily schedule and cycle timer (an enabled schedule gates a cycle on the same actuator),
/// automation rules (fail safe off when a required sensor is offline, stale, or faulted).
/// An actuator with no owning layer holds its last state.
/// </summary>
public static class ControlDecisionEngine
{
    public static ActuatorDecision Decide(ActuatorControlInput input)
    {
        if (!input.RelayDeviceOnline)
        {
            return Off(input, CommandSource.Interlock, "Relay node is offline.");
        }

        foreach (var interlock in input.Interlocks.Where(i => i.Enabled && Targets(i, input.Actuator)).OrderByDescending(i => i.Priority))
        {
            var reason = Trip(interlock);
            if (reason is not null)
            {
                return Off(input, CommandSource.Interlock, reason);
            }
        }

        var withoutCap = DecideWithoutMaxRun(input);
        return ApplyMaxRun(input, withoutCap);
    }

    private static ActuatorDecision DecideWithoutMaxRun(ActuatorControlInput input)
    {
        if (TryManual(input, out var manual))
        {
            return new ActuatorDecision(input.Actuator.Id, manual.On, manual.Source, manual.Reason);
        }

        if (TryV2Timers(input, out var timers))
        {
            return new ActuatorDecision(input.Actuator.Id, timers.On, timers.Source, timers.Reason);
        }

        if (TryProgrammed(input, out var programmed))
        {
            return new ActuatorDecision(input.Actuator.Id, programmed.On, programmed.Source, programmed.Reason);
        }

        if (TryAutomation(input, out var automation))
        {
            return new ActuatorDecision(input.Actuator.Id, automation.On, automation.Source, automation.Reason);
        }

        return new ActuatorDecision(input.Actuator.Id, null, CommandSource.None, "No schedule, cycle, timer, or rule owns this actuator.");
    }

    private static ActuatorDecision ApplyMaxRun(ActuatorControlInput input, ActuatorDecision demand)
    {
        var cap = EffectiveCap(input);
        var exceeded = cap is int seconds
            && input.Actuator.IsOn
            && input.Actuator.TurnedOnAt is DateTimeOffset turnedOn
            && input.NowUtc - turnedOn >= TimeSpan.FromSeconds(seconds);

        if (input.Actuator.MaxRunLatched || exceeded)
        {
            if (demand.DesiredOn == true)
            {
                var reason = exceeded
                    ? $"Max continuous run time of {cap}s exceeded."
                    : "Max run time reached; holding off until demand clears.";
                return Off(input, CommandSource.Interlock, reason) with { LatchMaxRun = true };
            }

            return demand with { ClearMaxRunLatch = input.Actuator.MaxRunLatched };
        }

        return demand;
    }

    private static int? EffectiveCap(ActuatorControlInput input)
    {
        int? cap = input.Actuator.MaxRunSeconds;
        foreach (var interlock in input.Interlocks.Where(i => i.Enabled && i.Kind == InterlockKind.MaxRunTime && Targets(i, input.Actuator)))
        {
            if (interlock.MaxRunSeconds is int seconds)
            {
                cap = cap is null ? seconds : Math.Min(cap.Value, seconds);
            }
        }

        return cap;
    }

    private static bool TryManual(ActuatorControlInput input, out (bool On, CommandSource Source, string Reason) choice)
    {
        (bool On, CommandSource Source, string Reason, DateTimeOffset CreatedAt, int Tie)? best = null;
        foreach (var shot in input.OneShots)
        {
            if (shot.ActuatorId != input.Actuator.Id || shot.CancelledAt is not null || shot.EndsAt <= input.NowUtc)
            {
                continue;
            }

            var reason = string.IsNullOrWhiteSpace(shot.Reason) ? "One-shot timer." : $"One-shot timer: {shot.Reason}";
            Consider(ref best, (shot.DesiredOn, CommandSource.OneShot, reason, shot.CreatedAt, 1));
        }

        foreach (var ov in input.Overrides)
        {
            if (ov.ActuatorId != input.Actuator.Id || ov.ClearedAt is not null || ov.ExpiresAt <= input.NowUtc)
            {
                continue;
            }

            var reason = string.IsNullOrWhiteSpace(ov.Reason) ? "Manual override." : $"Manual override: {ov.Reason}";
            Consider(ref best, (ov.ForcedOn, CommandSource.ManualOverride, reason, ov.CreatedAt, 0));
        }

        if (best is null)
        {
            choice = default;
            return false;
        }

        choice = (best.Value.On, best.Value.Source, best.Value.Reason);
        return true;
    }

    private static void Consider(
        ref (bool On, CommandSource Source, string Reason, DateTimeOffset CreatedAt, int Tie)? best,
        (bool On, CommandSource Source, string Reason, DateTimeOffset CreatedAt, int Tie) next)
    {
        if (best is null
            || next.CreatedAt > best.Value.CreatedAt
            || (next.CreatedAt == best.Value.CreatedAt && next.Tie > best.Value.Tie))
        {
            best = next;
        }
    }

    private static bool TryV2Timers(ActuatorControlInput input, out (bool On, CommandSource Source, string Reason) choice)
    {
        var match = (input.V2Timers ?? []).FirstOrDefault(item => item.ActuatorId == input.Actuator.Id && item.Owns);
        if (match is null)
        {
            choice = default;
            return false;
        }

        var reason = match.RuleName is { Length: > 0 } name
            ? $"v2 timer rule: {name}"
            : "v2 timer rules own this actuator.";
        choice = (match.DesiredOn, CommandSource.TimerRule, reason);
        return true;
    }

    private static bool TryProgrammed(ActuatorControlInput input, out (bool On, CommandSource Source, string Reason) choice)
    {
        var schedules = input.Schedules.Where(s => s.Enabled && s.ActuatorId == input.Actuator.Id).ToList();
        var cycles = input.Cycles.Where(c => c.Enabled && c.ActuatorId == input.Actuator.Id).ToList();
        if (schedules.Count == 0 && cycles.Count == 0)
        {
            choice = default;
            return false;
        }

        if (schedules.Count > 0)
        {
            var scheduleOn = schedules.Any(s => s.DesiredOn && ScheduleWindow.InWindow(input.NowLocal, s.Days, s.StartLocal, s.EndLocal));
            if (!scheduleOn)
            {
                choice = (false, CommandSource.Schedule, cycles.Count > 0
                    ? "Schedule window gates the cycle timer."
                    : "Schedule window is closed.");
                return true;
            }

            if (cycles.Count == 0)
            {
                choice = (true, CommandSource.Schedule, "Schedule window is open.");
                return true;
            }
        }

        var anyOn = false;
        foreach (var cycle in cycles)
        {
            var phase = CycleMath.Evaluate(input.NowLocal, input.NowUtc, cycle);
            if (phase.InWindow && phase.On)
            {
                anyOn = true;
            }
        }

        choice = (anyOn, CommandSource.Cycle, anyOn ? "Cycle timer on-phase." : "Cycle timer off-phase.");
        return true;
    }

    private static bool TryAutomation(ActuatorControlInput input, out (bool On, CommandSource Source, string Reason) choice)
    {
        var enabled = input.Rules.Where(r => r.Enabled && r.TargetActuatorId == input.Actuator.Id && r.SensorInstalled).ToList();
        if (enabled.Count == 0)
        {
            choice = default;
            return false;
        }

        var applicable = enabled.Where(r => PhaseApplies(r.Phase, input.IsDay)).ToList();
        if (applicable.Any(r => !r.SourceHealthy))
        {
            choice = (false, CommandSource.FailSafe, "Automation fail-safe: source sensor offline, stale, or faulted.");
            return true;
        }

        var matching = applicable.Where(r => r.Value is double value && Compare(r.Operator, value, r.Threshold)).ToList();
        if (matching.Any(r => !r.DesiredOn))
        {
            choice = (false, CommandSource.Automation, "Automation rule requested off.");
            return true;
        }

        if (matching.Any(r => r.DesiredOn))
        {
            choice = (true, CommandSource.Automation, "Automation rule requested on.");
            return true;
        }

        choice = (false, CommandSource.Automation, "Automation rules own this actuator and none are asserting on.");
        return true;
    }

    private static bool PhaseApplies(DayPhase phase, bool isDay) => phase switch
    {
        DayPhase.Day => isDay,
        DayPhase.Night => !isDay,
        _ => true
    };

    private static bool Targets(InterlockSignal interlock, ActuatorSignal actuator)
    {
        if (interlock.TargetActuatorId is Guid id && id != actuator.Id)
        {
            return false;
        }

        if (interlock.TargetActuatorKind is ActuatorKind kind && kind != actuator.Kind)
        {
            return false;
        }

        if (interlock.Kind == InterlockKind.DeviceOffline && interlock.DeviceId is Guid device && device != actuator.DeviceId)
        {
            return false;
        }

        if (interlock.Kind == InterlockKind.MaxRunTime)
        {
            return false;
        }

        return true;
    }

    private static string? Trip(InterlockSignal interlock) => interlock.Kind switch
    {
        InterlockKind.DeviceOffline when !interlock.DeviceOnline => $"{interlock.Name}: device offline.",
        InterlockKind.MetricThreshold => TripMetric(interlock),
        _ => null
    };

    private static string? TripMetric(InterlockSignal interlock)
    {
        if (!interlock.SensorInstalled)
        {
            return null;
        }

        if (!interlock.SourceHealthy || interlock.MetricValue is null)
        {
            return $"{interlock.Name} fail-safe: reading missing or sensor faulted.";
        }

        if (interlock.Operator is ComparisonOperator op
            && interlock.Threshold is double threshold
            && Compare(op, interlock.MetricValue.Value, threshold))
        {
            return $"{interlock.Name} tripped at {interlock.MetricValue.Value}.";
        }

        return null;
    }

    public static bool Compare(ComparisonOperator op, double value, double threshold) => op switch
    {
        ComparisonOperator.GreaterThan => value > threshold,
        ComparisonOperator.GreaterThanOrEqual => value >= threshold,
        ComparisonOperator.LessThan => value < threshold,
        ComparisonOperator.LessThanOrEqual => value <= threshold,
        _ => false
    };

    private static ActuatorDecision Off(ActuatorControlInput input, CommandSource source, string reason)
        => new(input.Actuator.Id, false, source, reason);
}
