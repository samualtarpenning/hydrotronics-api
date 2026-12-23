namespace Hydrotronics.Application.Updates;

public static class UpdateCodes
{
    public const string JobInProgress = "UPD_JOB_IN_PROGRESS";
    public const string JobNotFound = "UPD_JOB_NOT_FOUND";
    public const string UnknownTarget = "UPD_UNKNOWN_TARGET";
    public const string NothingToInstall = "UPD_NOTHING_TO_INSTALL";
    public const string TargetOffline = "UPD_TARGET_OFFLINE";
    public const string NoInternet = "UPD_NO_INTERNET";
    public const string DownloadFailed = "UPD_DOWNLOAD_FAILED";
    public const string ChecksumMismatch = "UPD_CHECKSUM_MISMATCH";
    public const string PushFailed = "UPD_PUSH_FAILED";
    public const string InstallFailed = "UPD_INSTALL_FAILED";
    public const string HealthFailedRolledBack = "UPD_HEALTH_FAILED_ROLLED_BACK";
    public const string RollbackFailed = "UPD_ROLLBACK_FAILED";
    public const string BusyActuators = "UPD_BUSY_ACTUATORS";
    public const string OutsideWindow = "UPD_OUTSIDE_WINDOW";
    public const string OtaUnsupported = "UPD_OTA_UNSUPPORTED";
    public const string OtaFailed = "UPD_OTA_FAILED";
    public const string NoReleaseSource = "UPD_NO_RELEASE_SOURCE";
    public const string HelperUnavailable = "UPD_HELPER_UNAVAILABLE";
    public const string HelperTimeout = "UPD_HELPER_TIMEOUT";
    public const string JobNotCancellable = "UPD_JOB_NOT_CANCELLABLE";
    public const string TargetNotRetryable = "UPD_TARGET_NOT_RETRYABLE";
    public const string Cancelled = "UPD_CANCELLED";
    public const string InvalidSettings = "UPD_INVALID_SETTINGS";
    public const string ClientManaged = "UPD_CLIENT_MANAGED";

    public static int HttpStatus(string code) => code switch
    {
        JobInProgress or BusyActuators or OutsideWindow or JobNotCancellable or TargetNotRetryable => 409,
        TargetOffline => 409,
        JobNotFound => 404,
        UnknownTarget or NothingToInstall or InvalidSettings or ClientManaged => 400,
        ChecksumMismatch or OtaUnsupported or NoReleaseSource => 422,
        NoInternet or DownloadFailed or PushFailed => 502,
        HelperUnavailable => 503,
        InstallFailed => 500,
        _ => 400
    };

    public static string Title(string code) => code switch
    {
        JobInProgress => "Update job already in progress",
        JobNotFound => "Update job not found",
        UnknownTarget => "Unknown update target",
        NothingToInstall => "Nothing to install",
        TargetOffline => "Update target is offline",
        NoInternet => "Server cannot reach GitHub",
        DownloadFailed => "Update download failed",
        ChecksumMismatch => "Update checksum mismatch",
        PushFailed => "Failed to push the update to the node",
        InstallFailed => "Update install failed",
        HealthFailedRolledBack => "Health check failed and the previous version was restored",
        RollbackFailed => "Update rollback failed",
        BusyActuators => "Actuators are busy",
        OutsideWindow => "Outside the install window",
        OtaUnsupported => "Over-the-air update not supported",
        OtaFailed => "Firmware update failed",
        NoReleaseSource => "No release source",
        HelperUnavailable => "Updater helper is unavailable",
        HelperTimeout => "Updater helper timed out",
        JobNotCancellable => "Update job cannot be cancelled",
        TargetNotRetryable => "Update target cannot be retried",
        Cancelled => "Update cancelled",
        InvalidSettings => "Invalid update settings",
        ClientManaged => "Target is managed by the client",
        _ => "Update request failed"
    };

    public static string ProblemType(string code)
    {
        var slug = code.StartsWith("UPD_", StringComparison.Ordinal)
            ? code[4..].ToLowerInvariant().Replace('_', '-')
            : code.ToLowerInvariant();
        return "https://hydrotronicspro.com/problems/updates/" + slug;
    }
}

public sealed class UpdateProblemException : Exception
{
    public UpdateProblemException(string code, string detail, int? status = null, string? target = null, string? jobId = null)
        : base(detail)
    {
        Code = code;
        Status = status ?? UpdateCodes.HttpStatus(code);
        Target = target;
        JobId = jobId;
    }

    public string Code { get; }
    public int Status { get; }
    public string? Target { get; }
    public string? JobId { get; }
}
