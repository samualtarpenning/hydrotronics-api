using Microsoft.Extensions.Configuration;

namespace Hydrotronics.Infrastructure.Options;

public sealed class HydrotronicsOptions
{
    public const string Section = "Hydrotronics";
    public const string LegacySection = "Hydroponics";

    public static HydrotronicsOptions Bind(IConfiguration configuration)
    {
        var options = new HydrotronicsOptions();
        configuration.GetSection(LegacySection).Bind(options);
        configuration.GetSection(Section).Bind(options);
        return options;
    }

    public string Mode { get; set; } = "Simulated";
    public bool SeedDemo { get; set; } = true;
    public bool LoopEnabled { get; set; } = true;
    public int LoopIntervalSeconds { get; set; } = 5;
    public int HeartbeatTimeoutSeconds { get; set; } = 45;
    public int AggregationIntervalMinutes { get; set; } = 5;
    public int ReadingPersistIntervalMinutes { get; set; } = 60;
    public int RawRetentionDays { get; set; } = 14;
    public int HttpTimeoutSeconds { get; set; } = 3;
    public string SensorDeviceKey { get; set; } = "sim-sensor-key";
    public string RelayDeviceKey { get; set; } = "sim-relay-key";
    public string SensorHost { get; set; } = "simulated://sensor";
    public string RelayHost { get; set; } = "simulated://relay";
    public bool DiscoveryEnabled { get; set; }
    public int DiscoveryPort { get; set; } = 42100;
    public string ServerVersion { get; set; } = "1.0.0";
    public string TimeTrust { get; set; } = "auto";

    /// <summary>
    /// Root clock helper. Empty uses <c>/usr/local/bin/hydrotronics-time</c>.
    /// A path that is not installed makes the API keep the stored clock and skip sudo.
    /// </summary>
    public string TimeHelperPath { get; set; } = "";

    public bool IsSimulated => Mode.Equals("Simulated", StringComparison.OrdinalIgnoreCase);
}

public sealed class AuthOptions
{
    public const string Section = "Auth";
    public string ApiKey { get; set; } = "dev-frontend-key";
}

public enum HostMetricsSource
{
    Flask,
    Native,
    Push
}

public sealed class HostMetricsOptions
{
    public const string Section = "HostMetrics";
    public string Source { get; set; } = "Flask";
    public string BaseUrl { get; set; } = "http://127.0.0.1:5055";
    public int PollIntervalSeconds { get; set; } = 10;
    public int TimeoutSeconds { get; set; } = 2;
    public int StaleAfterSeconds { get; set; } = 30;
    public int SensorStaleSeconds { get; set; } = 300;
    public int WarningWifiDbm { get; set; } = -75;

    public HostMetricsSource ParsedSource => Source.Trim().ToLowerInvariant() switch
    {
        "native" => HostMetricsSource.Native,
        "push" => HostMetricsSource.Push,
        _ => HostMetricsSource.Flask
    };
}

public sealed class SystemStatusOptions
{
    public const string Section = "SystemStatus";
    public int SampleIntervalSeconds { get; set; } = 10;
}

public sealed class TimeSyncOptions
{
    public const string Section = "TimeSync";

    /// <summary>How often to recheck a synced or manual clock. Default is one hour.</summary>
    public int IntervalSeconds { get; set; } = 3600;

    /// <summary>How often to nudge NTP while it is enabled but not synchronized.</summary>
    public int RetrySeconds { get; set; } = 120;

    /// <summary>Monotonic-versus-server drift that counts as a step correction.</summary>
    public int ClockJumpSeconds { get; set; } = 120;
}

public sealed class CameraOptions
{
    public const string Section = "Camera";
    public const string DefaultStillsDirectory = "/var/lib/hydrotronics/camera/stills";

    public bool Enabled { get; set; }
    public string? LocalStreamUrl { get; set; }
    public string? UpstreamStreamUrl { get; set; }
    public string? SnapshotUrl { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string StillsDirectory { get; set; } = DefaultStillsDirectory;
    public string[] CaptureLocalTimes { get; set; } = ["08:00", "18:00"];
    public string TimeZoneId { get; set; } = "America/Chicago";
    public int RetentionDays { get; set; } = 365;

    public bool HasCredentials => !string.IsNullOrWhiteSpace(Username);
    public bool StreamConfigured => Enabled && !string.IsNullOrWhiteSpace(UpstreamStreamUrl);
    public bool SnapshotConfigured => Enabled && !string.IsNullOrWhiteSpace(SnapshotUrl);
}

public sealed record DataPaths(string DatabasePath);
