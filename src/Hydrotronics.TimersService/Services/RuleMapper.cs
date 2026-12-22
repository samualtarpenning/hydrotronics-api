using System.Text.Json;
using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Data;
using Hydrotronics.TimersService.Domain;

namespace Hydrotronics.TimersService.Services;

public static class RuleMapper
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static TimerRuleDto ToDto(TimerRuleEntity entity) => new()
    {
        Id = entity.Id,
        ActuatorId = entity.ActuatorId,
        DeviceKind = entity.DeviceKind,
        Name = entity.Name,
        Enabled = entity.Enabled,
        Priority = entity.Priority,
        Mode = entity.Mode,
        DaysOfWeek = ReadDays(entity.DaysOfWeekJson),
        StartTime = entity.StartTime,
        EndTime = entity.EndTime,
        DesiredOn = entity.DesiredOn,
        OnSeconds = entity.OnSeconds,
        OffSeconds = entity.OffSeconds,
        WindowStart = entity.WindowStart,
        WindowEnd = entity.WindowEnd,
        FollowPhotoperiod = entity.FollowPhotoperiod,
        CreatedAtUtc = entity.CreatedAtUtc,
        UpdatedAtUtc = entity.UpdatedAtUtc
    };

    public static EvaluatedRule ToEvaluated(TimerRuleEntity entity) => new()
    {
        Id = entity.Id,
        ActuatorId = entity.ActuatorId,
        DeviceKind = entity.DeviceKind,
        Name = entity.Name,
        Enabled = entity.Enabled,
        Priority = entity.Priority,
        Mode = entity.Mode,
        DaysOfWeek = ReadDays(entity.DaysOfWeekJson),
        StartTime = string.IsNullOrWhiteSpace(entity.StartTime) ? null : TimeMath.ParseClock(entity.StartTime, "startTime"),
        EndTime = string.IsNullOrWhiteSpace(entity.EndTime) ? null : TimeMath.ParseClock(entity.EndTime, "endTime"),
        DesiredOn = entity.DesiredOn ?? false,
        OnSeconds = entity.OnSeconds ?? 0,
        OffSeconds = entity.OffSeconds ?? 0,
        WindowStart = string.IsNullOrWhiteSpace(entity.WindowStart) ? null : TimeMath.ParseClock(entity.WindowStart, "windowStart"),
        WindowEnd = string.IsNullOrWhiteSpace(entity.WindowEnd) ? null : TimeMath.ParseClock(entity.WindowEnd, "windowEnd"),
        FollowPhotoperiod = entity.FollowPhotoperiod,
        UpdatedAtUtc = entity.UpdatedAtUtc
    };

    public static TimerRuleEntity ToEntity(EvaluatedRule rule, DateTimeOffset now, DateTimeOffset? createdAt = null) => new()
    {
        Id = rule.Id,
        ActuatorId = rule.ActuatorId,
        DeviceKind = rule.DeviceKind,
        Name = rule.Name,
        Enabled = rule.Enabled,
        Priority = rule.Priority,
        Mode = rule.Mode,
        DaysOfWeekJson = JsonSerializer.Serialize(rule.DaysOfWeek, Json),
        StartTime = rule.StartTime is TimeOnly start ? TimeMath.FormatClock(start) : null,
        EndTime = rule.EndTime is TimeOnly end ? TimeMath.FormatClock(end) : null,
        DesiredOn = rule.Mode == TimerModes.Window ? rule.DesiredOn : null,
        OnSeconds = rule.Mode == TimerModes.Interval ? rule.OnSeconds : null,
        OffSeconds = rule.Mode == TimerModes.Interval ? rule.OffSeconds : null,
        WindowStart = rule.WindowStart is TimeOnly windowStart ? TimeMath.FormatClock(windowStart) : null,
        WindowEnd = rule.WindowEnd is TimeOnly windowEnd ? TimeMath.FormatClock(windowEnd) : null,
        FollowPhotoperiod = rule.FollowPhotoperiod,
        CreatedAtUtc = createdAt ?? now,
        UpdatedAtUtc = now
    };

    public static List<string> ReadDays(string json)
    {
        var days = JsonSerializer.Deserialize<List<string>>(json, Json) ?? [];
        return DayNames.Normalize(days.Count == 0 ? null : days);
    }
}
