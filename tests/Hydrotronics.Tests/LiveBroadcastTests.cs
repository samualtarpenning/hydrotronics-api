using System.Net.Http.Json;
using Hydrotronics.Api.Realtime;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Notifications;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Tests;

public class LiveBroadcastTests
{
    [Fact]
    public async Task TransientSendFailureStillDeliversTheNextReadingsReceived()
    {
        var proxy = new ScriptedProxy();
        proxy.FailNext(new OperationCanceledException("client dropped"));
        var notifier = new SignalRLiveNotifier(new HubContext(proxy), NullLogger<SignalRLiveNotifier>.Instance);
        var reading = new ReadingDto { Metric = "temperature", Value = 23.611, Unit = "C", Quality = "valid", RecordedAt = DateTimeOffset.UnixEpoch };

        await notifier.ReadingsAsync([reading], CancellationToken.None);
        proxy.FailNext(new IOException("lan blip"));
        await notifier.ReadingsAsync([reading], CancellationToken.None);
        await notifier.ReadingsAsync([reading], CancellationToken.None);

        Assert.Equal(["ReadingsReceived"], proxy.Sent.Select(item => item.Name).ToArray());
        var payload = Assert.IsAssignableFrom<IReadOnlyList<ReadingDto>>(proxy.Sent[0].Args[0]);
        Assert.Equal(23.611, Assert.Single(payload).Value);
    }

    [Fact]
    public async Task GuardingNotifierKeepsLaterEventsAfterACanceledBroadcast()
    {
        var inner = new FlakyNotifier { FailuresRemaining = 1, Error = new OperationCanceledException("socket reset") };
        var guard = new GuardingLiveNotifier(inner, NullLogger.Instance);
        var reading = new ReadingDto { Metric = "temperature", Value = 23.722, Unit = "C", Quality = "valid" };

        await guard.ReadingsAsync([reading], CancellationToken.None);
        await guard.TimersAsync([], CancellationToken.None);
        await guard.ReadingsAsync([reading], CancellationToken.None);

        Assert.Equal(2, inner.ReadingAttempts);
        Assert.Single(inner.DeliveredReadings);
        Assert.Single(inner.TimerBatches);
        inner.FailuresRemaining = 1;
        await Assert.ThrowsAsync<OperationCanceledException>(() => guard.ReadingsAsync([reading], new CancellationToken(canceled: true)));
    }
}

[Collection("api")]
public class LiveHubTimeoutTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public LiveHubTimeoutTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public void HubTimeoutsOutlastABriefLanPause()
    {
        _factory.CreateClient();
        var options = _factory.Services.GetRequiredService<IOptions<HubOptions<LiveHub>>>().Value;
        Assert.Equal(TimeSpan.FromSeconds(15), options.KeepAliveInterval);
        Assert.Equal(TimeSpan.FromSeconds(60), options.ClientTimeoutInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), options.HandshakeTimeout);
        Assert.True(options.ClientTimeoutInterval >= options.KeepAliveInterval * 4);
        Assert.True(options.ClientTimeoutInterval >= options.KeepAliveInterval * 2);

        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>();
        Assert.Contains(endpoints.Endpoints, endpoint => endpoint.DisplayName?.Contains("/hubs/live", StringComparison.Ordinal) == true);
    }
}

