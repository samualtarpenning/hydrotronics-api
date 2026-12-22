using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Hydrotronics.TimersService.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Hydrotronics.Tests;

public sealed class TimersServiceFactory : WebApplicationFactory<Hydrotronics.TimersService.Program>
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"hydro-timers-svc-{Guid.NewGuid():N}.db");

    public TimersServiceFactory()
    {
        Environment.SetEnvironmentVariable("Auth__ApiKey", "timers-test-key");
        Environment.SetEnvironmentVariable("TimersService__DatabasePath", _database);
        Environment.SetEnvironmentVariable("TimersService__EvaluationIntervalSeconds", "30");
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseSetting("Auth:ApiKey", "timers-test-key");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:ApiKey"] = "timers-test-key",
            ["TimersService:DatabasePath"] = _database,
            ["TimersService:EvaluationIntervalSeconds"] = "30",
            ["Swagger:Enabled"] = "true"
        }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var candidate = _database + suffix;
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }
}

public sealed class ProxyApiFactory : ApiFactory
{
    private readonly string _baseUrl;

    public ProxyApiFactory(string baseUrl)
    {
        _baseUrl = baseUrl;
        Environment.SetEnvironmentVariable("TimersService__BaseUrl", baseUrl);
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TimersService:BaseUrl"] = _baseUrl
        }));
    }
}

