using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

[Collection("api")]
public class ReportsCaptureTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task ManualCommandOverrideAndStartupReassertRecordThroughTheChokePoint()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);

        var command = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Fan}/commands", new { on = true, durationSeconds = 30, reason = "kiosk" });
        Assert.Equal(HttpStatusCode.OK, command.StatusCode);
        var commanded = await client.GetFromJsonAsync<PageBody<CommandBody>>("/api/actuators/commands?actuator=fan", Json);
        Assert.Contains(commanded!.Items, item => item.Actuator == "fan" && item.State == "on" && item.Source == "manual" && item.Success == true);

        var cleared = await client.DeleteAsync($"/api/actuators/{DemoIds.Fan}/timer");
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GrowService>().ReassertAsync(CancellationToken.None);
        }

        var after = await client.GetFromJsonAsync<PageBody<CommandBody>>("/api/actuators/commands?pageSize=50", Json);
        Assert.Contains(after!.Items, item => item.Source is "timer" or "rule" or "system" or "manual");
        var caps = await client.GetFromJsonAsync<CapabilitiesBody>("/api/capabilities", Json);
        var commands = caps!.Sources.Single(item => item.Id == "actuatorCommands");
        Assert.True(commands.Count24h >= 1);
        Assert.NotNull(commands.Latest);
    }

    [Fact]
    public async Task DeviceReportedRelayDriftIsRecordedAsSystem()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var on = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Pump}/override", new { on = true, durationSeconds = 60 });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);

        using var device = factory.CreateClient();
        device.DefaultRequestHeaders.Add("X-Device-Key", "sim-relay-key");
        var heartbeat = await device.PostAsJsonAsync($"/api/devices/{DemoIds.RelayDevice}/heartbeat", new
        {
            rssi = -55,
            relays = new[] { new { channel = 1, on = false } }
        });
        heartbeat.EnsureSuccessStatusCode();

        var page = await client.GetFromJsonAsync<PageBody<CommandBody>>("/api/actuators/commands?actuator=pump", Json);
        Assert.Contains(page!.Items, item => item.Source == "system" && item.State == "off" && item.Detail != null && item.Detail.Contains("Device reported", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TimerRuleSkipAndConditionAreRecordedOncePerDecision()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var created = await client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "exhaust",
            name = "Capture exhaust",
            mode = "Window",
            startTime = "00:00:00",
            endTime = "23:59:59",
            desiredOn = true
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rule = await created.Content.ReadFromJsonAsync<RuleBody>(Json);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var grow = scope.ServiceProvider.GetRequiredService<GrowService>();
            await grow.EvaluateControlNowAsync(CancellationToken.None);
            await grow.EvaluateControlNowAsync(CancellationToken.None);
        }

        var first = await client.GetFromJsonAsync<PageBody<RuleHistoryBody>>($"/api/v2/timers/rules/history?ruleId={rule!.Id}", Json);
        var fired = first!.Items.Count(item => item.RuleId == rule.Id && item.Result == "fired");
        Assert.Equal(1, fired);

        var skipped = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Exhaust}/override", new { on = false, durationSeconds = 60 });
        Assert.Equal(HttpStatusCode.OK, skipped.StatusCode);
        var history = await client.GetFromJsonAsync<PageBody<RuleHistoryBody>>($"/api/v2/timers/rules/history?ruleId={rule.Id}", Json);
        Assert.Contains(history!.Items, item => item.Result == "skipped");
    }

    [Fact]
    public async Task StatusPollAndHeartbeatCaptureRssiFromTheDeviceField()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GrowService>().TickAsync(CancellationToken.None);
        }

        var polled = await client.GetFromJsonAsync<PageBody<RssiBody>>($"/api/devices/rssi-history?deviceId={DemoIds.SensorDevice}", Json);
        Assert.NotEmpty(polled!.Items);
        Assert.True(polled.Items[0].RssiDbm < 0);
        var relayPoll = await client.GetFromJsonAsync<PageBody<RssiBody>>($"/api/devices/rssi-history?deviceId={DemoIds.RelayDevice}", Json);
        Assert.NotEmpty(relayPoll!.Items);
        Assert.True(relayPoll.Items[0].RssiDbm < 0);
    }

    [Fact]
    public async Task HeartbeatRssiFieldIsStoredWhenNoPollHasSampledYet()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        using var device = factory.CreateClient();
        device.DefaultRequestHeaders.Add("X-Device-Key", "sim-relay-key");
        (await device.PostAsJsonAsync($"/api/devices/{DemoIds.RelayDevice}/heartbeat", new { rssi = -47 })).EnsureSuccessStatusCode();
        var heartbeat = await client.GetFromJsonAsync<PageBody<RssiBody>>($"/api/devices/rssi-history?deviceId={DemoIds.RelayDevice}", Json);
        Assert.Contains(heartbeat!.Items, item => item.RssiDbm == -47);
    }

    [Fact]
    public async Task Mq135RawRowsBackfillHourlyAggregatesAndHistory()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var hour = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, DateTime.UtcNow.Hour, 0, 0, TimeSpan.Zero).AddHours(-3);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.Readings.Add(new SensorReading
            {
                DeviceId = DemoIds.SensorDevice,
                Metric = SensorMetric.AirQuality,
                Value = 300,
                Unit = "counts",
                RecordedAt = hour.AddMinutes(10),
                Source = ReadingSource.Push,
                Quality = ReadingQuality.Valid
            });
            db.Readings.Add(new SensorReading
            {
                DeviceId = DemoIds.SensorDevice,
                Metric = SensorMetric.AirQuality,
                Value = 340,
                Unit = "counts",
                RecordedAt = hour.AddMinutes(40),
                Source = ReadingSource.Push,
                Quality = ReadingQuality.Valid
            });
            await db.SaveChangesAsync();
            var written = await scope.ServiceProvider.GetRequiredService<ReportsService>().BackfillMq135HourlyAsync(CancellationToken.None);
            Assert.True(written >= 1);
            Assert.True(await db.HourlyAggregates.AnyAsync(row => row.Metric == SensorMetric.AirQuality && row.HourStart == hour));
        }

        var history = await client.GetFromJsonAsync<HistoryBody>($"/api/history?metric=airQuality&bucket=hour&from={Uri.EscapeDataString(hour.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(hour.AddHours(2).ToString("O"))}", Json);
        Assert.Contains(history!.Points, point => point.SampleCount >= 2 && point.Average is >= 300 and <= 340);
    }

    private static HttpClient Authed(ApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private sealed class CapabilitiesBody
    {
        public List<SourceBody> Sources { get; set; } = [];
    }

    private sealed class SourceBody
    {
        public string Id { get; set; } = "";
        public DateTimeOffset? Latest { get; set; }
        public int Count24h { get; set; }
    }

    private sealed class PageBody<T>
    {
        public List<T> Items { get; set; } = [];
    }

    private sealed class CommandBody
    {
        public string Actuator { get; set; } = "";
        public string State { get; set; } = "";
        public string Source { get; set; } = "";
        public bool? Success { get; set; }
        public string? Detail { get; set; }
    }

    private sealed class RuleBody
    {
        public Guid Id { get; set; }
    }

    private sealed class RuleHistoryBody
    {
        public Guid RuleId { get; set; }
        public string Result { get; set; } = "";
    }

    private sealed class RssiBody
    {
        public double RssiDbm { get; set; }
    }

    private sealed class HistoryBody
    {
        public List<HistoryPointBody> Points { get; set; } = [];
    }

    private sealed class HistoryPointBody
    {
        public double? Average { get; set; }
        public int? SampleCount { get; set; }
    }
}
