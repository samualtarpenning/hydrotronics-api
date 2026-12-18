using Hydrotronics.Application.Aggregation;
using Hydrotronics.Application.Alerts;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Status;
using Hydrotronics.Domain;

namespace Hydrotronics.Tests;

public class AggregationTests
{
    [Fact]
    public void HourlyBucketsIgnoreFaultsAndFloorToUtc()
    {
        var device = Guid.NewGuid();
        var samples = new[]
        {
            Sample(device, 20, new DateTimeOffset(2026, 6, 15, 15, 10, 0, TimeSpan.Zero), ReadingQuality.Valid),
            Sample(device, 22, new DateTimeOffset(2026, 6, 15, 15, 45, 0, TimeSpan.Zero), ReadingQuality.Valid),
            Sample(device, 99, new DateTimeOffset(2026, 6, 15, 15, 50, 0, TimeSpan.Zero), ReadingQuality.SensorFault),
            Sample(device, 21, new DateTimeOffset(2026, 6, 15, 15, 55, 0, TimeSpan.Zero), ReadingQuality.Derived)
        };

        var buckets = HourlyAggregator.Aggregate(samples);
        var bucket = Assert.Single(buckets);
        Assert.Equal(new DateTimeOffset(2026, 6, 15, 15, 0, 0, TimeSpan.Zero), bucket.HourStart);
        Assert.Equal(20, bucket.Min);
        Assert.Equal(22, bucket.Max);
        Assert.Equal(3, bucket.SampleCount);
        Assert.Equal(21, bucket.Average, 3);
    }

    private static ReadingSample Sample(Guid device, double value, DateTimeOffset at, ReadingQuality quality)
        => new(device, SensorMetric.Temperature, value, at, quality);
}

public class VpdTests
{
    [Fact]
    public void TwentyTwoCelsiusAndSixtyPercentIsAboutOneKpa()
    {
        var vpd = VpdCalculator.FromRelativeHumidity(22, 60);
        Assert.NotNull(vpd);
        Assert.InRange(vpd.Value, 1.05, 1.06);
    }
}

public class AlarmTests
{
    private static readonly SetpointLimits Limits = new(
        new ThresholdBand(null, 80),
        new ThresholdBand(null, 90),
        0.5,
        300,
        120);

    [Fact]
    public void WarningWaitsForPersistenceThenHysteresisHolds()
    {
        var start = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var pending = AlarmEvaluator.Evaluate(AlarmMemory.Fresh(), 81, Limits, start);
        Assert.Equal(AlarmTransition.None, pending.Transition);

        var raised = AlarmEvaluator.Evaluate(pending.Memory, 81, Limits, start.AddSeconds(300));
        Assert.Equal(AlarmTransition.RaiseWarning, raised.Transition);

        var held = AlarmEvaluator.Evaluate(raised.Memory, 79.6, Limits, start.AddSeconds(400));
        Assert.Equal(AlarmTransition.None, held.Transition);
        Assert.Equal(LatchSeverity.Warning, held.Memory.Severity);

        var cleared = AlarmEvaluator.Evaluate(held.Memory, 79.5, Limits, start.AddSeconds(401));
        Assert.Equal(AlarmTransition.Clear, cleared.Transition);
    }

    [Fact]
    public void CriticalUsesItsOwnPersistence()
    {
        var start = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var pending = AlarmEvaluator.Evaluate(AlarmMemory.Fresh(), 91, Limits, start);
        var raised = AlarmEvaluator.Evaluate(pending.Memory, 91, Limits, start.AddSeconds(120));
        Assert.Equal(AlarmTransition.RaiseCritical, raised.Transition);
    }

    [Fact]
    public void NullHighBoundDoesNotTrip()
    {
        var open = new SetpointLimits(new ThresholdBand(null, null), new ThresholdBand(null, null), 0.5, 300, 120);
        var result = AlarmEvaluator.Evaluate(AlarmMemory.Fresh(), 100, open, DateTimeOffset.UnixEpoch);
        Assert.Equal(AlarmTransition.None, result.Transition);
        Assert.Equal(LatchSeverity.Clear, result.Memory.Severity);
    }
}

