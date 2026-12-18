namespace Hydrotronics.Application.Status;

public sealed record SystemHealthThresholds
{
    public int SensorStaleSeconds { get; init; } = 300;
    public int WarningWifiDbm { get; init; } = -75;
}

public sealed record HealthMergeInput
{
    public string? HostOverall { get; init; }
    public IReadOnlyList<string>? HostReasons { get; init; }
    public bool HostMetricsStale { get; init; }
    public bool? FilesystemReadOnly { get; init; }
    public bool? UnderVoltageSinceBoot { get; init; }
    public bool AnyDeviceOffline { get; init; }
    public bool SensorStale { get; init; }
    public bool AnyServiceDegraded { get; init; }
    public IReadOnlyList<int?> NodeWifiSignalDbm { get; init; } = [];
    public int WarningWifiDbm { get; init; } = -75;
}

public static class HostMetricsFreshness
{
    public static bool IsStale(DateTimeOffset? lastSuccessUtc, bool lastAttemptFailed, DateTimeOffset now, TimeSpan staleAfter)
    {
        if (lastSuccessUtc is null || lastAttemptFailed)
        {
            return true;
        }

        return now - lastSuccessUtc.Value > staleAfter;
    }
}

public static class SystemHealthMerger
{
    public const string Ok = "ok";
    public const string Warning = "warning";
    public const string Critical = "critical";
    public const string FilesystemReadOnlyReason = "Filesystem is read-only";
    public const string UnderVoltageSinceBootReason = "Undervoltage occurred since boot";
    public const string DeviceOfflineReason = "A device is offline.";
    public const string SensorStaleReason = "No sensor reading for more than the stale limit.";
    public const string ServiceDegradedReason = "A background service is degraded.";
    public const string HostUnavailableReason = "Host metrics unavailable";
    public const string NodeWifiReason = "Wi-Fi signal is weak on a node.";

    public static (string Overall, IReadOnlyList<string> Reasons) Merge(HealthMergeInput input)
    {
        var reasons = new List<string>();
        var rank = Rank(input.HostOverall);
        foreach (var reason in input.HostReasons ?? [])
        {
            Add(reasons, reason);
        }

        if (input.FilesystemReadOnly == true)
        {
            Add(reasons, FilesystemReadOnlyReason);
            rank = Math.Max(rank, 2);
        }

        if (input.UnderVoltageSinceBoot == true)
        {
            Add(reasons, UnderVoltageSinceBootReason);
            rank = Math.Max(rank, 1);
        }

        if (input.AnyDeviceOffline)
        {
            Add(reasons, DeviceOfflineReason);
            rank = Math.Max(rank, 2);
        }

        if (input.SensorStale)
        {
            Add(reasons, SensorStaleReason);
            rank = Math.Max(rank, 2);
        }

        if (input.AnyServiceDegraded)
        {
            Add(reasons, ServiceDegradedReason);
            rank = Math.Max(rank, 1);
        }

        if (input.HostMetricsStale)
        {
            Add(reasons, HostUnavailableReason);
            rank = Math.Max(rank, 1);
        }

        foreach (var signal in input.NodeWifiSignalDbm)
        {
            if (signal is int dbm && dbm < input.WarningWifiDbm)
            {
                Add(reasons, NodeWifiReason);
                rank = Math.Max(rank, 1);
                break;
            }
        }

        var overall = rank switch
        {
            >= 2 => Critical,
            1 => Warning,
            _ => Ok
        };
        return (overall, reasons);
    }

    public static int Rank(string? health) => health?.Trim().ToLowerInvariant() switch
    {
        Critical => 2,
        Warning => 1,
        _ => 0
    };

    private static void Add(List<string> reasons, string reason)
    {
        if (reasons.Any(existing => string.Equals(existing, reason, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        reasons.Add(reason);
    }
}

public static class SystemHealthEvaluator
{
    public static bool IsSensorStale(DateTimeOffset? lastSensorReadingUtc, DateTimeOffset now, TimeSpan serverUptime, int staleSeconds)
    {
        var limit = TimeSpan.FromSeconds(Math.Max(1, staleSeconds));
        if (lastSensorReadingUtc is DateTimeOffset last)
        {
            return now - last > limit;
        }

        return serverUptime > limit;
    }
}
