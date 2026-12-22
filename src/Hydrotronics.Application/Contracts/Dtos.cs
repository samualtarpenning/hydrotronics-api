namespace Hydrotronics.Application.Contracts;

public sealed class ReadingDto
{
    public Guid? DeviceId { get; set; }
    public string Metric { get; set; } = "";
    public double? Value { get; set; }
    public string Unit { get; set; } = "";
    public DateTimeOffset? RecordedAt { get; set; }
    public string Quality { get; set; } = "valid";
    public bool Derived { get; set; }
    public double? SmoothedValue { get; set; }
    public double? Baseline24h { get; set; }
    public double? PercentOfBaseline { get; set; }
    public string? AdvisoryState { get; set; }
}

public sealed class DeviceDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string? NodeId { get; set; }
    public string Host { get; set; } = "";
    public string? MacAddress { get; set; }
    public string? FirmwareVersion { get; set; }
    public string Status { get; set; } = "";
    public bool Online { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public string? ReportedIp { get; set; }
    public int? WifiSignalDbm { get; set; }
    public long? UptimeSeconds { get; set; }
    public List<string> Capabilities { get; set; } = [];
}

public sealed class CreatedDeviceDto
{
    public DeviceDto Device { get; set; } = new();
    public string DeviceKey { get; set; } = "";
}

public sealed class DeviceHealthDto
{
    public Guid Id { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset? LastSeenAt { get; set; }
    public double? AgeSeconds { get; set; }
    public string? FirmwareVersion { get; set; }
    public int? WifiSignalDbm { get; set; }
    public long? UptimeSeconds { get; set; }
    public bool Online { get; set; }
}

public sealed class ActuatorDto
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public int RelayIndex { get; set; }
    public bool On { get; set; }
    public string? Source { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset? TurnedOnAt { get; set; }
    public int? MaxRunSeconds { get; set; }
    public TimerDto? Timer { get; set; }
    public string Mode { get; set; } = "auto";
    public ActuatorOverrideDto? Override { get; set; }
    public ActuatorCycleDto? Cycle { get; set; }
    public bool Held { get; set; }
    public string? HeldReason { get; set; }
}

public sealed class TimerDto
{
    public string Kind { get; set; } = "";
    public Guid Id { get; set; }
    public Guid ActuatorId { get; set; }
    public string ActuatorName { get; set; } = "";
    public bool? DesiredOn { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public int? RemainingSeconds { get; set; }
    public string? Phase { get; set; }
    public int? PhaseRemainingSeconds { get; set; }
    public bool Enabled { get; set; }
    public bool UntilAuto { get; set; }
    public string? Reason { get; set; }
}

public sealed class ParameterStatusDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Unit { get; set; } = "";
    public string? StageKey { get; set; }
    public bool Active { get; set; }
    public string? InactiveReason { get; set; }
    public bool AppliesNow { get; set; }
    public double? Value { get; set; }
    public DateTimeOffset? RecordedAt { get; set; }
    public string Severity { get; set; } = "inactive";
    public double? Target { get; set; }
    public double? RangeLow { get; set; }
    public double? RangeHigh { get; set; }
    public double? WarnLow { get; set; }
    public double? WarnHigh { get; set; }
    public double? CritLow { get; set; }
    public double? CritHigh { get; set; }
    public string Basis { get; set; } = "";
}

public sealed class AlertDto
{
    public long Id { get; set; }
    public string Severity { get; set; } = "";
    public string Category { get; set; } = "";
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
    public string? Stage { get; set; }
    public double? DurationSeconds { get; set; }
}

public sealed class SystemTimeDto
{
    public DateTimeOffset ServerUtc { get; set; }
    public string TimeZoneId { get; set; } = "America/Chicago";
    public int UtcOffsetSeconds { get; set; }
    public bool NtpEnabled { get; set; }
    public bool NtpSynced { get; set; }
    public string TimeSource { get; set; } = "ntp"; // "ntp" | "manual"
}

public sealed class DashboardDto
{
    public DateTimeOffset GeneratedAt { get; set; }
    public SystemTimeDto Time { get; set; } = new();
    public string ServerVersion { get; set; } = "";
    public string Mode { get; set; } = "";
    public string ActiveStage { get; set; } = "";
    public string ActiveStageName { get; set; } = "";
    public string StageShortName { get; set; } = "";
    public string DayPhase { get; set; } = "day";
    public string TargetStage { get; set; } = "fruiting";
    public string DailyStatusRule { get; set; } = "agreed";
    public string OverallStatus { get; set; } = "ok";
    public string OverallStatusText { get; set; } = "";
    public DashboardBannerDto? Banner { get; set; }
    public DashboardStartupDto Startup { get; set; } = new();
    public List<DashboardMetricDto> Metrics { get; set; } = [];
    public List<SafetyLatchDto> Latches { get; set; } = [];
    public List<DeviceDto> Devices { get; set; } = [];
    public List<ReadingDto> Readings { get; set; } = [];
    public List<ParameterStatusDto> Parameters { get; set; } = [];
    public List<ActuatorDto> Actuators { get; set; } = [];
    public List<AlertDto> ActiveAlerts { get; set; } = [];
}

public sealed class HistoryPointDto
{
    public DateTimeOffset Time { get; set; }
    public double? Value { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public double? Average { get; set; }
    public int? SampleCount { get; set; }
}

public sealed class HistoryDto
{
    public string Metric { get; set; } = "";
    public string Bucket { get; set; } = "hour";
    public bool SensorInstalled { get; set; }
    public DateTimeOffset From { get; set; }
    public DateTimeOffset To { get; set; }
    public string? Range { get; set; }
    public string? Day { get; set; }
    public HistorySummaryDto? Summary { get; set; }
    public List<HistoryBandDto> Bands { get; set; } = [];
    public List<ActuatorRunDto> ActuatorRuns { get; set; } = [];
    public List<HistoryPointDto> Points { get; set; } = [];
}

public sealed class ScheduleDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public bool Enabled { get; set; }
    public List<string> Days { get; set; } = [];
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    public bool DesiredOn { get; set; }
    public bool FollowsPhotoperiod { get; set; }
}

public sealed class CycleDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public bool Enabled { get; set; }
    public int OnSeconds { get; set; }
    public int OffSeconds { get; set; }
    public string? WindowStart { get; set; }
    public string? WindowEnd { get; set; }
    public List<string> Days { get; set; } = [];
    public bool FollowLightWindow { get; set; }
    public bool LinkIrrigationCount { get; set; }
    public string? Phase { get; set; }
    public int? RemainingSeconds { get; set; }
}

