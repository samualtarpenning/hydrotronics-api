namespace Hydrotronics.Application.Updates;

public static class UpdateJobMachine
{
    public static readonly string[] JobStatuses = ["queued", "running", "succeeded", "partial", "failed", "cancelled"];
    public static readonly string[] TargetStages =
    [
        "queued", "downloading", "verifying", "pushing", "waiting-safe-state", "installing",
        "restarting", "health-check", "done", "failed", "rolled-back", "skipped"
    ];

    public static bool IsTerminalStage(string? stage)
        => stage is "done" or "failed" or "rolled-back" or "skipped";

    public static bool IsTerminalJob(string? status)
        => status is "succeeded" or "partial" or "failed" or "cancelled";

    public static bool IsActiveJob(string? status)
        => status is "queued" or "running";

    public static string ComputeJobStatus(IReadOnlyList<UpdateJobTargetDto> targets, bool cancelRequested)
    {
        if (targets.Count == 0)
        {
            return cancelRequested ? "cancelled" : "succeeded";
        }

        if (targets.Any(item => !IsTerminalStage(item.Stage)))
        {
            return targets.Any(item => item.Stage != "queued") || targets.Any(item => item.StartedUtc is not null)
                ? "running"
                : "queued";
        }

        var done = targets.Count(item => item.Stage == "done");
        var failed = targets.Count(item => item.Stage == "failed");
        var rolled = targets.Count(item => item.Stage == "rolled-back");
        var skipped = targets.Count(item => item.Stage == "skipped");
        var cancelledSkips = targets.Count(item => item.Stage == "skipped" && item.ErrorCode == UpdateCodes.Cancelled);

        if (cancelRequested && done == 0 && failed == 0 && rolled == 0 && cancelledSkips == skipped && skipped == targets.Count)
        {
            return "cancelled";
        }

        if (done == targets.Count)
        {
            return "succeeded";
        }

        if (done > 0 && (failed > 0 || rolled > 0 || skipped > 0))
        {
            return "partial";
        }

        if (cancelRequested && cancelledSkips > 0 && failed == 0 && rolled == 0)
        {
            return done > 0 ? "partial" : "cancelled";
        }

        if (failed > 0 || rolled > 0)
        {
            return "failed";
        }

        return skipped == targets.Count ? (cancelRequested ? "cancelled" : "failed") : "succeeded";
    }

    public static UpdateJobSummaryCountsDto Summarize(IReadOnlyList<UpdateJobTargetDto> targets) => new()
    {
        Done = targets.Count(item => item.Stage == "done"),
        Failed = targets.Count(item => item.Stage == "failed"),
        RolledBack = targets.Count(item => item.Stage == "rolled-back"),
        Skipped = targets.Count(item => item.Stage == "skipped")
    };

    public static bool CanCancel(UpdateJobDto job)
    {
        if (!IsActiveJob(job.Status) || IsTerminalJob(job.Status))
        {
            return false;
        }

        var remaining = job.Targets.Where(item => !IsTerminalStage(item.Stage)).ToList();
        if (remaining.Count == 0)
        {
            return false;
        }

        if (remaining.Count == 1
            && remaining[0].Target == UpdateTargets.ServerApi
            && remaining[0].Stage != "queued")
        {
            return false;
        }

        return true;
    }

    public static bool CanRetry(UpdateJobTargetDto target, bool force)
    {
        if (!IsTerminalStage(target.Stage))
        {
            return false;
        }

        return target.Stage != "done" || force;
    }

    public static void SkipQueued(UpdateJobDto job, string errorCode, string message, DateTimeOffset now)
    {
        foreach (var target in job.Targets.Where(item => item.Stage == "queued"))
        {
            target.Stage = "skipped";
            target.ErrorCode = errorCode;
            target.Message = message;
            target.FinishedUtc = now;
            target.Percent = null;
            Bump(job, target);
        }
    }

    public static void Bump(UpdateJobDto job, UpdateJobTargetDto target)
    {
        job.Seq++;
        target.Seq = job.Seq;
    }

    public static string NewJobId(DateTimeOffset utcNow, string suffix)
    {
        var stamp = utcNow.UtcDateTime;
        var hex = suffix.Length >= 4 ? suffix[..4].ToLowerInvariant() : suffix.PadRight(4, '0');
        return $"upd-{stamp:yyyyMMdd}-{stamp:HHmmss}-{hex}";
    }

    public static string NewCheckId(string suffix)
    {
        var hex = suffix.Length >= 8 ? suffix[..8].ToLowerInvariant() : suffix.PadRight(8, '0');
        return "chk-" + hex;
    }

    public static int ClampLimit(int? limit)
    {
        var value = limit ?? 20;
        if (value < 1)
        {
            return 1;
        }

        return Math.Min(value, 100);
    }
}
