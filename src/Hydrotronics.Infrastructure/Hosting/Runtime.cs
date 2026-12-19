using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Time;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Status;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Hosting;

public sealed class GrowSync
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IDisposable> LockAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        return new Releaser(_gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

public sealed class LoopCadence
{
    public DateTimeOffset? LastAggregationUtc { get; set; }
    public DateTimeOffset? LastReadingPersistUtc { get; set; }
}

public sealed class ServiceHealthTracker
{
    public static readonly string[] Names = ["polling", "aggregation", "scheduler", "automation", "timers"];
    private readonly object _gate = new();
    private readonly Dictionary<string, ServiceStatusDto> _services;

    public ServiceHealthTracker(bool enabled)
    {
        _services = Names.ToDictionary(
            name => name,
            name => new ServiceStatusDto { Name = name, Status = enabled ? "running" : "stopped" },
            StringComparer.Ordinal);
    }

    public void Mark(string name, bool success, string? error, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_services.TryGetValue(name, out var entry))
            {
                return;
            }

            entry.LastRunUtc = now;
            entry.LastError = success ? null : Trim(error);
            entry.Status = success ? "running" : "degraded";
        }
    }

    public IReadOnlyList<ServiceStatusDto> Snapshot()
    {
        lock (_gate)
        {
            return _services.Values.Select(entry => new ServiceStatusDto
            {
                Name = entry.Name,
                Status = entry.Status,
                LastRunUtc = entry.LastRunUtc,
                LastError = entry.LastError
            }).ToList();
        }
    }

    private static string? Trim(string? error)
        => string.IsNullOrWhiteSpace(error) ? "failed" : error.Length <= 300 ? error : error[..300];
}

public sealed class HostMetricsState
{
    private readonly object _gate = new();
    private HostMetricsDocument? _document;
    private DateTimeOffset? _lastSuccessUtc;
    private bool _lastAttemptFailed;

    public DateTimeOffset ServerStartedUtc { get; } = DateTimeOffset.UtcNow;

    public void RecordSuccess(HostMetricsDocument document, DateTimeOffset now)
    {
        HostHealthClassifier.Ensure(document);
        lock (_gate)
        {
            _document = document;
            _lastSuccessUtc = now;
            _lastAttemptFailed = false;
        }
    }

    public void RecordFailure()
    {
        lock (_gate)
        {
            _lastAttemptFailed = true;
        }
    }

    public (HostMetricsDocument? Document, bool Stale) View(DateTimeOffset now, TimeSpan staleAfter)
    {
        lock (_gate)
        {
            return (_document, HostMetricsFreshness.IsStale(_lastSuccessUtc, _lastAttemptFailed, now, staleAfter));
        }
    }
}

public sealed class FlaskHostMetricsClient(HttpClient http)
{
    public async Task<HostMetricsDocument> GetAsync(CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var response = await http.GetAsync("api/host-metrics", cancellationToken);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                return HostMetricsMapper.Parse(json);
            }
            catch (Exception ex) when (attempt == 0 && !cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
            {
                last = ex;
                await Task.Delay(200, cancellationToken);
            }
        }

        throw last ?? new HttpRequestException("Host metrics fetch failed.");
    }
}

public sealed class NativeHostMetricsCollector
{
    private readonly object _gate = new();
    private HostParsers.CpuSample? _previousCpu;

    public HostMetricsDocument Collect()
    {
        var document = new HostMetricsDocument
        {
            CollectedUtc = DateTimeOffset.UtcNow,
            Details = new HostMetricsDetails
            {
                FanRpm = null,
                SupplyVolts = null
            }
        };

        document.HostUptimeSeconds = HostParsers.ParseUptimeSeconds(Read("/proc/uptime"));
        document.CpuTempC = ReadCpuTemp();
        var mem = HostParsers.ParseMeminfo(Read("/proc/meminfo"));
        document.Details.MemoryUsedPercent = mem.UsedPercent;
        document.Details.MemoryTotalMb = mem.TotalMb;
        document.Details.Load1m = HostParsers.ParseLoad1(Read("/proc/loadavg"));
        document.Details.CpuLoadPercent = ReadCpuPercent();
        ApplyDisk(document);
        ApplyNetwork(document);
        ApplyThrottle(document);
        ApplyIdentity(document);
        document.ClockSynced = File.Exists("/run/systemd/timesync/synchronized")
            ? true
            : HostParsers.ParseTimedatectl(Run("timedatectl", "show", "-p", "NTPSynchronized", "--value"));
        HostHealthClassifier.Ensure(document);
        return document;
    }

