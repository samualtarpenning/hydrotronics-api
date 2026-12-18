using System.Text.Json;
using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Application.Status;

public static class HostMetricsMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static HostMetricsDocument Parse(string json)
    {
        var document = JsonSerializer.Deserialize<HostMetricsDocument>(json, Json);
        if (document is null)
        {
            throw new JsonException("Host metrics JSON was empty.");
        }

        return document;
    }

    public static void Apply(SystemStatusDto status, HostMetricsDocument? document)
    {
        if (document is null)
        {
            return;
        }

        status.HostUptimeSeconds = document.HostUptimeSeconds;
        status.CpuTempC = document.CpuTempC;
        status.CpuThrottled = document.CpuThrottled;
        status.UnderVoltage = document.UnderVoltage;
        status.UnderVoltageSinceBoot = document.UnderVoltageSinceBoot;
        status.DiskFreeGb = document.DiskFreeGb;
        status.DiskUsedPercent = document.DiskUsedPercent;
        status.FilesystemReadOnly = document.FilesystemReadOnly;
        status.IpAddresses = LanFirst(document.IpAddresses);
        status.WifiSsid = document.WifiSsid;
        status.WifiSignalDbm = document.WifiSignalDbm;
        status.ClockSynced = document.ClockSynced;
        status.HostMetricsCollectedUtc = document.CollectedUtc;
        if (document.Details is { } details)
        {
            status.CpuLoadPercent = details.CpuLoadPercent;
            status.Load1m = details.Load1m;
            status.MemoryUsedPercent = details.MemoryUsedPercent;
            status.MemoryTotalMb = details.MemoryTotalMb;
            status.PiModel = details.Model;
            status.OsVersion = details.OsVersion;
            status.FanRpm = details.FanRpm;
            status.SupplyVolts = details.SupplyVolts;
            status.ThrottledFlags = details.ThrottledFlags;
            MergeHostServices(status, details.Services, document.CollectedUtc);
        }
    }

    public static string MapUnitState(string? state) => state switch
    {
        "active" => "running",
        "failed" or "activating" or "deactivating" or "reloading" => "degraded",
        _ => "stopped"
    };

    public static List<string> LanFirst(IEnumerable<string>? addresses)
    {
        if (addresses is null)
        {
            return [];
        }

        return addresses
            .OrderBy(AddressRank)
            .ThenBy(address => address, StringComparer.Ordinal)
            .ToList();
    }

    private static void MergeHostServices(SystemStatusDto status, Dictionary<string, string>? services, DateTimeOffset? collectedUtc)
    {
        if (services is null || services.Count == 0)
        {
            return;
        }

        foreach (var name in services.Keys.OrderBy(HostServiceOrder).ThenBy(item => item, StringComparer.Ordinal))
        {
            var state = services[name];
            var row = status.Services.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
            if (row is null)
            {
                row = new ServiceStatusDto { Name = name };
                status.Services.Add(row);
            }

            row.Status = MapUnitState(state);
            row.LastRunUtc = collectedUtc;
            row.LastError = row.Status == "running" ? null : state;
        }
    }

    private static int HostServiceOrder(string name) => name switch
    {
        "hydrotronics" => 0,
        "host-metrics" => 1,
        _ => 2
    };

    private static int AddressRank(string address)
    {
        if (!TryIpv4(address, out var a, out var b))
        {
            return 3;
        }

        if (a == 10 || (a == 192 && b == 168) || (a == 172 && b is >= 16 and <= 31))
        {
            return 0;
        }

        return a == 169 && b == 254 ? 2 : 1;
    }

    private static bool TryIpv4(string address, out int a, out int b)
    {
        a = 0;
        b = 0;
        var parts = address.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        Span<int> octets = stackalloc int[4];
        for (var i = 0; i < 4; i++)
        {
            if (!int.TryParse(parts[i], out octets[i]) || octets[i] is < 0 or > 255)
            {
                return false;
            }
        }

        a = octets[0];
        b = octets[1];
        return true;
    }
}