public sealed class RuleDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public Guid TargetActuatorId { get; set; }
    public string Phase { get; set; } = "any";
    public string Metric { get; set; } = "";
    public Guid? SourceDeviceId { get; set; }
    public string Operator { get; set; } = "";
    public string Anchor { get; set; } = "";
    public string? ThresholdParameterKey { get; set; }
    public double? AbsoluteThreshold { get; set; }
    public double? ResolvedThreshold { get; set; }
    public bool DesiredOn { get; set; }
}

public sealed class InterlockDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public int Priority { get; set; }
    public string Kind { get; set; } = "";
    public Guid? DeviceId { get; set; }
    public Guid? TargetActuatorId { get; set; }
    public string? TargetActuatorKind { get; set; }
    public string? Metric { get; set; }
    public string? Operator { get; set; }
    public string Anchor { get; set; } = "";
    public string? ThresholdParameterKey { get; set; }
    public double? Threshold { get; set; }
    public int? MaxRunSeconds { get; set; }
}

public sealed class StageSummaryDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Active { get; set; }
}

public sealed class SetpointDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Unit { get; set; } = "";
    public string SensorBinding { get; set; } = "";
    public bool Active { get; set; }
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
    public string BasisBadge { get; set; } = "";
    public string Applies { get; set; } = "always";
    public string? AlarmWhenWarning { get; set; }
    public string? AlarmWhenCritical { get; set; }
    public string? LowSideAlarmActiveWhen { get; set; }
    public bool IsCustomized { get; set; }
    public string? Notes { get; set; }
    public string SourcesJson { get; set; } = "[]";
    public List<string> Sources { get; set; } = [];
}

public sealed class StageDetailDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public string Description { get; set; } = "";
    public List<SetpointDto> Setpoints { get; set; } = [];
}

public sealed class ActiveStageDto
{
    public string StageKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string CultivarType { get; set; } = "";
    public string TimeZoneId { get; set; } = "";
    public string PhotoperiodStart { get; set; } = "";
}

public sealed class DiscoveryDto
{
    public bool Enabled { get; set; }
    public string Status { get; set; } = "stub";
    public string Message { get; set; } = "";
    public List<DiscoverySightingDto> Sightings { get; set; } = [];
}