    private double? ReadCpuPercent()
    {
        var sample = HostParsers.ParseCpu(Read("/proc/stat"));
        if (sample is null)
        {
            return null;
        }

        lock (_gate)
        {
            var previous = _previousCpu;
            _previousCpu = sample;
            return previous is null ? null : HostParsers.CpuPercent(previous.Value, sample.Value);
        }
    }

    private static void ApplyDisk(HostMetricsDocument document)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("HYDRO_DISK_PATH");
            if (string.IsNullOrWhiteSpace(path))
            {
                path = "/";
            }

            var info = new DriveInfo(path);
            if (!info.IsReady || info.TotalSize <= 0)
            {
                return;
            }

            document.DiskFreeGb = Math.Round(info.AvailableFreeSpace / 1_000_000_000d, 2);
            document.DiskUsedPercent = Math.Round(100d * (info.TotalSize - info.AvailableFreeSpace) / info.TotalSize, 1);
            document.FilesystemReadOnly = MountIsReadOnly(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private static bool? MountIsReadOnly(string path)
    {
        var mounts = Read("/proc/mounts");
        if (mounts is null)
        {
            return null;
        }

        string? best = null;
        string? options = null;
        foreach (var line in mounts.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ');
            if (parts.Length < 4)
            {
                continue;
            }

            var mount = parts[1].Replace("\\040", " ", StringComparison.Ordinal);
            if (path.StartsWith(mount, StringComparison.Ordinal) && (best is null || mount.Length > best.Length))
            {
                best = mount;
                options = parts[3];
            }
        }

        if (options is null)
        {
            return null;
        }

        return options.Split(',').Contains("ro");
    }

    private static void ApplyNetwork(HostMetricsDocument document)
    {
        try
        {
            document.IpAddresses = HostMetricsMapper.LanFirst(Dns.GetHostAddresses(Dns.GetHostName())
                .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                .Select(address => address.ToString())
                .Distinct());
        }
        catch (SocketException)
        {
            document.IpAddresses = [];
        }

        var wireless = HostParsers.ParseProcWireless(Read("/proc/net/wireless"));
        var link = HostParsers.ParseIwLink(Run("iw", "dev", string.IsNullOrEmpty(wireless.Iface) ? "wlan0" : wireless.Iface, "link"));
        document.WifiSsid = link.Ssid ?? NullIfEmpty(Run("iwgetid", "-r")) ?? NmcliActiveSsid(Run("nmcli", "-t", "-f", "active,ssid", "dev", "wifi"));
        var dbm = link.Dbm ?? wireless.Dbm;
        if (dbm is > 0)
        {
            dbm -= 256;
        }

        document.WifiSignalDbm = dbm;
    }

    private static void ApplyThrottle(HostMetricsDocument document)
    {
        if (!File.Exists("/usr/bin/vcgencmd"))
        {
            return;
        }

        var text = Run("/usr/bin/vcgencmd", "get_throttled");
        var parsed = HostParsers.ParseThrottled(text);
        document.CpuThrottled = parsed.Throttled;
        document.UnderVoltage = parsed.UnderVoltage;
        var hex = ExtractHex(text);
        if (hex is null || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags))
        {
            return;
        }

        document.CpuThrottled = (flags & 0x4) != 0 || (flags & 0x8) != 0;
        document.UnderVoltage = (flags & 0x1) != 0;
        document.UnderVoltageSinceBoot = (flags & 0x10000) != 0;
        document.Details!.ThrottledFlags = "0x" + flags.ToString("X");
    }

    private static void ApplyIdentity(HostMetricsDocument document)
    {
        document.Details!.Model = Read("/proc/device-tree/model")?.Trim('\0', ' ', '\n');
        var release = Read("/etc/os-release");
        if (release is null)
        {
            return;
        }

        foreach (var line in release.Split('\n'))
        {
            if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
            {
                document.Details.OsVersion = line["PRETTY_NAME=".Length..].Trim().Trim('"');
            }
        }
    }

