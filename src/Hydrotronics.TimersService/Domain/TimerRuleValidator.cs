using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Exceptions;

namespace Hydrotronics.TimersService.Domain;

public static class TimerRuleValidator
{
    public static EvaluatedRule Validate(TimerRuleWriteRequest request, Guid? existingId = null)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length == 0)
        {
            throw new TimersValidationException("name is required.");
        }

        if (name.Length > 200)
        {
            throw new TimersValidationException("name must be 200 characters or fewer.");
        }

        var deviceKind = DeviceKinds.Normalize(request.DeviceKind);
        var actuatorId = request.ActuatorId is Guid id && id != Guid.Empty
            ? id
            : DeviceKinds.DefaultActuatorId(deviceKind);

        if (TrySeededKind(actuatorId, out var mapped) && mapped != deviceKind)
        {
            throw new TimersValidationException($"actuatorId maps to {mapped}, which does not match deviceKind {deviceKind}.");
        }

        var mode = TimerModes.Normalize(request.Mode);
        var days = DayNames.Normalize(request.DaysOfWeek);
        var rule = new EvaluatedRule
        {
            Id = existingId ?? Guid.NewGuid(),
            ActuatorId = actuatorId,
            DeviceKind = deviceKind,
            Name = name,
            Enabled = request.Enabled,
            Priority = request.Priority,
            Mode = mode,
            DaysOfWeek = days,
            FollowPhotoperiod = request.FollowPhotoperiod
        };

        if (mode == TimerModes.Window)
        {
            var start = TimeMath.ParseClock(request.StartTime, "startTime");
            var end = TimeMath.ParseClock(request.EndTime, "endTime");
            if (start == end)
            {
                throw new TimersValidationException("startTime and endTime must be different.");
            }

            if (request.DesiredOn is null)
            {
                throw new TimersValidationException("desiredOn is required for Window rules.");
            }

            rule.StartTime = start;
            rule.EndTime = end;
            rule.DesiredOn = request.DesiredOn.Value;
            return rule;
        }

        if (request.OnSeconds is not int onSeconds || onSeconds < 1)
        {
            throw new TimersValidationException("onSeconds must be an integer greater than or equal to 1.");
        }

        if (request.OffSeconds is not int offSeconds || offSeconds < 1)
        {
            throw new TimersValidationException("offSeconds must be an integer greater than or equal to 1.");
        }

        rule.OnSeconds = onSeconds;
        rule.OffSeconds = offSeconds;
        rule.DesiredOn = true;

        var hasStart = !string.IsNullOrWhiteSpace(request.WindowStart);
        var hasEnd = !string.IsNullOrWhiteSpace(request.WindowEnd);
        if (hasStart != hasEnd)
        {
            throw new TimersValidationException("windowStart and windowEnd must both be set, or both omitted.");
        }

        if (hasStart)
        {
            var windowStart = TimeMath.ParseClock(request.WindowStart, "windowStart");
            var windowEnd = TimeMath.ParseClock(request.WindowEnd, "windowEnd");
            if (windowStart == windowEnd)
            {
                throw new TimersValidationException("windowStart and windowEnd must be different.");
            }

            rule.WindowStart = windowStart;
            rule.WindowEnd = windowEnd;
        }

        return rule;
    }

    public static void EnsureNoOverlap(EvaluatedRule candidate, IReadOnlyList<EvaluatedRule> existing)
    {
        if (!candidate.Enabled)
        {
            return;
        }

        var overlaps = existing
            .Where(rule => rule.Enabled && rule.Id != candidate.Id && TimerRuleEvaluator.Overlaps(candidate, rule))
            .ToList();

        if (overlaps.Count > 0)
        {
            var labels = overlaps.Select(rule => $"{rule.Name} ({rule.Id})");
            throw new TimersConflictException(
                $"Rule '{candidate.Name}' overlaps {overlaps.Count} existing rule(s) on {candidate.DeviceKind}: {string.Join(", ", labels)}.",
                overlaps.Select(rule => rule.Id).ToList());
        }
    }

    public static bool TrySeededKind(Guid id, out string deviceKind)
    {
        try
        {
            deviceKind = DeviceKinds.FromActuatorId(id);
            return true;
        }
        catch (TimersValidationException)
        {
            deviceKind = "";
            return false;
        }
    }
}