public class HostMetricsTests
{
    [Fact]
    public void MapsFlaskDocumentIncludingNullPi5Fields()
    {
        const string json = """
            {
              "collectedUtc": "2026-12-16T04:12:00Z",
              "overallHealth": "warning",
              "healthReasons": ["Undervoltage occurred since boot"],
              "hostUptimeSeconds": 183245,
              "cpuTempC": 58.4,
              "cpuThrottled": false,
              "underVoltage": false,
              "underVoltageSinceBoot": true,
              "diskFreeGb": 21.7,
              "diskUsedPercent": 24.1,
              "filesystemReadOnly": false,
              "ipAddresses": ["192.168.1.42"],
              "wifiSsid": "Greenhouse",
              "wifiSignalDbm": -58,
              "clockSynced": true,
              "details": {
                "cpuLoadPercent": 12.3,
                "load1m": 0.41,
                "memoryUsedPercent": 37.5,
                "memoryTotalMb": 3792,
                "model": "Raspberry Pi 4 Model B Rev 1.5",
                "osVersion": "Debian GNU/Linux 12 (bookworm)",
                "services": { "hydrotronics": "active", "host-metrics": "active" },
                "fanRpm": null,
                "supplyVolts": null,
                "throttledFlags": "0x50000"
              }
            }
            """;

        var document = HostMetricsMapper.Parse(json);
        var status = new SystemStatusDto();
        HostMetricsMapper.Apply(status, document);
        Assert.Equal(58.4, status.CpuTempC);
        Assert.Equal(0.41, status.Load1m);
        Assert.True(status.UnderVoltageSinceBoot);
        Assert.Null(status.FanRpm);
        Assert.Null(status.SupplyVolts);
        Assert.Equal("0x50000", status.ThrottledFlags);
        Assert.Equal("Raspberry Pi 4 Model B Rev 1.5", status.PiModel);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 4, 12, 0, TimeSpan.Zero), status.HostMetricsCollectedUtc);
        Assert.Equal(["hydrotronics", "host-metrics"], status.Services.Select(service => service.Name));
        Assert.All(status.Services, service => Assert.Equal("running", service.Status));
        Assert.All(status.Services, service => Assert.Null(service.LastError));
        Assert.All(status.Services, service => Assert.Equal(status.HostMetricsCollectedUtc, service.LastRunUtc));
    }

    [Fact]
    public void HostUnitsMapToRunningDegradedOrStoppedAndLanAddressesComeFirst()
    {
        var status = new SystemStatusDto
        {
            Services = [new ServiceStatusDto { Name = "polling", Status = "running" }]
        };
        HostMetricsMapper.Apply(status, new HostMetricsDocument
        {
            CollectedUtc = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero),
            IpAddresses = ["169.254.10.2", "8.8.8.8", "10.0.0.4", "192.168.1.42", "172.16.0.9"],
            Details = new HostMetricsDetails
            {
                Services = new Dictionary<string, string>
                {
                    ["host-metrics"] = "failed",
                    ["hydrotronics"] = "inactive"
                }
            }
        });

        Assert.Equal(["polling", "hydrotronics", "host-metrics"], status.Services.Select(service => service.Name));
        Assert.Equal("stopped", status.Services[1].Status);
        Assert.Equal("inactive", status.Services[1].LastError);
        Assert.Equal("degraded", status.Services[2].Status);
        Assert.Equal("failed", status.Services[2].LastError);
        Assert.Equal(["10.0.0.4", "172.16.0.9", "192.168.1.42", "8.8.8.8", "169.254.10.2"], status.IpAddresses);
        Assert.Equal("running", HostMetricsMapper.MapUnitState("active"));
        Assert.Equal("degraded", HostMetricsMapper.MapUnitState("activating"));
        Assert.Equal("stopped", HostMetricsMapper.MapUnitState("unknown"));
    }

    [Theory]
    [InlineData(true, false, 10, true)]
    [InlineData(false, false, 10, false)]
    [InlineData(false, false, 31, true)]
    [InlineData(false, true, 10, true)]
    public void StaleWhenFetchFailsOrSucceedsTooLongAgo(bool never, bool failed, int ageSeconds, bool stale)
    {
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? success = never ? null : now.AddSeconds(-ageSeconds);
        Assert.Equal(stale, HostMetricsFreshness.IsStale(success, failed, now, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void MergerKeepsHostReasonsAndEscalatesDotNetFaults()
    {
        var merged = SystemHealthMerger.Merge(new HealthMergeInput
        {
            HostOverall = "warning",
            HostReasons = ["Undervoltage occurred since boot"],
            UnderVoltageSinceBoot = true,
            AnyDeviceOffline = true
        });
        Assert.Equal("critical", merged.Overall);
        Assert.Contains("Undervoltage occurred since boot", merged.Reasons);
        Assert.Contains(SystemHealthMerger.DeviceOfflineReason, merged.Reasons);
        Assert.Equal(2, merged.Reasons.Count);
    }

    [Fact]
    public void ReadOnlyFilesystemForcesCritical()
    {
        var merged = SystemHealthMerger.Merge(new HealthMergeInput { HostOverall = "ok", FilesystemReadOnly = true });
        Assert.Equal("critical", merged.Overall);
        Assert.Contains(SystemHealthMerger.FilesystemReadOnlyReason, merged.Reasons);
    }

    [Fact]
    public void StaleHostMetricsIsAWarning()
    {
        var merged = SystemHealthMerger.Merge(new HealthMergeInput { HostMetricsStale = true });
        Assert.Equal("warning", merged.Overall);
        Assert.Contains(SystemHealthMerger.HostUnavailableReason, merged.Reasons);
    }

    [Fact]
    public void SensorStaleUsesServerUptimeUntilTheFirstReading()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(SystemHealthEvaluator.IsSensorStale(null, now, TimeSpan.FromSeconds(10), 300));
        Assert.True(SystemHealthEvaluator.IsSensorStale(now.AddMinutes(-6), now, TimeSpan.FromHours(1), 300));
    }
}