public class TimersServiceApiTests : IClassFixture<TimersServiceFactory>
{
    private readonly TimersServiceFactory _factory;
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public TimersServiceApiTests(TimersServiceFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "timers-test-key");
    }

    [Fact]
    public async Task HealthAndSwaggerAreAnonymousAndApiRequiresKey()
    {
        using var bare = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await bare.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bare.GetAsync("/swagger/v2/swagger.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync("/api/v2/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync("/api/v2/timers/rules")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v2/settings")).StatusCode);
    }

    [Fact]
    public async Task SettingsSnapshotAndPartialSectionUpdate()
    {
        var snapshot = await _client.GetFromJsonAsync<SettingsSnapshotDto>("/api/v2/settings", Json);
        Assert.NotNull(snapshot);
        Assert.Equal(["08:00", "18:00"], snapshot!.Camera.CaptureTimes);
        Assert.Equal(14, snapshot.Camera.RetentionDays);
        Assert.Equal(5, snapshot.AirQuality.SmoothingWindowMinutes);
        Assert.Equal(24, snapshot.AirQuality.BaselineHours);
        Assert.Equal(10, snapshot.AirQuality.EnterAbovePct);
        Assert.Equal(7, snapshot.AirQuality.ExitAbovePct);
        Assert.Equal(180, snapshot.AirQuality.HoldSeconds);
        Assert.Equal("America/Chicago", snapshot.Timers.Timezone);
        Assert.Equal(900, snapshot.Timers.DefaultPumpMaxRunSeconds);
        Assert.Equal("hydrotronics", snapshot.Network.LocalSsid);
        Assert.Equal("github-releases", snapshot.Network.UpdateChannel);
        Assert.Equal("Hydrotronics", snapshot.General.SiteName);

        var before = snapshot.General.UpdatedAtUtc;
        var updated = await _client.PutAsJsonAsync("/api/v2/settings/general", new { siteName = "North Tent" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var after = await updated.Content.ReadFromJsonAsync<SettingsSnapshotDto>(Json);
        Assert.Equal("North Tent", after!.General.SiteName);
        Assert.True(after.General.UpdatedAtUtc >= before);
        Assert.Equal("hydrotronics", after.Network.LocalSsid);

        var invalid = await _client.PutAsJsonAsync("/api/v2/settings/airQuality", new { enterAbovePct = 5, exitAbovePct = 7 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var unknown = await _client.PutAsJsonAsync("/api/v2/settings/secret", new { siteName = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task WindowOvernightIntervalPreviewEvaluateAndCrud()
    {
        var lights = await CreateRule(new
        {
            deviceKind = "lights",
            name = "Photoperiod",
            enabled = true,
            priority = 1,
            mode = "Window",
            daysOfWeek = new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" },
            startTime = "06:00:00",
            endTime = "22:00:00",
            desiredOn = true
        });

        var overnight = await CreateRule(new
        {
            deviceKind = "exhaust",
            name = "Night exhaust",
            enabled = true,
            priority = 2,
            mode = "Window",
            daysOfWeek = new[] { "Monday" },
            startTime = "20:00:00",
            endTime = "06:00:00",
            desiredOn = true
        });

        var pump = await CreateRule(new
        {
            deviceKind = "pump",
            name = "Pulse",
            enabled = true,
            priority = 1,
            mode = "Interval",
            onSeconds = 2,
            offSeconds = 3,
            windowStart = "06:00:00",
            windowEnd = "06:00:10",
            followPhotoperiod = false
        });

        var listed = await _client.GetFromJsonAsync<List<TimerRuleDto>>("/api/v2/timers/rules?deviceKind=lights", Json);
        Assert.Contains(listed!, rule => rule.Id == lights.Id && rule.Mode == "Window" && rule.DeviceKind == "lights");

        var fetched = await _client.GetFromJsonAsync<TimerRuleDto>($"/api/v2/timers/rules/{overnight.Id}", Json);
        Assert.Equal("20:00:00", fetched!.StartTime);
        Assert.Equal("06:00:00", fetched.EndTime);

        var disabled = await _client.PatchAsJsonAsync($"/api/v2/timers/rules/{pump.Id}/enabled", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var disabledBody = await disabled.Content.ReadFromJsonAsync<TimerRuleDto>(Json);
        Assert.False(disabledBody!.Enabled);
        var enabled = await _client.PatchAsJsonAsync($"/api/v2/timers/rules/{pump.Id}/enabled", new { enabled = true });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);

        var preview = await _client.GetFromJsonAsync<TimerPreviewDto>("/api/v2/timers/preview?date=2026-12-21&deviceKind=exhaust", Json);
        Assert.NotNull(preview);
        var exhaust = Assert.Single(preview!.Devices);
        Assert.Contains(exhaust.Intervals, interval => interval.RuleId == overnight.Id && interval.StartTime == "20:00:00");

        var tuesdayMorning = await _client.GetFromJsonAsync<TimerEvaluateDto>("/api/v2/timers/evaluate?atUtc=2026-12-22T08:00:00Z", Json);
        var exhaustState = tuesdayMorning!.Devices.Single(device => device.DeviceKind == "exhaust");
        Assert.True(exhaustState.DesiredOn);
        Assert.Equal(overnight.Id, exhaustState.RuleId);

        var pulseOn = await _client.GetFromJsonAsync<TimerEvaluateDto>("/api/v2/timers/evaluate?atUtc=2026-12-22T12:00:00Z", Json);
        var lightsState = pulseOn!.Devices.Single(device => device.DeviceKind == "lights");
        Assert.True(lightsState.DesiredOn);

        var pumpOn = await EvaluatePump("2026-12-22T12:00:00Z");
        Assert.True(pumpOn.DesiredOn);
        var pumpOff = await EvaluatePump("2026-12-22T12:00:02Z");
        Assert.False(pumpOff.DesiredOn);

        var update = await _client.PutAsJsonAsync($"/api/v2/timers/rules/{lights.Id}", new
        {
            deviceKind = "lights",
            name = "Photoperiod edited",
            enabled = true,
            priority = 3,
            mode = "Window",
            startTime = "07:00:00",
            endTime = "21:00:00",
            desiredOn = true
        });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var edited = await update.Content.ReadFromJsonAsync<TimerRuleDto>(Json);
        Assert.Equal("Photoperiod edited", edited!.Name);
        Assert.Equal(3, edited.Priority);

        var overlap = await _client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "lights",
            name = "Overlap",
            mode = "Window",
            startTime = "08:00:00",
            endTime = "09:00:00",
            desiredOn = false
        });
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        var problem = await overlap.Content.ReadAsStringAsync();
        Assert.Contains("overlaps", problem, StringComparison.OrdinalIgnoreCase);

        var bad = await _client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "fan",
            name = "Bad",
            mode = "Interval",
            onSeconds = 0,
            offSeconds = 5
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/v2/timers/rules/{overnight.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v2/timers/rules/{overnight.Id}")).StatusCode);
    }

    [Fact]
    public async Task ApiBridgeOnMainHostServesTheSameV2Routes()
    {
        await using var api = new ApiFactory();
        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        using var bare = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync("/api/v2/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard")).StatusCode);

        var settings = await client.GetFromJsonAsync<SettingsSnapshotDto>("/api/v2/settings", Json);
        Assert.Equal("Hydrotronics", settings!.General.SiteName);

        var created = await client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "fan",
            name = "Day fan",
            mode = "Window",
            startTime = "06:00:00",
            endTime = "22:00:00",
            desiredOn = true
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var preview = await client.GetFromJsonAsync<TimerPreviewDto>("/api/v2/timers/preview?date=2026-12-22&deviceKind=fan", Json);
        Assert.Contains(preview!.Devices.Single().Intervals, interval => interval.RuleName == "Day fan");
    }

    [Fact]
    public async Task ApiForwardsV2RoutesWhenTimersBaseUrlIsSet()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var served = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            Assert.Equal("/api/v2/settings", context.Request.Url!.AbsolutePath);
            Assert.Equal("test-key", context.Request.Headers["X-Api-Key"]);
            var payload = Encoding.UTF8.GetBytes("""{"general":{"siteName":"Proxied Tent","updatedAtUtc":"2026-12-22T00:00:00.000Z"}}""");
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(payload);
            context.Response.Close();
        });

        await using var factory = new ProxyApiFactory($"http://127.0.0.1:{port}");
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        var response = await client.GetAsync("/api/v2/settings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Proxied Tent", body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/dashboard")).StatusCode);
        await served;
        listener.Stop();
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }

    private async Task<TimerRuleDto> CreateRule(object body)
    {
        var response = await _client.PostAsJsonAsync("/api/v2/timers/rules", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<TimerRuleDto>(Json);
        Assert.NotNull(dto);
        return dto!;
    }

    private async Task<TimerDeviceStateDto> EvaluatePump(string atUtc)
    {
        var evaluated = await _client.GetFromJsonAsync<TimerEvaluateDto>($"/api/v2/timers/evaluate?atUtc={Uri.EscapeDataString(atUtc)}", Json);
        return evaluated!.Devices.Single(device => device.DeviceKind == "pump");
    }
}
