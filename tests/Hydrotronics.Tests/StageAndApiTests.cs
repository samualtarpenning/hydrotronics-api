using System.Net;
using System.Net.Http.Json;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

public class StageImportTests
{
    [Fact]
    public async Task EmbeddedProfileImportsNumbersInsteadOfCopyingThem()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hydro-import-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<HydrotronicsDbContext>().UseSqlite($"Data Source={path}").Options;
        await using var db = new HydrotronicsDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await using var stream = StageProfileImporter.OpenEmbedded();
        await StageProfileImporter.ImportAsync(db, stream, CancellationToken.None);

        var fruiting = await db.Setpoints.Include(item => item.GrowStage)
            .SingleAsync(item => item.GrowStage!.Key == "fruiting" && item.ParameterKey == "air_temp_day_c");
        Assert.Equal(21, fruiting.Target);
        Assert.Equal(0.5, fruiting.Hysteresis);
        Assert.Equal(300, fruiting.PersistenceSeconds);

        var propagation = await db.Setpoints.Include(item => item.GrowStage)
            .SingleAsync(item => item.GrowStage!.Key == "propagation" && item.ParameterKey == "rh_day_pct");
        Assert.Null(propagation.CritHigh);

        var night = await db.Setpoints.Include(item => item.GrowStage)
            .SingleAsync(item => item.GrowStage!.Key == "vegetative" && item.ParameterKey == "air_temp_night_c");
        Assert.Equal("engineering judgment", night.Basis);
        Assert.Contains("value < 10", night.AlarmWhenWarning, StringComparison.Ordinal);

        var co2 = await db.Setpoints.Include(item => item.GrowStage)
            .SingleAsync(item => item.GrowStage!.Key == "propagation" && item.ParameterKey == "co2_ppm");
        Assert.Equal("none (no low-side CO2 bounds in propagation)", co2.LowSideAlarmActiveWhen);

        var control = await db.Documents.SingleAsync(item => item.Key == "control_defaults");
        Assert.Contains("sunrise_ramp_min", control.Json, StringComparison.Ordinal);
        File.Delete(path);
    }
}

[CollectionDefinition("api")]
public class ApiCollection;

public class ApiFactory : WebApplicationFactory<Program>
{
    protected virtual string TimeTrust => "trusted";
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"hydro-api-{Guid.NewGuid():N}.db");
    private readonly string _timersDatabase = Path.Combine(Path.GetTempPath(), $"hydro-timers-{Guid.NewGuid():N}.db");
    private readonly string _stills = Path.Combine(Path.GetTempPath(), $"hydro-stills-{Guid.NewGuid():N}");
    private readonly string _updates = Path.Combine(Path.GetTempPath(), $"hydro-updates-{Guid.NewGuid():N}");

    public ApiFactory()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Hydrotronics", $"Data Source={_database}");
        Environment.SetEnvironmentVariable("Hydrotronics__LoopEnabled", "false");
        Environment.SetEnvironmentVariable("Hydrotronics__Mode", "Simulated");
        Environment.SetEnvironmentVariable("Hydrotronics__SeedDemo", "true");
        Environment.SetEnvironmentVariable("HostMetrics__Source", "Push");
        Environment.SetEnvironmentVariable("Auth__ApiKey", "test-key");
        Environment.SetEnvironmentVariable("Hydrotronics__TimeHelperPath", TestClock.AbsentHelperPath);
        Environment.SetEnvironmentVariable("Camera__Enabled", "false");
        Environment.SetEnvironmentVariable("Camera__StillsDirectory", _stills);
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Hydrotronics", $"Data Source={_database}");
        builder.UseSetting("TimersService:BaseUrl", "");
        builder.UseSetting("TimersService:DatabasePath", _timersDatabase);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Hydrotronics"] = $"Data Source={_database}",
            ["Hydrotronics:LoopEnabled"] = "false",
            ["Hydrotronics:Mode"] = "Simulated",
            ["Hydrotronics:SeedDemo"] = "true",
            ["HostMetrics:Source"] = "Push",
            ["Auth:ApiKey"] = "test-key",
            ["Hydrotronics:TimeTrust"] = TimeTrust,
            ["Hydrotronics:TimeHelperPath"] = TestClock.AbsentHelperPath,
            ["TimersService:BaseUrl"] = "",
            ["TimersService:DatabasePath"] = _timersDatabase,
            ["Camera:Enabled"] = "false",
            ["Camera:StillsDirectory"] = _stills,
            ["Updates:RootPath"] = _updates,
            ["Updates:HelperMode"] = "simulate",
            ["Updates:ProbeLan"] = "false",
            ["Updates:AllowGitHub"] = "false"
        }));
    }

    protected override void Dispose(bool disposing)
    {
        // Stop hosted services first so update jobs and checks finish writing.
        base.Dispose(disposing);
        foreach (var database in new[] { _database, _timersDatabase })
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                TryDeleteFile(database + suffix);
            }
        }

        TryDeleteDirectory(_stills);
        TryDeleteDirectory(_updates);
    }

    private static void TryDeleteFile(string path)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}