[Collection("api")]
public class PollBroadcastTests
{
    [Fact]
    public async Task FiveSecondPollsKeepFahrenheitTicksValidAndStillFaultSpikes()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var clock = new ManualTimeProvider(LocalUtc(zone, new DateTime(2026, 6, 15, 13, 0, 0)));
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = Client(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
        var humidity = await db.Sensors.SingleAsync(item => item.Id == DemoIds.Humidity);
        Assert.Equal(80, humidity.PhysicalMax);
        var grow = scope.ServiceProvider.GetRequiredService<GrowService>();

        await Poll(grow, clock, gateway, Climate(74.5, 55.0), TimeSpan.Zero);
        await Poll(grow, clock, gateway, Climate(74.7, 55.1), TimeSpan.FromSeconds(5));
        await Poll(grow, clock, gateway, Climate(74.5, 56.0), TimeSpan.FromSeconds(10));

        var low = GetDataAdapter.FahrenheitToCelsius(74.5);
        var high = GetDataAdapter.FahrenheitToCelsius(74.7);
        var dashboard = await Dashboard(client);
        var temperature = Tile(dashboard, "temperature");
        Assert.Equal(low, temperature.Value!.Value, 3);
        Assert.NotEqual("fault", temperature.Status);
        Assert.Equal("valid", (await Current(client, "temperature")).Quality);
        var rh = Tile(dashboard, "humidity");
        Assert.Equal(56, rh.Value);
        Assert.NotEqual("fault", rh.Status);
        Assert.Equal(3, notifier.DeliveredReadings.Count);
        Assert.Equal(high, notifier.DeliveredReadings[1].Single(item => item.Metric == "temperature").Value!.Value, 3);
        Assert.Equal("valid", notifier.DeliveredReadings[1].Single(item => item.Metric == "temperature").Quality);
        await using (var check = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await check.ServiceProvider.GetRequiredService<HydrotronicsDbContext>().Readings.CountAsync());
        }

        await Poll(grow, clock, gateway, [new WireReading("temperature", 40, "C", null), new WireReading("humidity", 56, "%", null)], TimeSpan.FromSeconds(15));
        var spiked = Tile(await Dashboard(client), "temperature");
        Assert.Null(spiked.Value);
        Assert.Equal("fault", spiked.Status);
        Assert.Equal("sensorFault", (await Current(client, "temperature")).Quality);
        Assert.Equal("sensorFault", notifier.DeliveredReadings[^1].Single(item => item.Metric == "temperature").Quality);

        await Poll(grow, clock, gateway, Climate(74.7, 80), TimeSpan.FromSeconds(20));
        var recovered = Tile(await Dashboard(client), "temperature");
        Assert.Equal(high, recovered.Value!.Value, 3);
        Assert.NotEqual("fault", recovered.Status);
        var atLimit = Tile(await Dashboard(client), "humidity");
        Assert.Equal(80, atLimit.Value);
        Assert.NotEqual("fault", atLimit.Status);

        await Poll(grow, clock, gateway, [new WireReading("temperature", high, "C", null), new WireReading("humidity", 81, "%", null)], TimeSpan.FromSeconds(25));
        var overHumidity = Tile(await Dashboard(client), "humidity");
        Assert.Null(overHumidity.Value);
        Assert.Equal("fault", overHumidity.Status);
        Assert.NotEqual("fault", Tile(await Dashboard(client), "temperature").Status);

        await Poll(grow, clock, gateway, [new WireReading("temperature", 60, "C", null), new WireReading("humidity", 55, "%", null)], TimeSpan.FromSeconds(30));
        var outOfRange = Tile(await Dashboard(client), "temperature");
        Assert.Null(outOfRange.Value);
        Assert.Equal("fault", outOfRange.Status);

