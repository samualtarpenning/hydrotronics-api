namespace Hydrotronics.Application.Contracts;

public sealed class CreateDeviceRequest
{
    public string Name { get; set; } = "";
    public string Role { get; set; } = "sensor";
    public string Host { get; set; } = "";
    public string? Mac { get; set; }
    public string? FirmwareVersion { get; set; }
    public List<string>? Capabilities { get; set; }
}

public sealed class UpdateDeviceRequest
{
    public string? Name { get; set; }
    public string? Host { get; set; }
    public string? FirmwareVersion { get; set; }
    public string? ConfigJson { get; set; }
}

public sealed class CommandRequest
{
    public bool On { get; set; }
    public int? DurationSeconds { get; set; }
    public bool UntilAuto { get; set; }
    public string? Reason { get; set; }
}

public sealed class ExtendTimerRequest
{
    public int AdditionalSeconds { get; set; }
}

public sealed class SetpointWrite
{
    public string Key { get; set; } = "";
    public double? Target { get; set; }
    public double? RangeLow { get; set; }
    public double? RangeHigh { get; set; }
    public double? WarnLow { get; set; }
    public double? WarnHigh { get; set; }
    public double? CritLow { get; set; }
    public double? CritHigh { get; set; }
    public double? Hysteresis { get; set; }
    public int? PersistenceSeconds { get; set; }
    public int? CriticalPersistenceSeconds { get; set; }
}

public sealed class SaveSetpointsRequest
{
    public List<SetpointWrite> Setpoints { get; set; } = [];
}

public sealed class AlertNoteRequest
{
    public string? Note { get; set; }
    public string? By { get; set; }
}

public sealed class LatchAckRequest
{
    public string? CommandId { get; set; }
    public string? By { get; set; }
    public string? Note { get; set; }
}

public sealed class UiRestartRequest
{
    public string? Reason { get; set; }
    public string? BootId { get; set; }
    public string? PreviousBootId { get; set; }
    public int? DowntimeSeconds { get; set; }
}

public sealed class CalibrationSessionStartRequest
{
    public string? PerformedBy { get; set; }
}

public sealed class CalibrationWriteRequest
{
    public string Kind { get; set; } = "";
    public string PerformedBy { get; set; } = "";
    public DateTimeOffset? PerformedUtc { get; set; }
    public string? PointsJson { get; set; }
    public string Result { get; set; } = "applied";
    public DateTimeOffset? NextDueUtc { get; set; }
    public string? Notes { get; set; }
}

public sealed class ScheduleWriteRequest
{
    public string Name { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public bool Enabled { get; set; } = true;
    public List<string>? Days { get; set; }
    public string Start { get; set; } = "06:00";
    public string End { get; set; } = "22:00";
    public bool DesiredOn { get; set; } = true;
    public bool FollowsPhotoperiod { get; set; }
}

public sealed class CycleWriteRequest
{
    public string Name { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public bool Enabled { get; set; } = true;
    public int OnSeconds { get; set; }
    public int OffSeconds { get; set; }
    public string? WindowStart { get; set; }
    public string? WindowEnd { get; set; }
    public List<string>? Days { get; set; }
    public bool FollowLightWindow { get; set; }
    public bool LinkIrrigationCount { get; set; }
}

public sealed class RuleWriteRequest
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public Guid TargetActuatorId { get; set; }
    public string Phase { get; set; } = "any";
    public string Metric { get; set; } = "";
    public Guid? SourceDeviceId { get; set; }
    public string Operator { get; set; } = "greaterThan";
    public string Anchor { get; set; } = "absolute";
    public string? ThresholdParameterKey { get; set; }
    public double? AbsoluteThreshold { get; set; }
    public bool DesiredOn { get; set; } = true;
}

public sealed class InterlockWriteRequest
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public string Kind { get; set; } = "metricThreshold";
    public Guid? DeviceId { get; set; }
    public Guid? TargetActuatorId { get; set; }
    public string? TargetActuatorKind { get; set; }
    public string? Metric { get; set; }
    public string? Operator { get; set; }
    public string Anchor { get; set; } = "absolute";
    public string? ThresholdParameterKey { get; set; }
    public double? Threshold { get; set; }
    public int? MaxRunSeconds { get; set; }
}

public sealed class SetActiveStageRequest
{
    public string StageKey { get; set; } = "";
    public string? CultivarType { get; set; }
}

public sealed class UpdateSystemTimeRequest
{
    public bool? UseNtp { get; set; }
    public DateTimeOffset? UtcTime { get; set; }
    public string? TimeZoneId { get; set; }
}
