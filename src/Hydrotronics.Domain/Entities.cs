namespace Hydrotronics.Domain;

public sealed class Device
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public DeviceRole Role { get; set; }
    public string Host { get; set; } = "";
    public string? MacAddress { get; set; }
    public string? FirmwareVersion { get; set; }
    public string CapabilitiesJson { get; set; } = "[]";
    public DateTimeOffset? LastSeenAt { get; set; }
    public DeviceStatus Status { get; set; }
    public string? ConfigJson { get; set; }
    public string DeviceKey { get; set; } = "";
    public string? ReportedIp { get; set; }
    public int? WifiSignalDbm { get; set; }
    public long? UptimeSeconds { get; set; }
    public string? NodeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<Sensor> Sensors { get; set; } = [];
    public List<Actuator> Actuators { get; set; } = [];
}

public sealed class Sensor
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public SensorMetric Metric { get; set; }
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public SensorInterface Interface { get; set; }
    public string? Driver { get; set; }
    public string? SensorId { get; set; }
    public int Channel { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Installed { get; set; } = true;
    public double? PhysicalMin { get; set; }
    public double? PhysicalMax { get; set; }
    public DateTimeOffset? LastValidAt { get; set; }
    public DateTimeOffset? LastFailureAt { get; set; }
    public string? LastFailureError { get; set; }
    public string? ActiveFault { get; set; }
}

public sealed class Actuator
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public Device? Device { get; set; }
    public ActuatorKind Kind { get; set; }
    public string Name { get; set; } = "";
    public int RelayIndex { get; set; }
    public bool IsOn { get; set; }
    public DateTimeOffset? TurnedOnAt { get; set; }
    public DateTimeOffset? StateChangedAt { get; set; }
    public int? MaxRunSeconds { get; set; }
    public bool MaxRunLatched { get; set; }
    public CommandSource? LastCommandSource { get; set; }
    public string? LastCommandReason { get; set; }
    public bool Continuous { get; set; }
    public bool? DesiredOn { get; set; }
    public string? DesiredSource { get; set; }
    public string? DesiredReason { get; set; }
    public DateTimeOffset? DesiredExpiresUtc { get; set; }
}

public sealed class SensorReading
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public Guid? SensorId { get; set; }
    public SensorMetric Metric { get; set; }
    public double Value { get; set; }
    public string Unit { get; set; } = "";
    public DateTimeOffset RecordedAt { get; set; }
    public ReadingSource Source { get; set; }
    public ReadingQuality Quality { get; set; }
}

public sealed class HourlyAggregate
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public SensorMetric Metric { get; set; }
    public DateTimeOffset HourStart { get; set; }
    public double Min { get; set; }
    public double Max { get; set; }
    public double Average { get; set; }
    public int SampleCount { get; set; }
}

public sealed class ActuatorCommand
{
    public long Id { get; set; }
    public Guid ActuatorId { get; set; }
    public Guid DeviceId { get; set; }
    public bool RequestedOn { get; set; }
    public CommandSource Source { get; set; }
    public string Reason { get; set; } = "";
    public DateTimeOffset IssuedAt { get; set; }
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int? DurationSeconds { get; set; }
    public Guid? RuleId { get; set; }
    public string? RuleName { get; set; }
    public string? User { get; set; }
    public int? LatencyMs { get; set; }
    public string? ReportSource { get; set; }
}

public sealed class RuleHistoryEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public Guid RuleId { get; set; }
    public string RuleName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Result { get; set; } = "";
    public string? Reason { get; set; }
    public string? Actuator { get; set; }
}

public sealed class RssiSample
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public DateTimeOffset At { get; set; }
    public int RssiDbm { get; set; }
}

public sealed class RssiHourly
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public DateTimeOffset HourStart { get; set; }
    public int MinDbm { get; set; }
    public int MaxDbm { get; set; }
    public double AvgDbm { get; set; }
    public int Samples { get; set; }
}

public sealed class RelayWattage
{
    public string Actuator { get; set; } = "";
    public double? Watts { get; set; }
}

public sealed class StageHistoryEntry
{
    public long Id { get; set; }
    public string Stage { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? Note { get; set; }
}

public sealed class DosingReportRecord
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public string Kind { get; set; } = "";
    public double AmountMl { get; set; }
    public string Source { get; set; } = "manual";
    public string? Note { get; set; }
    public double? PhBefore { get; set; }
    public double? PhAfter { get; set; }
    public double? EcBefore { get; set; }
    public double? EcAfter { get; set; }
}

public sealed class HarvestRecord
{
    public long Id { get; set; }
    public DateOnly Date { get; set; }
    public double WeightGrams { get; set; }
    public int? Count { get; set; }
    public string? Grade { get; set; }
    public string? Note { get; set; }
}