public sealed class DiscoverySightingDto
{
    public string Source { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTimeOffset SeenAt { get; set; }
}

/// <summary>
/// JSON body of the Pi Flask <c>GET /api/host-metrics</c> document, also accepted by <c>POST /api/system/host-metrics</c> in Push mode.
/// </summary>
public sealed class HostMetricsDocument
{
    public DateTimeOffset? CollectedUtc { get; set; }
    public string? OverallHealth { get; set; }
    public List<string>? HealthReasons { get; set; }
    public double? HostUptimeSeconds { get; set; }
    public double? CpuTempC { get; set; }
    public bool? CpuThrottled { get; set; }
    public bool? UnderVoltage { get; set; }
    public bool? UnderVoltageSinceBoot { get; set; }
    public double? DiskFreeGb { get; set; }
    public double? DiskUsedPercent { get; set; }
    public bool? FilesystemReadOnly { get; set; }
    public List<string>? IpAddresses { get; set; }
    public string? WifiSsid { get; set; }
    public int? WifiSignalDbm { get; set; }
    public bool? ClockSynced { get; set; }
    public HostMetricsDetails? Details { get; set; }
}

public sealed class HostMetricsDetails
{
    public double? CpuLoadPercent { get; set; }
    public double? Load1m { get; set; }
    public double? MemoryUsedPercent { get; set; }
    public double? MemoryTotalMb { get; set; }
    public string? Model { get; set; }
    public string? OsVersion { get; set; }
    public Dictionary<string, string>? Services { get; set; }
    public int? FanRpm { get; set; }
    public double? SupplyVolts { get; set; }
    public string? ThrottledFlags { get; set; }
}

public sealed class SystemDeviceDto
{
    public Guid Id { get; set; }
    public string? NodeId { get; set; }
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Online { get; set; }
    public DateTimeOffset? LastSeenUtc { get; set; }
    public int? WifiSignalDbm { get; set; }
    public long? UptimeSeconds { get; set; }
    public string? FirmwareVersion { get; set; }
    public string? IpAddress { get; set; }
}

public sealed class ServiceStatusDto
{
    public string Name { get; set; } = "";
    public string Status { get; set; } = "stopped";
    public DateTimeOffset? LastRunUtc { get; set; }
    public string? LastError { get; set; }
}

public sealed class SystemStatusDto
{
    public string OverallHealth { get; set; } = "ok";
    public List<string> HealthReasons { get; set; } = [];
    public string ServerVersion { get; set; } = "";
    public DateTimeOffset ServerStartedUtc { get; set; }
    public double ServerUptimeSeconds { get; set; }
    public string? Hostname { get; set; }
    public double? HostUptimeSeconds { get; set; }
    public List<string> IpAddresses { get; set; } = [];
    public string? WifiSsid { get; set; }
    public int? WifiSignalDbm { get; set; }
    public double? CpuTempC { get; set; }
    public bool? CpuThrottled { get; set; }
    public bool? UnderVoltage { get; set; }
    public bool? UnderVoltageSinceBoot { get; set; }
    public double? CpuLoadPercent { get; set; }
    public double? Load1m { get; set; }
    public double? MemoryUsedPercent { get; set; }
    public double? MemoryTotalMb { get; set; }
    public double? DiskFreeGb { get; set; }
    public double? DiskUsedPercent { get; set; }
    public bool? FilesystemReadOnly { get; set; }
    public double? DatabaseSizeMb { get; set; }
    public bool? ClockSynced { get; set; }
    public DateTimeOffset? HostMetricsCollectedUtc { get; set; }
    public bool HostMetricsStale { get; set; }
    public string? PiModel { get; set; }
    public string? OsVersion { get; set; }
    public int? FanRpm { get; set; }
    public double? SupplyVolts { get; set; }
    public string? ThrottledFlags { get; set; }
    public DateTimeOffset? LastSensorReadingUtc { get; set; }
    public int ActiveAlertCount { get; set; }
    public List<SystemDeviceDto> Devices { get; set; } = [];
    public List<ServiceStatusDto> Services { get; set; } = [];
    public SystemTimeDto Time { get; set; } = new();
}

public sealed class DashboardBannerDto
{
    public string Severity { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
    public int MoreCount { get; set; }
    public long? AlertId { get; set; }
}

public sealed class DashboardStartupDto
{
    public string State { get; set; } = "normal";
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public string? HeldReason { get; set; }
}

public sealed class DashboardMetricDto
{
    public string Metric { get; set; } = "";
    public bool Installed { get; set; }
    public double? Value { get; set; }
    public string Unit { get; set; } = "";
    public string DisplayUnit { get; set; } = "";
    public string Status { get; set; } = "notInstalled";
    public string? Direction { get; set; }
    public double? Target { get; set; }
    public double? RangeLow { get; set; }
    public double? RangeHigh { get; set; }
    public double? WarnLow { get; set; }
    public double? WarnHigh { get; set; }
    public double? CritLow { get; set; }
    public double? CritHigh { get; set; }
    public double? BandPosition { get; set; }
    public string? ParameterKey { get; set; }
    public string? LightsOnParameterKey { get; set; }
    public double? LightsOnTarget { get; set; }
    public double? LightsOnRangeLow { get; set; }
    public double? LightsOnRangeHigh { get; set; }
    public DateTimeOffset? RecordedAt { get; set; }
    public List<DailyStatusDto> Days { get; set; } = [];
}

public sealed class DailyStatusDto
{
    public string Date { get; set; } = "";
    public string Status { get; set; } = "noData";
}

public sealed class MetricInventoryDto
{
    public string Metric { get; set; } = "";
    public bool Installed { get; set; }
    public string? SensorId { get; set; }
    public string? NodeId { get; set; }
    public string Unit { get; set; } = "";
    public DateTimeOffset? LastValidAt { get; set; }
    public string State { get; set; } = "notInstalled";
}

public sealed class PhWizardDto
{
    public string Metric { get; set; } = "ph";
    public bool TemperatureCompensated { get; set; }
    public string Note { get; set; } = "";
    public List<PhWizardStepDto> Steps { get; set; } = [];
}

public sealed class PhWizardStepDto
{
    public int Order { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public double? Standard { get; set; }
    public bool Required { get; set; }
    public bool ClearsPrior { get; set; }
}

public sealed class CalibrationSessionDto
{
    public Guid Id { get; set; }
    public string Metric { get; set; } = "ph";
    public string NodeId { get; set; } = "";
    public string SensorId { get; set; } = "";
    public string Status { get; set; } = "inProgress";
    public int Step { get; set; }
    public int StepCount { get; set; } = 5;
    public string StepKind { get; set; } = "prepare";
    public string StepName { get; set; } = "Prepare";
    public double? Standard { get; set; }
    public bool CanCapture { get; set; }
    public bool CanSkip { get; set; }
    public bool HighSkipped { get; set; }
    public string? PerformedBy { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public bool DosingPaused { get; set; }
    public PhStabilityDto Stability { get; set; } = new();
}

public sealed class PhStabilityDto
{
    public bool Stable { get; set; }
    public bool ReadyToCapture { get; set; }
    public string Label { get; set; } = "Waiting for readings";
    public double? Drift { get; set; }
    public string DriftUnit { get; set; } = "pH";
    public int WindowSeconds { get; set; } = 60;
    public int SampleCount { get; set; }
    public int MinimumSamples { get; set; } = 3;
    public double MaxDrift { get; set; } = 0.02;
    public string Rule { get; set; } = "";
}

public sealed class ActuatorOverrideDto
{
    public bool On { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public int? RemainingSeconds { get; set; }
    public bool UntilAuto { get; set; }
}

public sealed class ActuatorCycleDto
{
    public string? Phase { get; set; }
    public int? RemainingSeconds { get; set; }
    public DateTimeOffset? NextChangeAt { get; set; }
}

public sealed class HistorySummaryDto
{
    public double? Now { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public double? Average { get; set; }
    public double? TimeInTargetHours { get; set; }
    public double TotalHours { get; set; }
    public double? TodayMin { get; set; }
    public double? TodayMax { get; set; }
    public int HoursOutOfRange { get; set; }
}

public sealed class HistoryBandDto
{
    public DateTimeOffset FromUtc { get; set; }
    public DateTimeOffset ToUtc { get; set; }
    public string Phase { get; set; } = "always";
    public double? RangeLow { get; set; }
    public double? RangeHigh { get; set; }
    public double? WarnLow { get; set; }
    public double? WarnHigh { get; set; }
}

public sealed class ActuatorRunDto
{
    public Guid ActuatorId { get; set; }
    public string ActuatorKind { get; set; } = "";
    public DateTimeOffset OnFromUtc { get; set; }
    public DateTimeOffset ToUtc { get; set; }
}

public sealed class SafetyLatchDto
{
    public Guid Id { get; set; }
    public Guid? DeviceId { get; set; }
    public string NodeId { get; set; } = "";
    public string CutoffId { get; set; } = "";
    public string State { get; set; } = "cleared";
    public bool InputActive { get; set; }
    public bool InputKnown { get; set; }
    public string? LastRefusalReason { get; set; }
    public DateTimeOffset? LatchedUtc { get; set; }
    public string? AckBy { get; set; }
    public DateTimeOffset? AckUtc { get; set; }
    public string? AckNote { get; set; }
    public DateTimeOffset? ClearedUtc { get; set; }
}

public sealed class CalibrationDto
{
    public Guid Id { get; set; }
    public Guid SensorRowId { get; set; }
    public string? SensorId { get; set; }
    public string? NodeId { get; set; }
    public string Metric { get; set; } = "";
    public string Kind { get; set; } = "";
    public DateTimeOffset PerformedUtc { get; set; }
    public string PerformedBy { get; set; } = "";
    public string? PointsJson { get; set; }
    public string Result { get; set; } = "";
    public DateTimeOffset? NextDueUtc { get; set; }
    public string? Notes { get; set; }
    public string DueState { get; set; } = "ok";
}

public sealed class AlertPageDto
{
    public int Total { get; set; }
    public List<AlertDto> Items { get; set; } = [];
}

public sealed class AcknowledgeAllDto
{
    public int Acknowledged { get; set; }
}

public sealed class UiSnapshotDto
{
    public long SnapshotSeq { get; set; }
    public DateTimeOffset GeneratedAt { get; set; }
    public bool TimeTrusted { get; set; }
    public string ActiveStage { get; set; } = "";
    public string ActiveStageName { get; set; } = "";
    public string StageShortName { get; set; } = "";
    public string? ProfileSchemaVersion { get; set; }
    public string TargetStage { get; set; } = "fruiting";
    public long GlobalRevision { get; set; }
    public List<SetpointDto> Setpoints { get; set; } = [];
    public RestartEventDto? LatestRestart { get; set; }
    public List<ScheduleDto> Schedules { get; set; } = [];
    public List<CycleDto> Cycles { get; set; } = [];
    public List<AlertDto> Alerts { get; set; } = [];
    public List<TimerDto> Timers { get; set; } = [];
    public List<ReadingDto> Readings { get; set; } = [];
    public List<SafetyLatchDto> Latches { get; set; } = [];
    public List<CalibrationDto> Calibrations { get; set; } = [];
    public List<DesiredStateDto> DesiredStates { get; set; } = [];
    public List<ActuatorDto> Actuators { get; set; } = [];
    public DosingStateDto Dosing { get; set; } = new();
}

public sealed class DesiredStateDto
{
    public string ContractVersion { get; set; } = "1.0";
    public string NodeId { get; set; } = "";
    public long Revision { get; set; }
    public DateTimeOffset IssuedUtc { get; set; }
    public bool TimeTrusted { get; set; }
    public DateTimeOffset ServerTimeUtc { get; set; }
    public List<DesiredOutputDto> Outputs { get; set; } = [];
    public List<SafetyLatchDto> Latches { get; set; } = [];
    public OfflinePolicyDto OfflinePolicy { get; set; } = new();
}

public sealed class DesiredOutputDto
{
    public Guid ActuatorId { get; set; }
    public string Actuator { get; set; } = "";
    public string State { get; set; } = "off";
    public string Source { get; set; } = "";
    public int? EndsInS { get; set; }
    public int? MaxOnSeconds { get; set; }
    public DateTimeOffset? ExpiresUtc { get; set; }
}

public sealed class OfflinePolicyDto
{
    public string Mode { get; set; } = "cached_schedule";
    public int ServerWaitS { get; set; } = 60;
    public string MissingCache { get; set; } = "all_off";
    public string DosingWhileOffline { get; set; } = "off";
    public string NoTrustedTime { get; set; } = "continuous_off";
}

public sealed class RestartEventDto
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

public sealed class DosingStateDto
{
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

public sealed class CameraConfigDto
{
    public bool Enabled { get; set; }
    public string? LocalStreamUrl { get; set; }
    public string ProxyStreamUrl { get; set; } = "/api/camera/stream";
    public List<string> CaptureLocalTimes { get; set; } = [];
    public DateTimeOffset? LastCapturedAtUtc { get; set; }
    public int TotalStills { get; set; }
}

public sealed class CameraStillDto
{
    public long Id { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; }
    public string Slot { get; set; } = "";
    public string ImageUrl { get; set; } = "";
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

public sealed class CameraUnavailableDto
{
    public string Message { get; set; } = "";
}

public static class ApiText
{
    public const string FrontendKeyHeader = "X-Api-Key";
    public const string DeviceKeyHeader = "X-Device-Key";
}