    private static double? ReadCpuTemp()
    {
        var text = Read("/sys/class/thermal/thermal_zone0/temp");
        return double.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milli) ? milli / 1000d : null;
    }

    private static string? ExtractHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var index = text.IndexOf("0x", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var hex = text[(index + 2)..].Trim();
        var end = hex.IndexOfAny([' ', '\n', '\r']);
        return end < 0 ? hex : hex[..end];
    }

    private static string? Read(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Run(string file, params string[] args)
    {
        try
        {
            if (!file.Contains('/'))
            {
                file = FindOnPath(file) ?? file;
            }

            if (file.Contains('/') && !File.Exists(file))
            {
                return null;
            }

            var info = new ProcessStartInfo
            {
                FileName = file,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var arg in args)
            {
                info.ArgumentList.Add(arg);
            }

            using var process = Process.Start(info);
            if (process is null || !process.WaitForExit(2000))
            {
                try
                {
                    process?.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                return null;
            }

            return process.StandardOutput.ReadToEnd().Trim();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? FindOnPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (path is null)
        {
            return null;
        }

        foreach (var dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? NmcliActiveSsid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith("yes:", StringComparison.Ordinal))
            {
                continue;
            }

            var raw = line[4..];
            var ssid = new StringBuilder(raw.Length);
            for (var index = 0; index < raw.Length; index++)
            {
                if (raw[index] == '\\' && index + 1 < raw.Length)
                {
                    ssid.Append(raw[index + 1]);
                    index++;
                    continue;
                }

                ssid.Append(raw[index]);
            }

            return NullIfEmpty(ssid.ToString());
        }

        return null;
    }
}

public sealed class SystemStatusBuilder(
    HydrotronicsDbContext db,
    HostMetricsState host,
    ServiceHealthTracker services,
    IOptions<HostMetricsOptions> metrics,
    DataPaths paths,
    TimeProvider time,
    ISystemTimeService systemTime,
    Services.LiveReadingStore liveReadings) : ISystemStatusSource
{
    public async Task<SystemStatusDto> BuildAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var options = metrics.Value;
        var (document, stale) = host.View(now, TimeSpan.FromSeconds(Math.Max(1, options.StaleAfterSeconds)));
        var devices = await db.Devices.AsNoTracking().OrderBy(device => device.Name).ToListAsync(cancellationToken);
        var storedLast = await db.Readings.AsNoTracking()
            .Where(reading => reading.Quality != Domain.ReadingQuality.SensorFault)
            .OrderByDescending(reading => reading.RecordedAt)
            .Select(reading => (DateTimeOffset?)reading.RecordedAt)
            .FirstOrDefaultAsync(cancellationToken);
        var liveLast = liveReadings.LastValidUtc();
        var lastReading = liveLast is DateTimeOffset live && (storedLast is null || live >= storedLast) ? live : storedLast;
        var alerts = await db.Alerts.CountAsync(alert => alert.Active, cancellationToken);
        var serviceSnapshot = services.Snapshot();
        var status = new SystemStatusDto
        {
            ServerVersion = ServerVersion.Current,
            ServerStartedUtc = host.ServerStartedUtc,
            ServerUptimeSeconds = Math.Max(0, (now - host.ServerStartedUtc).TotalSeconds),
            Hostname = Environment.MachineName,
            DatabaseSizeMb = DatabaseMegabytes(paths.DatabasePath),
            LastSensorReadingUtc = lastReading,
            ActiveAlertCount = alerts,
            HostMetricsStale = stale,
            Services = serviceSnapshot.ToList(),
            Devices = devices.Select(device => new SystemDeviceDto
            {
                Id = device.Id,
                NodeId = device.NodeId,
                Name = device.Name,
                Role = Application.Text.ApiTextMaps.RoleToken(device.Role),
                Online = device.Status == Domain.DeviceStatus.Online,
                LastSeenUtc = device.LastSeenAt,
                WifiSignalDbm = device.WifiSignalDbm,
                UptimeSeconds = device.UptimeSeconds,
                FirmwareVersion = device.FirmwareVersion,
                IpAddress = device.ReportedIp
            }).ToList()
        };
        HostMetricsMapper.Apply(status, document);
        var reading = await systemTime.ReadAsync(cancellationToken);
        status.Time = reading.Time;
        if (reading.ClockSyncKnown)
        {
            status.ClockSynced = reading.Time.NtpSynced;
        }

        var merged = SystemHealthMerger.Merge(new HealthMergeInput
        {
            HostOverall = document?.OverallHealth,
            HostReasons = document?.HealthReasons,
            HostMetricsStale = stale,
            FilesystemReadOnly = document?.FilesystemReadOnly,
            UnderVoltageSinceBoot = document?.UnderVoltageSinceBoot,
            AnyDeviceOffline = devices.Any(device => device.Status == Domain.DeviceStatus.Offline),
            SensorStale = SystemHealthEvaluator.IsSensorStale(lastReading, now, now - host.ServerStartedUtc, options.SensorStaleSeconds),
            AnyServiceDegraded = serviceSnapshot.Any(service => service.Status == "degraded"),
            NodeWifiSignalDbm = devices.Select(device => device.WifiSignalDbm).ToList(),
            WarningWifiDbm = options.WarningWifiDbm
        });
        status.OverallHealth = merged.Overall;
        status.HealthReasons = merged.Reasons.ToList();
        return status;
    }

    private static double DatabaseMegabytes(string path)
    {
        if (!File.Exists(path))
        {
            return 0;
        }

        return new FileInfo(path).Length / 1024d / 1024d;
    }
}