        clock.UtcNow = clock.Start + TimeSpan.FromMinutes(2);
        await Poll(grow, clock, gateway, [new WireReading("temperature", 18, "C", null), new WireReading("humidity", 55, "%", null)], TimeSpan.Zero);
        var fast = Tile(await Dashboard(client), "temperature");
        Assert.Null(fast.Value);
        Assert.Equal("fault", fast.Status);
    }

    [Fact]
    public async Task UnchangedReadingsDoNotRebroadcastAcrossMidnightAfterATransientFailure()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var evening = LocalUtc(zone, new DateTime(2026, 12, 18, 23, 59, 0));
        var morning = LocalUtc(zone, new DateTime(2026, 12, 19, 0, 1, 0));
        var clock = new ManualTimeProvider(evening);
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier { FailuresRemaining = 1, Error = new OperationCanceledException("client dropped") };
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = Client(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var grow = scope.ServiceProvider.GetRequiredService<GrowService>();
        var same = Climate(74.6, 58);

        var first = await Record.ExceptionAsync(() => Poll(grow, clock, gateway, same, TimeSpan.Zero));
        Assert.Null(first);
        Assert.Equal(1, notifier.ReadingAttempts);
        Assert.Empty(notifier.DeliveredReadings);
        Assert.NotEmpty(notifier.TimerBatches);

        clock.UtcNow = morning;
        var second = await Record.ExceptionAsync(() => Poll(grow, clock, gateway, same, TimeSpan.Zero));
        Assert.Null(second);
        Assert.Equal(1, notifier.ReadingAttempts);
        Assert.Empty(notifier.DeliveredReadings);

        var current = await Current(client, "temperature");
        Assert.Equal(GetDataAdapter.FahrenheitToCelsius(74.6), current.Value!.Value, 3);
        Assert.Equal("valid", current.Quality);

        var dashboard = await Dashboard(client);
        var days = Tile(dashboard, "temperature").Days;
        Assert.Equal(14, days.Count);
        Assert.Contains(days, day => day.Date == "2026-12-18" && day.Status != "noData");
        Assert.Contains(days, day => day.Date == "2026-12-19" && day.Status != "noData");
        Assert.Equal("2026-12-19", days[^1].Date);
    }

    private static async Task Poll(GrowService grow, ManualTimeProvider clock, ScriptedGateway gateway, IReadOnlyList<WireReading> readings, TimeSpan advance)
    {
        if (advance > TimeSpan.Zero)
        {
            clock.UtcNow = clock.Start + advance;
        }

        gateway.Scripts.Enqueue(readings);
        await grow.TickAsync(CancellationToken.None);
    }

    private static List<WireReading> Climate(double fahrenheit, double humidity) =>
    [
        new("temperature", GetDataAdapter.FahrenheitToCelsius(fahrenheit), "C", null),
        new("humidity", humidity, "%", null)
    ];

    private static DateTimeOffset LocalUtc(TimeZoneInfo zone, DateTime local)
        => new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone), TimeSpan.Zero);

    private static HttpClient Client(PollFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private static async Task<DashboardBody> Dashboard(HttpClient client)
        => await client.GetFromJsonAsync<DashboardBody>("/api/dashboard") ?? throw new InvalidOperationException("Dashboard was empty.");

    private static async Task<ReadingBody> Current(HttpClient client, string metric)
    {
        var readings = await client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        return readings.Single(item => item.Metric == metric);
    }

    private static MetricBody Tile(DashboardBody dashboard, string metric)
        => dashboard.Metrics.Single(item => item.Metric == metric);

    private sealed class DashboardBody
    {
        public List<MetricBody> Metrics { get; set; } = [];
    }

    private sealed class MetricBody
    {
        public string Metric { get; set; } = "";
        public double? Value { get; set; }
        public string Status { get; set; } = "";
        public List<DayBody> Days { get; set; } = [];
    }

    private sealed class DayBody
    {
        public string Date { get; set; } = "";
        public string Status { get; set; } = "";
    }

    private sealed class ReadingBody
    {
        public string Metric { get; set; } = "";
        public double? Value { get; set; }
        public string Quality { get; set; } = "";
    }
}

internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Start { get; } = start;
    public DateTimeOffset UtcNow { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => UtcNow;
}

internal sealed class ScriptedGateway : IDeviceGateway
{
    public Queue<IReadOnlyList<WireReading>> Scripts { get; } = new();
    public Queue<IReadOnlyList<RelayWire>> RelayScripts { get; } = new();
    public int Polls { get; private set; }
    private IReadOnlyList<WireReading> _last = [];
    private IReadOnlyList<RelayWire> _lastRelays = [];

    public Task<DevicePollResult> PollAsync(DeviceEndpoint endpoint, CancellationToken cancellationToken)
    {
        Polls++;
        if (endpoint.Role != DeviceRole.SensorNode)
        {
            if (RelayScripts.Count > 0)
            {
                _lastRelays = RelayScripts.Dequeue();
            }

            return Task.FromResult(new DevicePollResult(true, "fw", null, 1, -40, "10.0.0.2", [], _lastRelays, null));
        }

        if (Scripts.Count > 0)
        {
            _last = Scripts.Dequeue();
        }

        return Task.FromResult(new DevicePollResult(true, "fw", null, 1, -40, "10.0.0.1", _last, [], null));
    }