public sealed class ActuatorEvent
{
    public long Id { get; set; }
    public Guid ActuatorId { get; set; }
    public bool IsOn { get; set; }
    public CommandSource Source { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class Schedule
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public Actuator? Actuator { get; set; }
    public bool Enabled { get; set; } = true;
    public Weekday Days { get; set; } = Weekday.All;
    public TimeOnly StartLocal { get; set; }
    public TimeOnly EndLocal { get; set; }
    public bool DesiredOn { get; set; } = true;
    public bool FollowsPhotoperiod { get; set; }
}

public sealed class CycleTimer
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public Actuator? Actuator { get; set; }
    public bool Enabled { get; set; } = true;
    public int OnSeconds { get; set; }
    public int OffSeconds { get; set; }
    public TimeOnly? WindowStart { get; set; }
    public TimeOnly? WindowEnd { get; set; }
    public Weekday Days { get; set; } = Weekday.All;
    public DateTimeOffset AnchorUtc { get; set; }
    public bool FollowLightWindow { get; set; }
    public bool LinkIrrigationCount { get; set; }
}

public sealed class OneShotTimer
{
    public Guid Id { get; set; }
    public Guid ActuatorId { get; set; }
    public Actuator? Actuator { get; set; }
    public bool DesiredOn { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? Reason { get; set; }
    public string? EndReason { get; set; }
}

public sealed class ManualOverride
{
    public Guid Id { get; set; }
    public Guid ActuatorId { get; set; }
    public Actuator? Actuator { get; set; }
    public bool ForcedOn { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClearedAt { get; set; }
    public string? Reason { get; set; }
    public string? EndReason { get; set; }
}

public sealed class AutomationRule
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public Guid TargetActuatorId { get; set; }
    public Actuator? TargetActuator { get; set; }
    public DayPhase Phase { get; set; }
    public SensorMetric Metric { get; set; }
    public Guid? SourceDeviceId { get; set; }
    public ComparisonOperator Operator { get; set; }
    public ThresholdAnchor Anchor { get; set; }
    public string? ThresholdParameterKey { get; set; }
    public double? AbsoluteThreshold { get; set; }
    public bool DesiredOn { get; set; } = true;
}

public sealed class SafetyInterlock
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public InterlockKind Kind { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid? TargetActuatorId { get; set; }
    public ActuatorKind? TargetActuatorKind { get; set; }
    public SensorMetric? Metric { get; set; }
    public ComparisonOperator? Operator { get; set; }
    public ThresholdAnchor Anchor { get; set; }
    public string? ThresholdParameterKey { get; set; }
    public double? Threshold { get; set; }
    public int? MaxRunSeconds { get; set; }
}

public sealed class AlertEvent
{
    public long Id { get; set; }
    public AlertSeverity Severity { get; set; }
    public AlertCategory Category { get; set; }
    public string Key { get; set; } = "";
    public string Message { get; set; } = "";
    public double? Value { get; set; }
    public double? Threshold { get; set; }
    public Guid? DeviceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? ClearedAt { get; set; }
    public bool Active { get; set; }
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public string? ParameterKey { get; set; }
    public string? Unit { get; set; }
    public string? Direction { get; set; }
    public string? Note { get; set; }
    public string? AcknowledgedBy { get; set; }
    public string? TargetText { get; set; }
}

public sealed class AlertSeveritySpan
{
    public long Id { get; set; }
    public long AlertId { get; set; }
    public AlertEvent? Alert { get; set; }
    public string? ParameterKey { get; set; }
    public AlertSeverity Severity { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

public sealed class AlarmMemoryRow
{
    public string Key { get; set; } = "";
    public int Severity { get; set; }
    public int Direction { get; set; }
    public DateTimeOffset? WarningSince { get; set; }
    public DateTimeOffset? CriticalSince { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class GrowStage
{
    public int Id { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsGrowthStage { get; set; } = true;
    public List<ParameterSetpoint> Setpoints { get; set; } = [];
}

public sealed class ParameterSetpoint
{
    public int Id { get; set; }
    public int GrowStageId { get; set; }
    public GrowStage? GrowStage { get; set; }
    public string ParameterKey { get; set; } = "";
    public string Label { get; set; } = "";
    public string Unit { get; set; } = "";
    public string SensorBinding { get; set; } = "";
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
    public string Basis { get; set; } = "";
    public string SourcesJson { get; set; } = "[]";
    public string? Notes { get; set; }
    public string? AlarmWhenWarning { get; set; }
    public string? AlarmWhenCritical { get; set; }
    public string? LowSideAlarmActiveWhen { get; set; }
    public bool IsCustomized { get; set; }
}

public sealed class GrowSettings
{
    public int Id { get; set; } = 1;
    public string ActiveStageKey { get; set; } = "vegetative";
    public CultivarType CultivarType { get; set; } = CultivarType.DayNeutral;
    public string TimeZoneId { get; set; } = "America/Chicago";
    public bool NtpEnabled { get; set; } = true;
    public long ManualUtcOffsetTicks { get; set; }
    public TimeOnly PhotoperiodStart { get; set; } = new(6, 0);
    public DateTimeOffset? ProfilesImportedAt { get; set; }
    public string? ProfileSchemaVersion { get; set; }
}

public sealed class SystemDocument
{
    public string Key { get; set; } = "";
    public string Json { get; set; } = "";
}

public sealed class SafetyLatch
{
    public Guid Id { get; set; }
    public Guid? DeviceId { get; set; }
    public string NodeId { get; set; } = "";
    public string CutoffId { get; set; } = "";
    public LatchState State { get; set; } = LatchState.Cleared;
    public bool InputActive { get; set; }
    public bool InputKnown { get; set; }
    public string? LastRefusalReason { get; set; }
    public DateTimeOffset? LatchedUtc { get; set; }
    public string? AckBy { get; set; }
    public DateTimeOffset? AckUtc { get; set; }
    public string? AckNote { get; set; }
    public DateTimeOffset? ClearSentUtc { get; set; }
    public DateTimeOffset? ClearedUtc { get; set; }
    public string? AckCommandId { get; set; }
    public string? AckFingerprint { get; set; }
    public int? AckHttpStatus { get; set; }
    public string? AckResponseJson { get; set; }
}

public sealed class CalibrationRecord
{
    public Guid Id { get; set; }
    public Guid SensorId { get; set; }
    public Sensor? Sensor { get; set; }
    public SensorMetric Metric { get; set; }
    public string Kind { get; set; } = "";
    public DateTimeOffset PerformedUtc { get; set; }
    public string PerformedBy { get; set; } = "";
    public string? PointsJson { get; set; }
    public string Result { get; set; } = "";
    public DateTimeOffset? NextDueUtc { get; set; }
    public string? Notes { get; set; }
}

public sealed class CalibrationSession
{
    public Guid Id { get; set; }
    public string Metric { get; set; } = "ph";
    public string NodeId { get; set; } = "";
    public string SensorId { get; set; } = "";
    public string Status { get; set; } = "inProgress";
    public string StepKind { get; set; } = "prepare";
    public bool HighSkipped { get; set; }
    public string? PerformedBy { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
}

public sealed class RestartEvent
{
    public long Id { get; set; }
    public string Component { get; set; } = "";
    public string ComponentId { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? BootId { get; set; }
    public string? PreviousBootId { get; set; }
    public int? DowntimeSeconds { get; set; }
    public long? CachedRevision { get; set; }
    public string? CachedHash { get; set; }
    public DateTimeOffset OccurredUtc { get; set; }
    public DateTimeOffset RecordedUtc { get; set; }
}

public sealed class ServerRuntime
{
    public int Id { get; set; } = 1;
    public DateTimeOffset StartedUtc { get; set; }
    public bool CleanShutdown { get; set; }
    public DateTimeOffset? LastSeenUtc { get; set; }
    public long SnapshotSeq { get; set; }
    public string? BootId { get; set; }
}

public sealed class DoseRecord
{
    public string DoseId { get; set; } = "";
    public string NodeId { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public string? Substance { get; set; }
    public double? RequestedMl { get; set; }
    public double? DeliveredMl { get; set; }
    public string Status { get; set; } = "started";
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public string? AbortCause { get; set; }
}

public sealed class DosingState
{
    public int Id { get; set; } = 1;
    public bool Locked { get; set; }
    public string? LockReason { get; set; }
    public int StartedCount { get; set; }
    public int CompletedCount { get; set; }
    public int AbortedCount { get; set; }
    public DateTimeOffset? LockedUtc { get; set; }
    public bool CalibrationPaused { get; set; }
    public string? CalibrationPauseReason { get; set; }
    public DateTimeOffset? CalibrationPausedUtc { get; set; }
}

public sealed class StateRevision
{
    public string Scope { get; set; } = "";
    public long Revision { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
}

public sealed class CameraStill
{
    public long Id { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; }
    public string Slot { get; set; } = "manual";
    public string RelativePath { get; set; } = "";
    public string ContentType { get; set; } = "image/jpeg";
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? TempC { get; set; }
    public double? HumidityPct { get; set; }
    public double? VpdKpa { get; set; }
    public double? Ph { get; set; }
    public string? Notes { get; set; }
}