public interface ISystemStatusPublisher
{
    Task PublishAsync(CancellationToken cancellationToken);
}

public sealed class StatusPublisher(IServiceScopeFactory scopes, ILiveNotifier live) : ISystemStatusPublisher
{
    public async Task PublishAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var status = await scope.ServiceProvider.GetRequiredService<SystemStatusBuilder>().BuildAsync(cancellationToken);
        await live.SystemStatusAsync(status, cancellationToken);
    }
}

public sealed class GrowLoopService(
    IServiceScopeFactory scopes,
    IOptions<HydrotronicsOptions> options,
    ILogger<GrowLoopService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.LoopEnabled)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var gateway = scope.ServiceProvider.GetRequiredService<Application.Devices.IDeviceGateway>();
            if (gateway is SimulatedDeviceGateway simulated)
            {
                var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
                var rows = await db.Actuators.AsNoTracking().Select(actuator => new { actuator.RelayIndex, actuator.IsOn }).ToListAsync(stoppingToken);
                simulated.Restore(rows.Select(row => (row.RelayIndex, row.IsOn)));
            }

            await scope.ServiceProvider.GetRequiredService<Services.GrowService>().ReassertAsync(stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Startup relay reassert failed.");
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.LoopIntervalSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<Services.GrowService>().TickAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Grow loop tick failed.");
            }
        }
    }
}

public sealed class HostMetricsLoop(
    IServiceScopeFactory scopes,
    HostMetricsState state,
    IOptions<HostMetricsOptions> options,
    StatusPublisher publisher,
    ILogger<HostMetricsLoop> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.PollIntervalSeconds)));
        while (!stoppingToken.IsCancellationRequested)
        {
            await SampleAsync(stoppingToken);
            try
            {
                await publisher.PublishAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "System status publish failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                break;
            }
        }
    }

    private async Task SampleAsync(CancellationToken cancellationToken)
    {
        var source = options.Value.ParsedSource;
        if (source == HostMetricsSource.Push)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            HostMetricsDocument document = source == HostMetricsSource.Native
                ? scope.ServiceProvider.GetRequiredService<NativeHostMetricsCollector>().Collect()
                : await scope.ServiceProvider.GetRequiredService<FlaskHostMetricsClient>().GetAsync(cancellationToken);
            state.RecordSuccess(document, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            state.RecordFailure();
            logger.LogWarning("Host metrics sample failed ({Source}): {Error}", source, ex.Message);
        }
    }
}

public sealed class DiscoveryListener(DiscoveryInbox inbox, IOptions<HydrotronicsOptions> options, ILogger<DiscoveryListener> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!inbox.Enabled)
        {
            return;
        }

        UdpClient? client = null;
        try
        {
            client = new UdpClient(options.Value.DiscoveryPort);
            while (!stoppingToken.IsCancellationRequested)
            {
                var packet = await client.ReceiveAsync(stoppingToken);
                inbox.Note("udp", Encoding.UTF8.GetString(packet.Buffer));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Discovery listener stopped.");
            inbox.Note("discovery", "Listener stopped: " + ex.Message);
        }
        finally
        {
            client?.Dispose();
        }
    }
}
