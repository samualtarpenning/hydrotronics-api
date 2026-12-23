using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hydrotronics.Application.Aggregation;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hydrotronics.Tests;

public class DeviceHostAndCapabilityTests
{
    [Theory]
    [InlineData("10.42.0.156", "http://10.42.0.156")]
    [InlineData(" 192.168.1.189 ", "http://192.168.1.189")]
    [InlineData("10.42.0.156:80", "http://10.42.0.156:80")]
    [InlineData("http://192.168.1.189", "http://192.168.1.189")]
    [InlineData("https://relay.local", "https://relay.local")]
    [InlineData("simulated://relay", "simulated://relay")]
    public void SchemeLessHostsGetHttpPrefix(string input, string expected)
    {
        Assert.Equal(expected, DeviceHost.Normalize(input));
        Assert.Equal(expected, DeviceHost.ForRequest(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://")]
    [InlineData("ftp://10.42.0.156")]
    [InlineData("not a host")]
    public void InvalidHostsAreRejected(string input)
    {
        Assert.False(DeviceHost.TryNormalize(input, out _, out _));
        Assert.Throws<AppValidationException>(() => DeviceHost.Normalize(input));
    }

    [Theory]
    [InlineData("light", ActuatorKind.Light, 0)]
    [InlineData("LIGHTS", ActuatorKind.Light, 0)]
    [InlineData("pump", ActuatorKind.Pump, 1)]
    [InlineData("Pumps", ActuatorKind.Pump, 1)]
    [InlineData("fan", ActuatorKind.Fan, 2)]
    [InlineData("Fans", ActuatorKind.Fan, 2)]
    [InlineData("exhaust", ActuatorKind.Exhaust, 3)]
    public void CapabilityAliasesMapToKindAndFirmwareChannel(string capability, ActuatorKind kind, int relayIndex)
    {
        Assert.True(ActuatorCapabilities.TryParse(capability, out var parsed));
        Assert.Equal(kind, parsed);
        Assert.Equal(relayIndex, ActuatorCapabilities.RelayIndex(parsed));
    }

    [Fact]
    public void CombinePrefixesSchemeLessHost()
    {
        var uri = Esp8266Client.Combine("10.42.0.156", "/api/relay/1");
        Assert.Equal("http://10.42.0.156/api/relay/1", uri.ToString());
    }

    [Fact]
    public async Task SetRelayAcceptsSchemeLessHost()
    {
        var handler = new RecordingHandler();
        handler.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"relays":[{"n":1,"on":true}]}""", Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler, disposeHandler: false);
        var result = await new Esp8266Client(http).SetRelayAsync(
            new DeviceEndpoint(Guid.NewGuid(), DeviceRole.RelayNode, "10.42.0.156", "board-key"),
            1,
            true,
            30,
            CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal("http://10.42.0.156/api/relay/1", handler.LastUri);
        Assert.Equal("board-key", handler.LastKey);
    }

    [Fact]
    public async Task SetRelayReturnsFailureInsteadOfThrowingOnBadHost()
    {
        using var http = new HttpClient(new RecordingHandler(), disposeHandler: false);
        var result = await new Esp8266Client(http).SetRelayAsync(
            new DeviceEndpoint(Guid.NewGuid(), DeviceRole.RelayNode, "http://", "board-key"),
            0,
            true,
            null,
            CancellationToken.None);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private Func<HttpRequestMessage, HttpResponseMessage>? _respond;
        public string? LastUri { get; private set; }
        public string? LastKey { get; private set; }

        public void Respond(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri?.ToString();
            LastKey = request.Headers.TryGetValues("X-Device-Key", out var values) ? values.Single() : null;
            return Task.FromResult(_respond?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}

public class DeviceDataRepairTests
{
    [Fact]
    public async Task StartupRepairNormalizesHostRemapsChannelsAndInsertsLights()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hydro-repair-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<HydrotronicsDbContext>().UseSqlite($"Data Source={path}").Options;
        await using var db = new HydrotronicsDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
        var sensor = new Device
        {
            Id = Guid.NewGuid(),
            Name = "Tent Sensor",
            Role = DeviceRole.SensorNode,
            Host = "http://192.168.1.189",
            NodeId = "climate-01",
            DeviceKey = "sensor-key",
            CapabilitiesJson = """["temperature","humidity"]""",
            CreatedAt = now,
            UpdatedAt = now
        };
        sensor.Sensors.Add(new Sensor
        {
            Id = Guid.NewGuid(),
            Name = "Canopy humidity",
            Metric = SensorMetric.Humidity,
            Unit = "%",
            PhysicalMin = 20,
            PhysicalMax = 80,
            Installed = true,
            Enabled = true
        });

        var relayId = Guid.NewGuid();
        var pumpId = Guid.NewGuid();
        var fanId = Guid.NewGuid();
        var exhaustId = Guid.NewGuid();
        var scheduleId = Guid.NewGuid();
        var relay = new Device
        {
            Id = relayId,
            Name = "Tent Relay 4ch",
            Role = DeviceRole.RelayNode,
            Host = "10.42.0.156",
            NodeId = "actuator-01",
            DeviceKey = "relay-key",
            CapabilitiesJson = """["lights","pump","fan","exhaust"]""",
            CreatedAt = now,
            UpdatedAt = now
        };
        relay.Actuators.Add(new Actuator { Id = pumpId, Kind = ActuatorKind.Pump, Name = "Grow pump", RelayIndex = 0, MaxRunSeconds = 900 });
        relay.Actuators.Add(new Actuator { Id = fanId, Kind = ActuatorKind.Fan, Name = "Tent fan", RelayIndex = 1 });
        relay.Actuators.Add(new Actuator { Id = exhaustId, Kind = ActuatorKind.Exhaust, Name = "Roof exhaust", RelayIndex = 2 });
        db.Devices.Add(sensor);
        db.Devices.Add(relay);
        db.Schedules.Add(new Schedule
        {
            Id = scheduleId,
            Name = "User pump window",
            ActuatorId = pumpId,
            Enabled = true,
            StartLocal = new TimeOnly(6, 0),
            EndLocal = new TimeOnly(6, 15)
        });
        await db.SaveChangesAsync();

        await DeviceDataRepair.RepairAsync(db, NullLogger.Instance, now, CancellationToken.None);
        await DeviceDataRepair.RepairAsync(db, NullLogger.Instance, now, CancellationToken.None);

        var savedSensor = await db.Devices.Include(device => device.Sensors).SingleAsync(device => device.Id == sensor.Id);
        Assert.Equal("http://192.168.1.189", savedSensor.Host);
        Assert.Equal("climate-01", savedSensor.NodeId);
        Assert.Equal(80, savedSensor.Sensors.Single().PhysicalMax);

        var savedRelay = await db.Devices.Include(device => device.Actuators).SingleAsync(device => device.Id == relayId);
        Assert.Equal("http://10.42.0.156", savedRelay.Host);
        Assert.Equal("actuator-01", savedRelay.NodeId);
        Assert.Equal("Grow pump", savedRelay.Actuators.Single(item => item.Id == pumpId).Name);
        Assert.Equal(1, savedRelay.Actuators.Single(item => item.Id == pumpId).RelayIndex);
        Assert.Equal("Tent fan", savedRelay.Actuators.Single(item => item.Id == fanId).Name);
        Assert.Equal(2, savedRelay.Actuators.Single(item => item.Id == fanId).RelayIndex);
        Assert.Equal("Roof exhaust", savedRelay.Actuators.Single(item => item.Id == exhaustId).Name);
        Assert.Equal(3, savedRelay.Actuators.Single(item => item.Id == exhaustId).RelayIndex);

        var light = Assert.Single(savedRelay.Actuators, item => item.Kind == ActuatorKind.Light);
        Assert.Equal(0, light.RelayIndex);
        Assert.False(light.IsOn);
        Assert.Equal("Lights", light.Name);
        Assert.Empty(await db.Overrides.Where(item => item.ActuatorId == light.Id).ToListAsync());
        Assert.Equal(4, savedRelay.Actuators.Count);

        var schedule = await db.Schedules.SingleAsync(item => item.Id == scheduleId);
        Assert.Equal(pumpId, schedule.ActuatorId);
        Assert.Equal("User pump window", schedule.Name);

        File.Delete(path);
    }
}

public class AggregationBoundaryTests
{
    [Fact]
    public void ExistingHourlyRowsStartAtTheHourContainingSince()
    {
        var since = new DateTimeOffset(2026, 12, 21, 12, 34, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero), HourlyAggregator.FloorToHour(since));
        Assert.True(HourlyAggregator.FloorToHour(since) < since);
    }

    [Fact]
    public async Task AggregationUpdatesThePartialHourAtTheWindowStart()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        _ = await client.GetAsync("/health");

        var now = DateTimeOffset.UtcNow;
        var since = now.AddHours(-48);
        var hourStart = HourlyAggregator.FloorToHour(since);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.HourlyAggregates.Add(new HourlyAggregate
            {
                DeviceId = DemoIds.SensorDevice,
                Metric = SensorMetric.Temperature,
                HourStart = hourStart,
                Min = 20,
                Max = 20,
                Average = 20,
                SampleCount = 1
            });
            db.Readings.Add(new SensorReading
            {
                DeviceId = DemoIds.SensorDevice,
                Metric = SensorMetric.Temperature,
                Value = 22,
                Unit = "C",
                RecordedAt = since.AddMinutes(1),
                Source = ReadingSource.Push,
                Quality = ReadingQuality.Valid
            });
            await db.SaveChangesAsync();
            var grow = scope.ServiceProvider.GetRequiredService<GrowService>();
            await grow.TickAsync(CancellationToken.None);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var rows = await db.HourlyAggregates
                .Where(row => row.DeviceId == DemoIds.SensorDevice && row.Metric == SensorMetric.Temperature && row.HourStart == hourStart)
                .ToListAsync();
            var row = Assert.Single(rows);
            Assert.True(row.SampleCount >= 1);
        }
    }
}

public class RelayDeviceApiTests
{
    [Fact]
    public async Task CreateDeviceNormalizesHostAndMapsCapabilityAliasesToFirmwareChannels()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var created = await client.PostAsJsonAsync("/api/devices", new
        {
            name = "Tent Relay 4ch",
            role = "relay",
            host = "10.42.0.156",
            capabilities = new[] { "lights", "pumps", "fans", "exhaust" }
        });
        var body = await created.Content.ReadAsStringAsync();
        Assert.True(created.IsSuccessStatusCode, body);
        var payload = JsonSerializer.Deserialize<CreatedDeviceDtoLite>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("http://10.42.0.156", payload!.Device.Host);

        var actuators = await client.GetFromJsonAsync<List<ActuatorDtoLite>>("/api/actuators");
        var mine = actuators!.Where(item => item.DeviceId == payload.Device.Id).OrderBy(item => item.RelayIndex).ToList();
        Assert.Equal(["light", "pump", "fan", "exhaust"], mine.Select(item => item.Kind));
        Assert.Equal([0, 1, 2, 3], mine.Select(item => item.RelayIndex));

        var invalid = await client.PostAsJsonAsync("/api/devices", new { name = "Bad", role = "relay", host = "http://" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<ProblemLite>();
        Assert.Equal("Invalid request", problem!.Title);

        var updated = await client.PutAsJsonAsync($"/api/devices/{payload.Device.Id}", new { host = "10.42.0.157" });
        updated.EnsureSuccessStatusCode();
        var device = await updated.Content.ReadFromJsonAsync<DeviceDtoLite>();
        Assert.Equal("http://10.42.0.157", device!.Host);
    }

    [Fact]
    public async Task OverrideReturns502WhenRelayCommandFails()
    {
        using var factory = new FailingRelayApiFactory();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");

        var response = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Pump}/override", new { on = true, durationSeconds = 60, reason = "test" });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemLite>();
        Assert.Equal(502, problem!.Status);
        Assert.Contains("Could not command", problem.Detail, StringComparison.Ordinal);
        Assert.Contains("Relay board did not respond.", problem.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("sim-relay-key", problem.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("The request failed.", problem.Detail, StringComparison.Ordinal);
    }

    private sealed class CreatedDeviceDtoLite
    {
        public DeviceDtoLite Device { get; set; } = new();
    }

    private sealed class DeviceDtoLite
    {
        public Guid Id { get; set; }
        public string Host { get; set; } = "";
    }

    private sealed class ActuatorDtoLite
    {
        public Guid DeviceId { get; set; }
        public string Kind { get; set; } = "";
        public int RelayIndex { get; set; }
    }

    private sealed class ProblemLite
    {
        public string? Title { get; set; }
        public string? Detail { get; set; }
        public int? Status { get; set; }
    }
}

public sealed class FailingRelayApiFactory : ApiFactory
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDeviceGateway>();
            services.AddSingleton<IDeviceGateway, FailingRelayGateway>();
        });
    }
}

file sealed class FailingRelayGateway : IDeviceGateway
{
    private readonly SimulatedDeviceGateway _inner = new();

    public Task<DevicePollResult> PollAsync(DeviceEndpoint endpoint, CancellationToken cancellationToken)
        => _inner.PollAsync(endpoint, cancellationToken);

    public Task<RelayCommandResult> SetRelayAsync(DeviceEndpoint endpoint, int relay, bool on, int? durationSeconds, CancellationToken cancellationToken)
        => Task.FromResult(new RelayCommandResult(false, on, "Relay board did not respond."));
}