[Collection("api")]
public class ApiSmokeTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;
    private readonly ApiFactory _factory;

    public ApiSmokeTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task HealthAndSwaggerAreAnonymous()
    {
        using var bare = _factory.CreateClient();
        var health = await bare.GetAsync("/health");
        var swagger = await bare.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
    }

    [Fact]
    public async Task DashboardRequiresKeyAndShowsBothNodes()
    {
        using var bare = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync("/api/dashboard")).StatusCode);
        var body = await _client.GetFromJsonAsync<DashboardPayload>("/api/dashboard");
        Assert.NotNull(body);
        Assert.Contains(body!.Devices, device => device.Role == "sensor");
        Assert.Contains(body.Devices, device => device.Role == "relay");
        Assert.Equal("vegetative", body.ActiveStage);
    }

    [Fact]
    public async Task MissingMetricsReturnEmptyHistory()
    {
        var empty = await _client.GetFromJsonAsync<HistoryPayload>("/api/history?metric=ph");
        Assert.NotNull(empty);
        Assert.Empty(empty!.Points);
        Assert.True(empty.SensorInstalled);
        var bad = await _client.GetAsync("/api/history?metric=not-a-metric");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task DeviceKeyAcceptsReadingsAndRejectsTheWrongKey()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/devices/11111111-1111-4111-8111-111111111111/readings")
        {
            Content = JsonContent.Create(new { readings = new[] { new { metric = "temperature", value = 22.0, unit = "C" } } })
        };
        request.Headers.Add("X-Device-Key", "sim-sensor-key");
        var ok = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        using var denied = new HttpRequestMessage(HttpMethod.Post, "/api/devices/11111111-1111-4111-8111-111111111111/readings")
        {
            Content = JsonContent.Create(new { readings = Array.Empty<object>() })
        };
        denied.Headers.Add("X-Device-Key", "nope");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(denied)).StatusCode);

        var current = await _client.GetFromJsonAsync<List<CurrentPayload>>("/api/readings/current");
        Assert.NotNull(current);
        Assert.Contains(current!, reading => reading.Metric == "temperature" && reading.Value == 22);
        var dashboard = await _client.GetFromJsonAsync<DashboardReadingsPayload>("/api/dashboard");
        Assert.Contains(dashboard!.Readings, reading => reading.Metric == "temperature" && reading.Value == 22);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Hydrotronics.Infrastructure.Persistence.HydrotronicsDbContext>();
            Assert.Equal(0, await db.Readings.CountAsync(item => item.Metric == Hydrotronics.Domain.SensorMetric.Temperature && item.Value == 22));
        }
    }

    [Fact]
    public async Task OneShotTimerCanBeListedAndCancelled()
    {
        var created = await _client.PostAsJsonAsync("/api/actuators/55555555-5555-4555-8555-555555555555/commands", new { on = true, durationSeconds = 120, reason = "smoke" });
        created.EnsureSuccessStatusCode();
        var timers = await _client.GetFromJsonAsync<List<TimerPayload>>("/api/timers");
        Assert.Contains(timers!, timer => timer.Kind == "oneShot" && timer.RemainingSeconds > 0);
        var cancel = await _client.DeleteAsync("/api/actuators/55555555-5555-4555-8555-555555555555/timer");
        Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
    }

    [Fact]
    public async Task PushHostMetricsShowUpOnTheStatusScreen()
    {
        var pushed = await _client.PostAsJsonAsync("/api/system/host-metrics", new
        {
            collectedUtc = "2026-12-16T04:12:00Z",
            cpuTempC = 58.4,
            underVoltageSinceBoot = true,
            filesystemReadOnly = false,
            diskFreeGb = 21.7,
            details = new
            {
                model = "Raspberry Pi 4 Model B Rev 1.5",
                fanRpm = (int?)null,
                supplyVolts = (double?)null,
                throttledFlags = "0x50000",
                services = new Dictionary<string, string> { ["hydrotronics"] = "active", ["host-metrics"] = "active" }
            }
        });
        Assert.Equal(HttpStatusCode.NoContent, pushed.StatusCode);
        var status = await _client.GetFromJsonAsync<StatusPayload>("/api/system/status");
        Assert.NotNull(status);
        Assert.Equal(58.4, status!.CpuTempC);
        Assert.Equal("Raspberry Pi 4 Model B Rev 1.5", status.PiModel);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 4, 12, 0, TimeSpan.Zero), status.HostMetricsCollectedUtc);
        Assert.True(status.DatabaseSizeMb > 0);
        Assert.Null(status.FanRpm);
        Assert.Null(status.SupplyVolts);
        Assert.False(status.HostMetricsStale);
        Assert.Equal("warning", status.OverallHealth);
        Assert.Contains(status.Services, service => service.Name == "hydrotronics" && service.Status == "running");
        Assert.Contains(status.Services, service => service.Name == "host-metrics" && service.Status == "running");
        Assert.Contains(status.Services, service => service.Name == "polling");
    }

    private sealed class DashboardPayload
    {
        public string ActiveStage { get; set; } = "";
        public List<DevicePayload> Devices { get; set; } = [];
    }

    private sealed class DevicePayload
    {
        public string Role { get; set; } = "";
    }

    private sealed class HistoryPayload
    {
        public bool SensorInstalled { get; set; }
        public List<PointPayload> Points { get; set; } = [];
    }

    private sealed class PointPayload
    {
        public double? Value { get; set; }
    }

    private sealed class CurrentPayload
    {
        public string Metric { get; set; } = "";
        public double? Value { get; set; }
    }

    private sealed class DashboardReadingsPayload
    {
        public List<CurrentPayload> Readings { get; set; } = [];
    }

    private sealed class TimerPayload
    {
        public string Kind { get; set; } = "";
        public int? RemainingSeconds { get; set; }
    }

    private sealed class StatusPayload
    {
        public string OverallHealth { get; set; } = "";
        public double? CpuTempC { get; set; }
        public string? PiModel { get; set; }
        public DateTimeOffset? HostMetricsCollectedUtc { get; set; }
        public double? DatabaseSizeMb { get; set; }
        public int? FanRpm { get; set; }
        public double? SupplyVolts { get; set; }
        public bool HostMetricsStale { get; set; }
        public List<ServicePayload> Services { get; set; } = [];
    }

    private sealed class ServicePayload
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
    }
}