    public Task<RelayCommandResult> SetRelayAsync(DeviceEndpoint endpoint, int relay, bool on, int? durationSeconds, CancellationToken cancellationToken)
        => Task.FromResult(new RelayCommandResult(true, on, null));
}

internal sealed class FlakyNotifier : ILiveNotifier
{
    public int FailuresRemaining { get; set; }
    public Exception Error { get; set; } = new InvalidOperationException("transient");
    public int ReadingAttempts { get; private set; }
    public List<IReadOnlyList<ReadingDto>> DeliveredReadings { get; } = [];
    public List<int> TimerBatches { get; } = [];
    public List<ActuatorDto> DeliveredActuators { get; } = [];
    public List<AlertDto> DeliveredAlerts { get; } = [];
    public List<CameraStillDto> DeliveredStills { get; } = [];

    public Task ReadingsAsync(IReadOnlyList<ReadingDto> readings, CancellationToken cancellationToken)
    {
        ReadingAttempts++;
        if (FailuresRemaining > 0)
        {
            FailuresRemaining--;
            throw Error;
        }

        DeliveredReadings.Add(readings);
        return Task.CompletedTask;
    }

    public Task TimersAsync(IReadOnlyList<TimerDto> timers, CancellationToken cancellationToken)
    {
        TimerBatches.Add(timers.Count);
        return Task.CompletedTask;
    }

    public Task ActuatorAsync(ActuatorDto actuator, CancellationToken cancellationToken)
    {
        DeliveredActuators.Add(actuator);
        return Task.CompletedTask;
    }

    public Task DeviceAsync(DeviceDto device, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task AlertAsync(AlertDto alert, CancellationToken cancellationToken)
    {
        DeliveredAlerts.Add(alert);
        return Task.CompletedTask;
    }

    public Task SystemStatusAsync(SystemStatusDto status, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task TimeAsync(SystemTimeDto time, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task LatchesAsync(IReadOnlyList<SafetyLatchDto> latches, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task RestartAsync(RestartEventDto restart, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task CameraStillAsync(CameraStillDto still, CancellationToken cancellationToken)
    {
        DeliveredStills.Add(still);
        return Task.CompletedTask;
    }
}

internal class PollFactory : ApiFactory
{
    private readonly ManualTimeProvider _clock;
    private readonly ScriptedGateway _gateway;
    private readonly FlakyNotifier _notifier;

    public PollFactory(ManualTimeProvider clock, ScriptedGateway gateway, FlakyNotifier notifier)
    {
        _clock = clock;
        _gateway = gateway;
        _notifier = notifier;
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(_clock);
            services.RemoveAll<IDeviceGateway>();
            services.AddSingleton<IDeviceGateway>(_gateway);
            services.RemoveAll<ILiveNotifier>();
            services.AddSingleton<ILiveNotifier>(_notifier);
        });
    }
}

internal sealed class ScriptedProxy : IClientProxy
{
    private Exception? _error;
    private (string Method, Exception Error)? _failOn;
    public List<(string Name, object?[] Args)> Sent { get; } = [];

    public void FailNext(Exception error) => _error = error;

    public void FailOn(string method, Exception error) => _failOn = (method, error);

    public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken)
    {
        if (_error is Exception error)
        {
            _error = null;
            throw error;
        }

        if (_failOn is { } fail && fail.Method == method)
        {
            _failOn = null;
            throw fail.Error;
        }

        Sent.Add((method, args));
        return Task.CompletedTask;
    }
}

internal sealed class HubClients(IClientProxy all) : IHubClients
{
    public IClientProxy All { get; } = all;
    public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => All;
    public IClientProxy Client(string connectionId) => All;
    public IClientProxy Clients(IReadOnlyList<string> connectionIds) => All;
    public IClientProxy Group(string groupName) => All;
    public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => All;
    public IClientProxy Groups(IReadOnlyList<string> groupNames) => All;
    public IClientProxy User(string userId) => All;
    public IClientProxy Users(IReadOnlyList<string> userIds) => All;
}

internal sealed class HubContext(IClientProxy all) : IHubContext<LiveHub>
{
    public IHubClients Clients { get; } = new HubClients(all);
    public IGroupManager Groups => throw new NotSupportedException();
}
