using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Application.Status;

/// <summary>
/// Fills overallHealth when a snapshot did not bring one (native collection, or a Push body that omitted it).
/// Flask already sends these reason strings; the merger treats them as the host half and does not re-score CPU or disk.
/// </summary>
public static class HostHealthClassifier
{
    public static void Ensure(HostMetricsDocument document)
    {
        if (!string.IsNullOrWhiteSpace(document.OverallHealth))
        {
            document.HealthReasons ??= [];
            return;
        }

        var reasons = new List<string>();
        var critical = false;
        if (document.CpuTempC is double temp)
        {
            if (temp >= 80)
            {
                reasons.Add("CPU temperature critical");
                critical = true;
            }
            else if (temp >= 70)
            {
                reasons.Add("CPU temperature high");
            }
        }

        if (document.UnderVoltage == true)
        {
            reasons.Add("Undervoltage detected");
            critical = true;
        }
        else if (document.UnderVoltageSinceBoot == true)
        {
            reasons.Add(SystemHealthMerger.UnderVoltageSinceBootReason);
        }

        if (document.CpuThrottled == true)
        {
            reasons.Add("CPU throttled");
        }

        if (document.FilesystemReadOnly == true)
        {
            reasons.Add(SystemHealthMerger.FilesystemReadOnlyReason);
            critical = true;
        }

        if (document.DiskFreeGb is double free)
        {
            if (free < 0.5)
            {
                reasons.Add("Disk almost full");
                critical = true;
            }
            else if (free < 2)
            {
                reasons.Add("Low disk space");
            }
        }

        if (document.WifiSignalDbm is int wifi && wifi < -75)
        {
            reasons.Add("Weak Wi-Fi signal");
        }

        if (document.ClockSynced == false)
        {
            reasons.Add("Clock not synced (NTP)");
        }

        document.HealthReasons = reasons;
        document.OverallHealth = critical ? SystemHealthMerger.Critical : reasons.Count > 0 ? SystemHealthMerger.Warning : SystemHealthMerger.Ok;
    }
}
