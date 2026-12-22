namespace Hydrotronics.TimersService.Domain;

public sealed class EvaluatedRule
{
    public Guid Id { get; set; }
    public Guid ActuatorId { get; set; }
    public string DeviceKind { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public int Priority { get; set; }
    public string Mode { get; set; } = "";
    public List<string> DaysOfWeek { get; set; } = [];
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public bool DesiredOn { get; set; }
    public int OnSeconds { get; set; }
    public int OffSeconds { get; set; }
    public TimeOnly? WindowStart { get; set; }
    public TimeOnly? WindowEnd { get; set; }
    public bool FollowPhotoperiod { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public readonly record struct RuleContribution(bool Applies, bool DesiredOn, Guid RuleId, string RuleName, string Mode, int Priority, DateTimeOffset UpdatedAtUtc);

public readonly record struct Photoperiod(TimeOnly Start, TimeOnly End);
