namespace Hydrotronics.TimersService.Data;

public sealed class TimerRuleEntity
{
    public Guid Id { get; set; }
    public Guid ActuatorId { get; set; }
    public string DeviceKind { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public string Mode { get; set; } = "";
    public string DaysOfWeekJson { get; set; } = "[]";
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    public bool? DesiredOn { get; set; }
    public int? OnSeconds { get; set; }
    public int? OffSeconds { get; set; }
    public string? WindowStart { get; set; }
    public string? WindowEnd { get; set; }
    public bool FollowPhotoperiod { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class SettingsSectionEntity
{
    public string Section { get; set; } = "";
    public string Json { get; set; } = "{}";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
