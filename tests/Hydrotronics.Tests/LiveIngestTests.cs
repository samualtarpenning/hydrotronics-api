using System.Net.Http.Json;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Hosting;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Tests;

public class LiveIngestTests
{
    [Fact]
    public void PollingLoopStaysEnabledByDefault()
    {
        var options = new HydrotronicsOptions();
        Assert.True(options.LoopEnabled);
        Assert.Equal(5, options.LoopIntervalSeconds);
        Assert.Equal(60, options.ReadingPersistIntervalMinutes);
    }

    [Fact]
    public async Task BackgroundPollingUpdatesLiveReadingsWithoutWritingSqlite()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-06-15T18:00:00Z"));
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new LoopPollFactory(clock, gateway, notifier);
        var client = Client(factory);
        gateway.Scripts.Enqueue(Climate(22.4, 57));

        var current = await WaitForCurrent(client, "temperature");
        Assert.Equal(22.4, current.Value);
        var dashboard = await client.GetFromJsonAsync<DashboardBody>("/api/dashboard");
        Assert.Equal(22.4, dashboard!.Readings.Single(item => item.Metric == "temperature").Value);
        Assert.Equal(57, dashboard.Readings.Single(item => item.Metric == "humidity").Value);

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Contains(factory.Services.GetServices<IHostedService>(), service => service is GrowLoopService);
        Assert.True(scope.ServiceProvider.GetRequiredService<IOptions<HydrotronicsOptions>>().Value.LoopEnabled);
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>().Readings.CountAsync());
        Assert.True(gateway.Polls > 0);
    }

    [Fact]
    public async Task UnchangedPollAndPushDoNotBroadcastAndChangedTemperatureDoes()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-06-15T18:00:00Z"));
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = Client(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var grow = scope.ServiceProvider.GetRequiredService<GrowService>();
        var same = Climate(22.1, 55);

        gateway.Scripts.Enqueue(same);
        await grow.TickAsync(CancellationToken.None);
        Assert.Single(notifier.DeliveredReadings);

        gateway.Scripts.Enqueue(same);
        await grow.TickAsync(CancellationToken.None);
        Assert.Single(notifier.DeliveredReadings);

        await Push(client, same);
        Assert.Single(notifier.DeliveredReadings);

        var changed = Climate(23.6, 55);
        gateway.Scripts.Enqueue(changed);
        await grow.TickAsync(CancellationToken.None);
        Assert.Equal(2, notifier.DeliveredReadings.Count);
        Assert.Equal(23.6, notifier.DeliveredReadings[^1].Single(item => item.Metric == "temperature").Value);

        await Push(client, Climate(24.2, 55));
        Assert.Equal(3, notifier.DeliveredReadings.Count);
        Assert.Equal(24.2, notifier.DeliveredReadings[^1].Single(item => item.Metric == "temperature").Value);

        var current = await client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        Assert.Equal(24.2, current.Single(item => item.Metric == "temperature").Value);
        var dashboard = await client.GetFromJsonAsync<DashboardBody>("/api/dashboard");
        Assert.Equal(24.2, dashboard!.Readings.Single(item => item.Metric == "temperature").Value);
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>().Readings.CountAsync());
    }

    [Fact]
    public async Task CurrentAndDashboardReturnUnsavedLiveReadings()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-06-15T18:00:00Z"));
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = Client(factory);

        await Push(client, Climate(21.75, 61.5));

        var current = await client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        Assert.Equal(21.75, current.Single(item => item.Metric == "temperature").Value);
        Assert.Equal(61.5, current.Single(item => item.Metric == "humidity").Value);
        var dashboard = await client.GetFromJsonAsync<DashboardBody>("/api/dashboard");
        Assert.Equal(21.75, dashboard!.Readings.Single(item => item.Metric == "temperature").Value);
        Assert.Equal(21.75, dashboard.Metrics.Single(item => item.Metric == "temperature").Value);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
        Assert.Equal(0, await db.Readings.CountAsync());
        var humidity = await db.Sensors.SingleAsync(item => item.Id == DemoIds.Humidity);
        Assert.Equal(80, humidity.PhysicalMax);
    }

    [Fact]
    public async Task HourlyPersistWritesSqliteOnceAndKeepsHistoryWorking()
    {
        var start = DateTimeOffset.Parse("2026-06-15T18:00:00Z");
        var clock = new ManualTimeProvider(start);
        var gateway = new ScriptedGateway();
        var notifier = new FlakyNotifier();
        using var factory = new PollFactory(clock, gateway, notifier);
        var client = Client(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var grow = scope.ServiceProvider.GetRequiredService<GrowService>();
        var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();

        gateway.Scripts.Enqueue(Climate(22.0, 54));
        await grow.TickAsync(CancellationToken.None);
        clock.UtcNow = start.AddMinutes(20);
        await Push(client, Climate(22.8, 56));
        gateway.Scripts.Enqueue(Climate(23.1, 58));
        await grow.TickAsync(CancellationToken.None);
        Assert.Equal(0, await db.Readings.CountAsync());

        var live = await client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        Assert.Equal(23.1, live.Single(item => item.Metric == "temperature").Value);

        clock.UtcNow = start.AddHours(1);
        await grow.TickAsync(CancellationToken.None);
        var stored = await db.Readings.AsNoTracking().Where(item => item.Metric == SensorMetric.Temperature).ToListAsync();
        Assert.Single(stored);
        Assert.Equal(23.1, stored[0].Value);

        clock.UtcNow = start.AddHours(1).AddMinutes(10);
        await Push(client, Climate(23.4, 58));
        Assert.Equal(1, await db.Readings.CountAsync(item => item.Metric == SensorMetric.Temperature));
        var afterPush = await client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
        Assert.Equal(23.4, afterPush.Single(item => item.Metric == "temperature").Value);

        var history = await client.GetFromJsonAsync<HistoryBody>("/api/history?metric=temperature&bucket=raw");
        Assert.Equal(23.1, Assert.Single(history!.Points).Value);
    }

    private static async Task<ReadingBody> WaitForCurrent(HttpClient client, string metric)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var readings = await client.GetFromJsonAsync<List<ReadingBody>>("/api/readings/current") ?? [];
            var match = readings.FirstOrDefault(item => item.Metric == metric && item.Value is not null);
            if (match is not null)
            {
                return match;
            }

            await Task.Delay(250);
        }

        throw new InvalidOperationException("Background polling did not publish a live temperature.");
    }

    private static async Task Push(HttpClient client, IReadOnlyList<WireReading> readings)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/devices/{DemoIds.SensorDevice}/readings")
        {
            Content = JsonContent.Create(new
            {
                readings = readings.Select(item => new { metric = item.Metric, value = item.Value, unit = item.Unit, error = item.Error }).ToArray()
            })
        };
        request.Headers.Add("X-Device-Key", "sim-sensor-key");
        var response = await client.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);
    }

    private static List<WireReading> Climate(double temperature, double humidity) =>
    [
        new("temperature", temperature, "C", null),
        new("humidity", humidity, "%", null)
    ];

    private static HttpClient Client(ApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private sealed class DashboardBody
    {
        public List<ReadingBody> Readings { get; set; } = [];
        public List<MetricBody> Metrics { get; set; } = [];
    }

    private sealed class MetricBody
    {
        public string Metric { get; set; } = "";
        public double? Value { get; set; }
    }

    private sealed class ReadingBody
    {
        public string Metric { get; set; } = "";
        public double? Value { get; set; }
    }

    private sealed class HistoryBody
    {
        public List<PointBody> Points { get; set; } = [];
    }

    private sealed class PointBody
    {
        public double? Value { get; set; }
    }
}

internal sealed class LoopPollFactory : PollFactory
{
    public LoopPollFactory(ManualTimeProvider clock, ScriptedGateway gateway, FlakyNotifier notifier)
        : base(clock, gateway, notifier)
    {
        Environment.SetEnvironmentVariable("Hydrotronics__LoopEnabled", "true");
        Environment.SetEnvironmentVariable("Hydrotronics__LoopIntervalSeconds", "1");
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Hydrotronics:LoopEnabled", "true");
        builder.UseSetting("Hydrotronics:LoopIntervalSeconds", "1");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hydrotronics:LoopEnabled"] = "true",
            ["Hydrotronics:LoopIntervalSeconds"] = "1"
        }));
    }
}
