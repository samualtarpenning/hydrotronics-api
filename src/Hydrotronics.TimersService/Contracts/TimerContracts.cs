using System.Text.Json.Serialization;

namespace Hydrotronics.TimersService.Contracts;

public sealed class TimerRuleDto
{
    public Guid Id { get; set; }
    public Guid ActuatorId { get; set; }
    public string DeviceKind { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public int Priority { get; set; }
    public string Mode { get; set; } = "";
    public List<string> DaysOfWeek { get; set; } = [];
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

public sealed class TimerRuleWriteRequest
{
    [JsonConverter(typeof(LenientNullableGuidConverter))]
    public Guid? ActuatorId { get; set; }
    public string DeviceKind { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public string Mode { get; set; } = "";
    [JsonConverter(typeof(DaysOfWeekConverter))]
    public List<string>? DaysOfWeek { get; set; }
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    public bool? DesiredOn { get; set; }
    public int? OnSeconds { get; set; }
    public int? OffSeconds { get; set; }
    public string? WindowStart { get; set; }
    public string? WindowEnd { get; set; }
    public bool FollowPhotoperiod { get; set; }
}

public sealed class TimerRuleEnabledRequest
{
    public bool Enabled { get; set; }
}

public sealed class TimerPreviewDto
{
    public string Date { get; set; } = "";
    public string TimeZone { get; set; } = "";
    public List<TimerPreviewDeviceDto> Devices { get; set; } = [];
}

public sealed class TimerPreviewDeviceDto
{
    public string DeviceKind { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public List<TimerPreviewIntervalDto> Intervals { get; set; } = [];
    public List<TimerPreviewSegmentDto> Segments { get; set; } = [];
}

public sealed class TimerPreviewSegmentDto
{
    public int StartSecond { get; set; }
    public int EndSecond { get; set; }
    public bool On { get; set; }
    public string Source { get; set; } = "";
    public Guid? RuleId { get; set; }
    public string? RuleName { get; set; }
}

public sealed class TimerRuleBatchRequest
{
    public List<TimerRuleWriteRequest> Rules { get; set; } = [];
    public string ReplaceExisting { get; set; } = "none";
    public bool DryRun { get; set; }
}

public sealed class TimerRuleBatchResultDto
{
    public List<TimerRuleDto> Created { get; set; } = [];
    public List<TimerRuleDto> Updated { get; set; } = [];
    public List<Guid> Deleted { get; set; } = [];
    public bool DryRun { get; set; }
}

public sealed class TimerPreviewIntervalDto
{
    public string StartTime { get; set; } = "";
    public string EndTime { get; set; } = "";
    public Guid RuleId { get; set; }
    public string RuleName { get; set; } = "";
    public string Mode { get; set; } = "";
    public bool DesiredOn { get; set; }
}

public sealed class TimerEvaluateDto
{
    public DateTimeOffset AtUtc { get; set; }
    public string TimeZone { get; set; } = "";
    public List<TimerDeviceStateDto> Devices { get; set; } = [];
}

public sealed class TimerDeviceStateDto
{
    public string DeviceKind { get; set; } = "";
    public Guid ActuatorId { get; set; }
    public bool DesiredOn { get; set; }
    public Guid? RuleId { get; set; }
    public string? RuleName { get; set; }
    public string? Mode { get; set; }
    public int Priority { get; set; }
}

public sealed class SettingsSnapshotDto
{
    public CameraSettingsDto Camera { get; set; } = new();
    public AirQualitySettingsDto AirQuality { get; set; } = new();
    public TimersSettingsDto Timers { get; set; } = new();
    public NetworkSettingsDto Network { get; set; } = new();
    public GeneralSettingsDto General { get; set; } = new();
}

public sealed class CameraSettingsDto
{
    public List<string> CaptureTimes { get; set; } = ["08:00", "18:00"];
    public int RetentionDays { get; set; } = 14;
    public string LocalStreamUrl { get; set; } = "";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class AirQualitySettingsDto
{
    public int SmoothingWindowMinutes { get; set; } = 5;
    public int BaselineHours { get; set; } = 24;
    public double EnterAbovePct { get; set; } = 10;
    public double ExitAbovePct { get; set; } = 7;
    public int HoldSeconds { get; set; } = 180;
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class TimersSettingsDto
{
    public string Timezone { get; set; } = "America/Chicago";
    public int DefaultPumpMaxRunSeconds { get; set; } = 900;
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class NetworkSettingsDto
{
    public string LocalSsid { get; set; } = "hydrotronics";
    public string UpdateChannel { get; set; } = "github-releases";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class GeneralSettingsDto
{
    public string SiteName { get; set; } = "Hydrotronics";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class CameraSettingsWriteRequest
{
    public List<string>? CaptureTimes { get; set; }
    public int? RetentionDays { get; set; }
    public string? LocalStreamUrl { get; set; }
}

public sealed class AirQualitySettingsWriteRequest
{
    public int? SmoothingWindowMinutes { get; set; }
    public int? BaselineHours { get; set; }
    public double? EnterAbovePct { get; set; }
    public double? ExitAbovePct { get; set; }
    public int? HoldSeconds { get; set; }
}

public sealed class TimersSettingsWriteRequest
{
    public string? Timezone { get; set; }
    public int? DefaultPumpMaxRunSeconds { get; set; }
}

public sealed class NetworkSettingsWriteRequest
{
    public string? LocalSsid { get; set; }
    public string? UpdateChannel { get; set; }
}

public sealed class GeneralSettingsWriteRequest
{
    public string? SiteName { get; set; }
}
