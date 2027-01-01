using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Reports;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

public class ReportQueryTests
{
    [Fact]
    public void DefaultWindowIsSevenDaysAndPageSizeIsCapped()
    {
        var now = DateTimeOffset.Parse("2027-01-08T00:00:00Z");
        var window = ReportQuery.Resolve(now, null, null, null, 900);
        Assert.Equal(now.AddDays(-7), window.From);
        Assert.Equal(now, window.To);
        Assert.Equal(1, window.Page);
        Assert.Equal(500, window.PageSize);
    }

    [Fact]
    public void SpanLongerThan366DaysIsRejected()
    {
        var now = DateTimeOffset.Parse("2027-01-08T00:00:00Z");
        var error = Assert.Throws<Hydrotronics.Application.Exceptions.AppValidationException>(
            () => ReportQuery.Resolve(now, now.AddDays(-367), now, 1, 100));
        Assert.Contains("366", error.Message, StringComparison.Ordinal);
    }
}

[Collection("api")]
public class ReportsApiTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task CapabilitiesListsWiredSourcesAndRequiresKey()
    {
        using var factory = new ApiFactory();
        using var bare = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync("/api/capabilities")).StatusCode);

        var client = Authed(factory);
        var body = await client.GetFromJsonAsync<CapabilitiesBody>("/api/capabilities", Json);
        Assert.NotNull(body);
        Assert.Equal(
            ["actuatorCommands", "ruleHistory", "rssiHistory", "stages", "dosing", "harvests", "mq135History", "relayWattage"],
            body!.ReportSources);
        Assert.Contains(body.Sources, item => item.Id == "mq135History");
        Assert.Contains(body.Sources, item => item.Id == "stages");
        Assert.All(body.Sources, item => Assert.True(item.Count24h >= 0));
    }

    [Fact]
    public async Task CommandHistoryPagesFiltersAndRecordsManualOverride()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var created = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Pump}/override", new { on = true, durationSeconds = 60, reason = "report-test" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        var page = await client.GetFromJsonAsync<PageBody<CommandBody>>("/api/actuators/commands?actuator=pump&page=1&pageSize=1", Json);
        Assert.NotNull(page);
        Assert.True(page!.Total >= 1);
        Assert.Equal(1, page.Page);
        Assert.Equal(1, page.PageSize);
        Assert.Single(page.Items);
        Assert.Equal("pump", page.Items[0].Actuator);
        Assert.Equal("on", page.Items[0].State);
        Assert.Equal("manual", page.Items[0].Source);
        Assert.True(page.Items[0].Success);

        var unknown = await client.GetFromJsonAsync<PageBody<CommandBody>>("/api/actuators/commands?actuator=heater", Json);
        Assert.NotNull(unknown);
        Assert.Empty(unknown!.Items);
        Assert.Equal(0, unknown.Total);

        var tooLong = await client.GetAsync("/api/actuators/commands?from=2020-01-01T00:00:00Z&to=2027-01-01T00:00:00Z");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    [Fact]
    public async Task RuleHistoryRecordsFiredAndSkippedOverride()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var created = await client.PostAsJsonAsync("/api/v2/timers/rules", new
        {
            deviceKind = "exhaust",
            name = "Report exhaust",
            mode = "Window",
            startTime = "00:00:00",
            endTime = "23:59:59",
            desiredOn = true
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rule = await created.Content.ReadFromJsonAsync<RuleBody>(Json);
        Assert.NotNull(rule);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GrowService>().EvaluateControlNowAsync(CancellationToken.None);
        }

        var fired = await client.GetFromJsonAsync<PageBody<RuleHistoryBody>>($"/api/v2/timers/rules/history?ruleId={rule!.Id}", Json);
        Assert.NotNull(fired);
        Assert.Contains(fired!.Items, item => item.RuleId == rule.Id && item.Result == "fired" && item.Action == "on");

        var skipped = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Exhaust}/override", new { on = false, durationSeconds = 60 });
        Assert.Equal(HttpStatusCode.OK, skipped.StatusCode);
        var history = await client.GetFromJsonAsync<PageBody<RuleHistoryBody>>($"/api/v2/timers/rules/history?ruleId={rule.Id}", Json);
        Assert.Contains(history!.Items, item => item.RuleId == rule.Id && item.Result == "skipped");
    }

    [Fact]
    public async Task RssiHistorySamplesHeartbeatOncePerMinuteAndRollsHourly()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        using var device = factory.CreateClient();
        device.DefaultRequestHeaders.Add("X-Device-Key", "sim-sensor-key");
        var first = await device.PostAsJsonAsync($"/api/devices/{DemoIds.SensorDevice}/heartbeat", new { rssi = -61 });
        first.EnsureSuccessStatusCode();
        var second = await device.PostAsJsonAsync($"/api/devices/{DemoIds.SensorDevice}/heartbeat", new { rssi = -40 });
        second.EnsureSuccessStatusCode();

        var raw = await client.GetFromJsonAsync<PageBody<RssiBody>>($"/api/devices/rssi-history?deviceId={DemoIds.SensorDevice}&resolution=raw", Json);
        Assert.NotNull(raw);
        Assert.Single(raw!.Items);
        Assert.Equal(-61, raw.Items[0].RssiDbm);
        Assert.Equal("Tent Sensor", raw.Items[0].DeviceName);

        var hourly = await client.GetFromJsonAsync<PageBody<RssiBody>>($"/api/devices/rssi-history?deviceId={DemoIds.SensorDevice}&resolution=hourly", Json);
        Assert.NotNull(hourly);
        Assert.Single(hourly!.Items);
        Assert.Equal(-61, hourly.Items[0].RssiDbm);
        Assert.Equal(-61, hourly.Items[0].MinDbm);
        Assert.Equal(-61, hourly.Items[0].MaxDbm);

        var unknown = await client.GetFromJsonAsync<PageBody<RssiBody>>($"/api/devices/rssi-history?deviceId={Guid.NewGuid()}", Json);
        Assert.Empty(unknown!.Items);
    }

    [Fact]
    public async Task Mq135HourlyHistorySurvivesAggregation()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/devices/{DemoIds.SensorDevice}/readings")
        {
            Content = JsonContent.Create(new { readings = new[] { new { metric = "airQuality", value = 312.0, unit = "counts" } } })
        };
        request.Headers.Add("X-Device-Key", "sim-sensor-key");
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(request)).StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.Readings.Add(new SensorReading
            {
                DeviceId = DemoIds.SensorDevice,
                Metric = SensorMetric.AirQuality,
                Value = 280,
                Unit = "counts",
                RecordedAt = DateTimeOffset.UtcNow.AddHours(-3),
                Source = ReadingSource.Push,
                Quality = ReadingQuality.Valid
            });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<GrowService>().TickAsync(CancellationToken.None);
        }

        var history = await client.GetFromJsonAsync<HistoryBody>("/api/history?metric=airQuality&bucket=hour&range=24h", Json);
        Assert.NotNull(history);
        Assert.Equal("airQuality", history!.Metric);
        Assert.NotEmpty(history.Points);
        Assert.Contains(history.Points, point => point.SampleCount >= 1 && point.Average is not null);
    }

    [Fact]
    public async Task RelayWattageRoundTripsAndRejectsOutOfRange()
    {
        using var factory = new ApiFactory();
        var client = Authed(factory);
        var empty = await client.GetFromJsonAsync<WattageBody>("/api/settings/relay-wattage", Json);
        Assert.NotNull(empty);
        Assert.Null(empty!.Lights);

        var saved = await client.PutAsJsonAsync("/api/settings/relay-wattage", new { lights = 40, pump = 18.5, fan = 6, exhaust = (double?)null });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await saved.Content.ReadFromJsonAsync<WattageBody>(Json);
        Assert.Equal(40, body!.Lights);
        Assert.Equal(18.5, body.Pump);
        Assert.Equal(6, body.Fan);
        Assert.Null(body.Exhaust);

        var bad = await client.PutAsJsonAsync("/api/settings/relay-wattage", new { lights = 5001, pump = 1, fan = 1, exhaust = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task SwaggerIncludesReportRoutes()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/capabilities", out _));
        Assert.True(paths.TryGetProperty("/api/actuators/commands", out _));
        Assert.True(paths.TryGetProperty("/api/v2/timers/rules/history", out _));
        Assert.True(paths.TryGetProperty("/api/devices/rssi-history", out _));
        Assert.True(paths.TryGetProperty("/api/settings/relay-wattage", out _));
        Assert.True(paths.TryGetProperty("/api/stages/history", out _));
        Assert.True(paths.TryGetProperty("/api/dosing/records", out _));
        Assert.True(paths.TryGetProperty("/api/harvests", out _));
    }

    private static HttpClient Authed(ApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private sealed class CapabilitiesBody
    {
        public List<string> ReportSources { get; set; } = [];
        public List<SourceBody> Sources { get; set; } = [];
    }

    private sealed class SourceBody
    {
        public string Id { get; set; } = "";
        public DateTimeOffset? Earliest { get; set; }
        public DateTimeOffset? Latest { get; set; }
        public int Count24h { get; set; }
    }

    private sealed class PageBody<T>
    {
        public List<T> Items { get; set; } = [];
        public int Total { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
    }

    private sealed class CommandBody
    {
        public string Actuator { get; set; } = "";
        public string State { get; set; } = "";
        public string Source { get; set; } = "";
        public bool? Success { get; set; }
    }

    private sealed class RuleBody
    {
        public Guid Id { get; set; }
    }

    private sealed class RuleHistoryBody
    {
        public Guid RuleId { get; set; }
        public string Action { get; set; } = "";
        public string Result { get; set; } = "";
    }

    private sealed class RssiBody
    {
        public string DeviceName { get; set; } = "";
        public double RssiDbm { get; set; }
        public int? MinDbm { get; set; }
        public int? MaxDbm { get; set; }
    }

    private sealed class HistoryBody
    {
        public string Metric { get; set; } = "";
        public List<HistoryPointBody> Points { get; set; } = [];
    }

    private sealed class HistoryPointBody
    {
        public double? Average { get; set; }
        public int? SampleCount { get; set; }
    }

    private sealed class WattageBody
    {
        public double? Lights { get; set; }
        public double? Pump { get; set; }
        public double? Fan { get; set; }
        public double? Exhaust { get; set; }
    }
}
