using System.Text.Json;

namespace Hydrotronics.Application.Updates;

public sealed class UpdateInventoryDto
{
    public DateTimeOffset? LastCheckedUtc { get; set; }
    public bool CheckInProgress { get; set; }
    public string? ActiveJobId { get; set; }
    public bool ServerHasInternet { get; set; }
    public List<UpdateTargetDto> Targets { get; set; } = [];
}

public sealed class UpdateTargetDto
{
    public string Target { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string InstallMethod { get; set; } = "";
    public string? CurrentVersion { get; set; }
    public string? AvailableVersion { get; set; }
    public string? ReleaseNotes { get; set; }
    public DateTimeOffset? ReleasedUtc { get; set; }
    public string? ReleaseUrl { get; set; }
    public long? SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public bool RestartRequired { get; set; }
    public bool Online { get; set; }
    public DateTimeOffset? LastCheckedUtc { get; set; }
    public string UpdateState { get; set; } = "unknown";
    public string? BlockedReason { get; set; }
    public bool ManagedByServer { get; set; }
}

public sealed class UpdateCheckRequest
{
    public List<string>? Targets { get; set; }
}

public sealed class UpdateCheckAcceptedDto
{
    public string JobId { get; set; } = "";
    public string Kind { get; set; } = "check";
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedUtc { get; set; }
}

public sealed class UpdateInstallRequest
{
    public JsonElement Targets { get; set; }
    public bool Force { get; set; }
}

public sealed class UpdateInstallAcceptedDto
{
    public string JobId { get; set; } = "";
    public string Status { get; set; } = "queued";
    public DateTimeOffset CreatedUtc { get; set; }
    public List<string> Targets { get; set; } = [];
    public string StatusUrl { get; set; } = "";
    public string? RetryOf { get; set; }
}

public sealed class UpdateJobDto
{
    public string JobId { get; set; } = "";
    public string Kind { get; set; } = "install";
    public string Status { get; set; } = "queued";
    public string Trigger { get; set; } = "manual";
    public bool Force { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public bool CancelRequested { get; set; }
    public UpdateServerRestartDto ServerRestart { get; set; } = new();
    public List<UpdateJobTargetDto> Targets { get; set; } = [];
    public int Seq { get; set; }
    public int? HelperExitCode { get; set; }
    public string? HelperOutputTail { get; set; }
    public DateTimeOffset? HelperStartedUtc { get; set; }
}

public sealed class UpdateServerRestartDto
{
    public bool Expected { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? BackOnlineUtc { get; set; }
}

public sealed class UpdateJobTargetDto
{
    public string Target { get; set; } = "";
    public int Order { get; set; }
    public string? FromVersion { get; set; }
    public string? ToVersion { get; set; }
    public string Stage { get; set; } = "queued";
    public int? Percent { get; set; }
    public string? Message { get; set; }
    public string? ErrorCode { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public string? RolledBackTo { get; set; }
    public int Seq { get; set; }
}

public sealed class UpdateJobListDto
{
    public List<UpdateJobSummaryDto> Jobs { get; set; } = [];
}

public sealed class UpdateJobSummaryDto
{
    public string JobId { get; set; } = "";
    public string Kind { get; set; } = "install";
    public string Status { get; set; } = "queued";
    public string Trigger { get; set; } = "manual";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public UpdateJobSummaryCountsDto Summary { get; set; } = new();
}

public sealed class UpdateJobSummaryCountsDto
{
    public int Done { get; set; }
    public int Failed { get; set; }
    public int RolledBack { get; set; }
    public int Skipped { get; set; }
}

public sealed class UpdateCancelAcceptedDto
{
    public string JobId { get; set; } = "";
    public bool CancelRequested { get; set; }
}

public sealed class UpdateProgressEventDto
{
    public string JobId { get; set; } = "";
    public string Target { get; set; } = "";
    public string Stage { get; set; } = "";
    public int? Percent { get; set; }
    public UpdateProgressErrorDto? Error { get; set; }
    public int Seq { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
}

public sealed class UpdateProgressErrorDto
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class UpdateJobCompletedEventDto
{
    public string JobId { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTimeOffset FinishedUtc { get; set; }
    public List<UpdateJobCompletedTargetDto> Targets { get; set; } = [];
    public string ServerVersion { get; set; } = "";
}

public sealed class UpdateJobCompletedTargetDto
{
    public string Target { get; set; } = "";
    public string Stage { get; set; } = "";
    public string? FromVersion { get; set; }
    public string? ToVersion { get; set; }
    public string? ErrorCode { get; set; }
}

public sealed class UpdatesAvailableEventDto
{
    public DateTimeOffset CheckedUtc { get; set; }
    public List<UpdatesAvailableTargetDto> Targets { get; set; } = [];
}

public sealed class UpdatesAvailableTargetDto
{
    public string Target { get; set; } = "";
    public string? CurrentVersion { get; set; }
    public string? AvailableVersion { get; set; }
}

public sealed class UpdateSettingsDto
{
    public string AutoCheck { get; set; } = "daily";
    public UpdateInstallWindowDto? InstallWindow { get; set; } = new();
    public bool AutoInstall { get; set; }
    public bool SkipWhileActuatorsBusy { get; set; } = true;
    public string BusyPolicy { get; set; } = "wait";
    public int BusyWaitMaxMinutes { get; set; } = 30;
    public string Channel { get; set; } = "stable";
}

public sealed class UpdateInstallWindowDto
{
    public string Start { get; set; } = "02:00";
    public string End { get; set; } = "04:00";
    public string TimeZone { get; set; } = "America/Chicago";
}

public sealed class CachedReleaseInfo
{
    public string Target { get; set; } = "";
    public string? CurrentVersion { get; set; }
    public string? AvailableVersion { get; set; }
    public string? ReleaseNotes { get; set; }
    public DateTimeOffset? ReleasedUtc { get; set; }
    public string? ReleaseUrl { get; set; }
    public long? SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public string? AssetName { get; set; }
    public string? Tag { get; set; }
    public DateTimeOffset CheckedUtc { get; set; }
}
