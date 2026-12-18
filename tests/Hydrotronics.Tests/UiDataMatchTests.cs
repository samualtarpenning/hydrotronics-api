using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Dashboard;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Metrics;
using Hydrotronics.Application.Safety;
using Hydrotronics.Application.Stages;
using Hydrotronics.Application.Trends;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

public class HomeAndLatchLogicTests
{
    [Fact]
    public void MetricStatusUsesStrictBoundsAndInstalledFlag()
    {
        var bounds = new HomeMetricBounds(18, 16, 22, 14, 24, 10, 28);
        var low = HomePresentation.Evaluate(true, new HomeMetricReading(13, false, false, null), bounds);
        Assert.Equal("low", low.Status);
        Assert.Equal("low", low.Direction);

        var critical = HomePresentation.Evaluate(true, new HomeMetricReading(9, false, false, null), bounds);
        Assert.Equal("critical", critical.Status);
        Assert.Equal("low", critical.Direction);

        var onBound = HomePresentation.Evaluate(true, new HomeMetricReading(14, false, false, null), bounds);
        Assert.Equal("ok", onBound.Status);
        Assert.Null(onBound.Direction);

        var missing = HomePresentation.Evaluate(false, null, bounds);
        Assert.Equal("notInstalled", missing.Status);
        Assert.Equal("noData", HomePresentation.Evaluate(true, null, bounds).Status);
        Assert.Equal("offline", HomePresentation.Evaluate(true, new HomeMetricReading(null, false, true, null), bounds).Status);
        Assert.Equal(0, HomePresentation.Evaluate(true, new HomeMetricReading(10, false, false, null), bounds).BandPosition);
        Assert.Equal(1, HomePresentation.Evaluate(true, new HomeMetricReading(30, false, false, null), bounds).BandPosition);
    }

    [Fact]
    public void DailyStripIsFourteenLocalDaysAndTreatsTheRuleAsAgreed()
    {
        var today = new DateOnly(2026, 12, 16);
        var days = DailyStrip.Build(today, new HashSet<DateOnly> { today, today.AddDays(-1) }, new HashSet<DateOnly> { today.AddDays(-1) }, new HashSet<DateOnly> { today });
        Assert.Equal(DailyStrip.Rule, "agreed");
        Assert.Equal(14, days.Count);
        Assert.Equal("2026-12-03", days[0].Date);
        Assert.Equal("noData", days[0].Status);
        Assert.Equal("2026-12-15", days[^2].Date);
        Assert.Equal("warning", days[^2].Status);
        Assert.Equal("2026-12-16", days[^1].Date);
        Assert.Equal("critical", days[^1].Status);
    }

    [Theory]
    [InlineData("source", "Source")]
    [InlineData("source-adapted", "Adapted")]
    [InlineData("derived", "Derived")]
    [InlineData("engineering judgment", "EJ")]
    public void BasisBadgesMatchTheProfileFile(string basis, string badge)
        => Assert.Equal(badge, HomePresentation.BasisBadge(basis));

    [Fact]
    public void LatchAckRefusesAnActiveOrUnknownInputAndReplaysTheSameKey()
    {
        var refused = LatchAck.Decide(true, "tripped", true, true, false, "c1", null, "sam\n", null, null);
        Assert.Equal(LatchAckOutcome.InputTripped, refused.Outcome);
        Assert.False(refused.Replayed);

        var clear = LatchAck.Decide(true, "tripped", true, false, false, "c1", null, "sam\n", null, null);
        Assert.Equal(LatchAckOutcome.Cleared, clear.Outcome);

        var unknown = LatchAck.Decide(true, "tripped", false, false, false, "c1", null, "sam\n", null, null);
        Assert.Equal(LatchAckOutcome.InputUnknown, unknown.Outcome);
        var offline = LatchAck.Decide(true, "tripped", true, false, true, "c1", null, "sam\n", null, null);
        Assert.Equal(LatchAckOutcome.InputUnknown, offline.Outcome);

        var replay = LatchAck.Decide(true, "tripped", true, true, false, "c1", "c1", "sam\n", "sam\n", "input_tripped");
        Assert.Equal(LatchAckOutcome.InputTripped, replay.Outcome);
        Assert.True(replay.Replayed);

        var reuse = LatchAck.Decide(true, "tripped", true, false, false, "c1", "c1", "sam\nother", "sam\n", "input_tripped");
        Assert.Equal(LatchAckOutcome.KeyReuse, reuse.Outcome);

        var missing = LatchAck.Decide(true, "tripped", true, false, false, " ", null, "", null, null);
        Assert.Equal(LatchAckOutcome.MissingKey, missing.Outcome);

        var gone = LatchAck.Decide(false, "", true, false, false, "c1", null, "", null, null);
        Assert.Equal(LatchAckOutcome.NotFound, gone.Outcome);

        var already = LatchAck.Decide(true, "cleared", true, false, false, "c2", "c1", "sam\n", "sam\n", "cleared");
        Assert.Equal(LatchAckOutcome.AlreadyCleared, already.Outcome);
        Assert.True(already.Replayed);
    }

    [Fact]
    public void ActuatorRunsKeepAnOnStateThatStartedBeforeTheWindow()
    {
        var start = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(1);
        var runs = ActuatorRuns.Build(
            [
                new ActuatorSample(start.AddMinutes(-20), true),
                new ActuatorSample(start.AddMinutes(15), false)
            ],
            start,
            end);
        var run = Assert.Single(runs);
        Assert.Equal(start, run.From);
        Assert.Equal(start.AddMinutes(15), run.To);
    }

    [Fact]
    public void HistoryWindowDefaultsToRollingAndCanUseTheCalendarDay()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var now = new DateTimeOffset(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);
        var rolling = HistoryWindow.Resolve(now, zone, null, null, "24h", null);
        Assert.Equal("rolling", rolling.Day);
        Assert.Equal(now.AddHours(-24), rolling.From);
        Assert.Equal(now, rolling.To);

        var calendar = HistoryWindow.Resolve(now, zone, null, null, "24h", "calendar");
        Assert.Equal("calendar", calendar.Day);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 6, 0, 0, TimeSpan.Zero), calendar.From);
        Assert.Equal(calendar.From.AddDays(1), calendar.To);

        var week = HistoryWindow.Resolve(now, zone, null, null, "7d", "calendar");
        Assert.Equal("rolling", week.Day);
        Assert.Equal(now.AddDays(-7), week.From);

        var legacy = HistoryWindow.Resolve(now, zone, now.AddHours(-2), now, null, null);
        Assert.Null(legacy.Range);
        Assert.Equal(now.AddHours(-2), legacy.From);

        Assert.Throws<AppValidationException>(() => HistoryWindow.Resolve(now, zone, null, null, "2h", null));
        Assert.Throws<AppValidationException>(() => HistoryWindow.Resolve(now, zone, null, null, "24h", "week"));
    }

    [Fact]
    public void SetpointValidatorRejectsALowBoundAboveTheHighBound()
    {
        var error = Assert.Throws<AppValidationException>(() => SetpointValidator.Validate("air_temp_day_c", 20, 22, 18, null, null, null, null, null, null, null));
        Assert.Contains("range low", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MetricNamesStayCamelCase()
    {
        Assert.Equal("dissolvedOxygen", SensorMetricParser.Canonical(SensorMetric.DissolvedOxygen));
        Assert.Equal("vocIndex", SensorMetricParser.Canonical(SensorMetric.VocIndex));
        Assert.True(SensorMetricParser.TryParse("dissolvedOxygen", out var metric));
        Assert.Equal(SensorMetric.DissolvedOxygen, metric);
        Assert.Equal("climate-02", NodeIds.Next(["climate-01"], DeviceRole.SensorNode));
        Assert.Equal("actuator-01", NodeIds.Next([], DeviceRole.RelayNode));
    }
}

[Collection("api")]
public class UiApiTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;
    private readonly ApiFactory _factory;

    public UiApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task DashboardMatchesTheHomeShapeAndStableNodeIds()
    {
        var body = await _client.GetFromJsonAsync<DashboardShape>("/api/dashboard");
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.OverallStatus));
        Assert.False(string.IsNullOrWhiteSpace(body.OverallStatusText));
        Assert.Equal("Vegetative", body.StageShortName);
        var temperature = Assert.Single(body.Metrics, metric => metric.Metric == "temperature");
        Assert.True(temperature.Installed);
        Assert.Equal("C", temperature.Unit);
        Assert.Equal("C", temperature.DisplayUnit);
        var ph = Assert.Single(body.Metrics, metric => metric.Metric == "ph");
        Assert.True(ph.Installed);
        Assert.Equal("noData", ph.Status);
        Assert.Contains(body.Devices, device => device.NodeId == "climate-01");
        Assert.Contains(body.Devices, device => device.NodeId == "actuator-01");
        var pump = Assert.Single(body.Actuators, actuator => actuator.Kind == "pump");
        Assert.Equal("auto", pump.Mode);
        Assert.False(pump.Held);

        var inventory = await _client.GetFromJsonAsync<List<MetricShape>>("/api/metrics");
        Assert.Contains(inventory!, metric => metric.Metric == "temperature" && metric.Installed && metric.NodeId == "climate-01" && metric.SensorId == "dht11-01");
        Assert.Contains(inventory!, metric => metric.Metric == "ph" && metric.Installed);

        var status = await _client.GetFromJsonAsync<StatusShape>("/api/system/status");
        Assert.Contains(status!.Devices, device => device.NodeId == "climate-01");
    }

    [Fact]
    public async Task StageSaveValidatesAndRestoreDefaultsReturnsTheFile()
    {
        var stage = await _client.GetFromJsonAsync<StageShape>("/api/stages/vegetative");
        var night = Assert.Single(stage!.Setpoints, item => item.Key == "air_temp_night_c");
        Assert.Equal("engineering judgment", night.Basis);
        Assert.Equal("EJ", night.BasisBadge);
        Assert.Contains("value < 10", night.AlarmWhenWarning, StringComparison.Ordinal);
        Assert.Equal(15, night.Target);
        Assert.False(night.IsCustomized);

        var invalid = await _client.PutAsJsonAsync("/api/stages/vegetative/setpoints", new
        {
            setpoints = new[] { new { key = "air_temp_night_c", target = 15.0, rangeLow = 20.0, rangeHigh = 10.0 } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var saved = await _client.PutAsJsonAsync("/api/stages/vegetative/setpoints", new
        {
            setpoints = new[]
            {
                new
                {
                    key = night.Key,
                    target = 16.0,
                    rangeLow = night.RangeLow,
                    rangeHigh = night.RangeHigh,
                    warnLow = night.WarnLow,
                    warnHigh = night.WarnHigh,
                    critLow = night.CritLow,
                    critHigh = night.CritHigh,
                    hysteresis = night.Hysteresis,
                    persistenceSeconds = night.PersistenceSeconds,
                    criticalPersistenceSeconds = night.CriticalPersistenceSeconds
                }
            }
        });
        saved.EnsureSuccessStatusCode();
        var edited = await saved.Content.ReadFromJsonAsync<StageShape>();
        Assert.Equal(16, Assert.Single(edited!.Setpoints, item => item.Key == "air_temp_night_c").Target);
        Assert.True(Assert.Single(edited.Setpoints, item => item.Key == "air_temp_night_c").IsCustomized);

        var restored = await _client.PostAsync("/api/stages/vegetative/restore-defaults", null);
        restored.EnsureSuccessStatusCode();
        var again = await restored.Content.ReadFromJsonAsync<StageShape>();
        var returned = Assert.Single(again!.Setpoints, item => item.Key == "air_temp_night_c");
        Assert.Equal(15, returned.Target);
        Assert.False(returned.IsCustomized);
        Assert.Equal("EJ", returned.BasisBadge);
    }

    [Fact]
    public async Task AlertsSupportNotesFiltersPagingAndAcknowledgeAll()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.Alerts.Add(new AlertEvent
            {
                Severity = AlertSeverity.Critical,
                Category = AlertCategory.Crop,
                Key = "test:hot",
                Message = "Canopy is hot",
                Title = "Canopy hot",
                Detail = "Above the critical band",
                Direction = "high",
                TargetText = "17–27 C · Vegetative",
                Active = true,
                CreatedAt = DateTimeOffset.UtcNow
            });
            db.Alerts.Add(new AlertEvent
            {
                Severity = AlertSeverity.Info,
                Category = AlertCategory.Device,
                Key = "test:info",
                Message = "A note",
                Title = "Info",
                Active = true,
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
            });
            await db.SaveChangesAsync();
        }

        var sorted = await _client.GetAsync("/api/alerts?sort=severity&pageSize=10");
        sorted.EnsureSuccessStatusCode();
        var rows = await sorted.Content.ReadFromJsonAsync<List<AlertShape>>();
        Assert.Equal("critical", rows![0].Severity);
        Assert.Equal("Canopy hot", rows[0].Title);
        Assert.Equal("high", rows[0].Direction);
        Assert.Equal("vegetative", rows[0].Stage);
        Assert.True(rows[0].DurationSeconds >= 0);

        var page = await _client.GetAsync("/api/alerts?page=1&pageSize=1");
        Assert.True(int.Parse(page.Headers.GetValues("X-Total-Count").Single()) >= 2);
        Assert.Equal("1", page.Headers.GetValues("X-Page-Size").Single());
        var one = await page.Content.ReadFromJsonAsync<List<AlertShape>>();
        Assert.Single(one!);

        var crop = await _client.GetFromJsonAsync<List<AlertShape>>("/api/alerts?category=crop");
        Assert.Contains(crop!, alert => alert.Key == "test:hot");
        Assert.DoesNotContain(crop!, alert => alert.Key == "test:info");

        var acked = await _client.PostAsync("/api/alerts/acknowledge-all", null);
        acked.EnsureSuccessStatusCode();
        var count = await acked.Content.ReadFromJsonAsync<AckCount>();
        Assert.True(count!.Acknowledged >= 2);

        var noted = await _client.PutAsJsonAsync($"/api/alerts/{rows[0].Id}/note", new { note = "checked the tent", by = "sam" });
        noted.EnsureSuccessStatusCode();
        var withNote = await noted.Content.ReadFromJsonAsync<AlertShape>();
        Assert.Equal("checked the tent", withNote!.Note);
        Assert.Equal("sam", withNote.AcknowledgedBy);
    }

    [Fact]
    public async Task SafetyLatchSurvivesANewContextAndAckDoesNotStartThePump()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var relay = await db.Devices.SingleAsync(device => device.Id == DemoIds.RelayDevice);
            relay.Status = DeviceStatus.Online;
            var pump = await db.Actuators.SingleAsync(actuator => actuator.Id == DemoIds.Pump);
            pump.IsOn = false;
            db.SafetyLatches.Add(new SafetyLatch
            {
                Id = Guid.NewGuid(),
                DeviceId = DemoIds.RelayDevice,
                NodeId = "actuator-01",
                CutoffId = "leak-cut",
                State = LatchState.Tripped,
                InputActive = true,
                InputKnown = true,
                LatchedUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var missing = await _client.PostAsJsonAsync("/api/safety/latches/actuator-01/leak-cut/ack", new { by = "sam" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var unknown = await _client.PostAsJsonAsync("/api/safety/latches/actuator-01/no-such-cut/ack", new { commandId = "missing" });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var refused = await _client.PostAsJsonAsync("/api/safety/latches/actuator-01/leak-cut/ack", new { commandId = "ack-1", by = "sam", note = "dry" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var refusedBody = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("input_tripped", refusedBody.GetProperty("error").GetString());

        var command = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Pump}/commands", new { on = true, durationSeconds = 30, reason = "should fail" });
        Assert.Equal(HttpStatusCode.Conflict, command.StatusCode);
        var overrideOn = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Pump}/override", new { on = true, durationSeconds = 60, reason = "should fail" });
        Assert.Equal(HttpStatusCode.Conflict, overrideOn.StatusCode);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var relay = await db.Devices.SingleAsync(device => device.Id == DemoIds.RelayDevice);
            relay.Status = DeviceStatus.Offline;
            var latch = await db.SafetyLatches.SingleAsync(item => item.CutoffId == "leak-cut");
            latch.InputActive = false;
            await db.SaveChangesAsync();
        }

        var offline = await _client.PostAsJsonAsync("/api/safety/latches/actuator-01/leak-cut/ack", new { commandId = "ack-2", by = "sam" });
        Assert.Equal(HttpStatusCode.Conflict, offline.StatusCode);
        Assert.Equal("input_state_unknown", (await offline.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var relay = await db.Devices.SingleAsync(device => device.Id == DemoIds.RelayDevice);
            relay.Status = DeviceStatus.Online;
            var latch = await db.SafetyLatches.SingleAsync(item => item.CutoffId == "leak-cut");
            latch.InputActive = false;
            latch.InputKnown = true;
            await db.SaveChangesAsync();
        }

        var cleared = await _client.PostAsJsonAsync("/api/safety/latches/actuator-01/leak-cut/ack", new { commandId = "ack-3", by = "sam", note = "pad dry" });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var clearedBody = await cleared.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cleared", clearedBody.GetProperty("state").GetString());
        Assert.False(clearedBody.GetProperty("replayed").GetBoolean());

        var replay = await _client.PostAsJsonAsync("/api/safety/latches/actuator-01/leak-cut/ack", new { commandId = "ack-3", by = "sam", note = "pad dry" });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True((await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("replayed").GetBoolean());

        var reuse = await _client.PostAsJsonAsync("/api/safety/latches/actuator-01/leak-cut/ack", new { commandId = "ack-3", by = "sam", note = "different" });
        Assert.Equal(HttpStatusCode.Conflict, reuse.StatusCode);
        Assert.Equal("key_reuse", (await reuse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var latch = await db.SafetyLatches.AsNoTracking().SingleAsync(item => item.CutoffId == "leak-cut");
            Assert.Equal(LatchState.Cleared, latch.State);
            Assert.NotNull(latch.ClearedUtc);
            var pump = await db.Actuators.AsNoTracking().SingleAsync(actuator => actuator.Id == DemoIds.Pump);
            Assert.False(pump.IsOn);
            Assert.DoesNotContain(await db.Commands.AsNoTracking().Where(item => item.ActuatorId == DemoIds.Pump).ToListAsync(), item => item.RequestedOn);
        }

        var home = await _client.GetFromJsonAsync<DashboardShape>("/api/dashboard");
        Assert.NotEqual("held", home!.Startup.State);
        Assert.Contains(home.Latches, latch => latch.CutoffId == "leak-cut" && latch.State == "cleared");
    }

    [Fact]
    public async Task TrendsExposeRunsBandsSummaryAndCsv()
    {
        var start = DateTimeOffset.UtcNow.AddHours(-2);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.ActuatorEvents.Add(new ActuatorEvent { ActuatorId = DemoIds.Pump, IsOn = true, Source = CommandSource.Schedule, At = start.AddMinutes(-10) });
            db.ActuatorEvents.Add(new ActuatorEvent { ActuatorId = DemoIds.Pump, IsOn = false, Source = CommandSource.Schedule, At = start.AddMinutes(20) });
            await db.SaveChangesAsync();
        }

        var from = Uri.EscapeDataString(start.ToString("O"));
        var to = Uri.EscapeDataString(start.AddHours(1).ToString("O"));
        var runs = await _client.GetFromJsonAsync<List<RunShape>>($"/api/actuators/{DemoIds.Pump}/history?from={from}&to={to}");
        var run = Assert.Single(runs!);
        Assert.Equal("pump", run.ActuatorKind);

        var rolling = await _client.GetFromJsonAsync<HistoryShape>("/api/history?metric=dissolvedOxygen&range=24h");
        Assert.Equal("dissolvedOxygen", rolling!.Metric);
        Assert.Equal("24h", rolling.Range);
        Assert.Equal("rolling", rolling.Day);
        Assert.NotNull(rolling.Summary);
        Assert.False(rolling.SensorInstalled);

        var calendar = await _client.GetFromJsonAsync<HistoryShape>("/api/history?metric=temperature&range=24h&day=calendar");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var midnight = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        Assert.Equal("calendar", calendar!.Day);
        Assert.Equal(midnight, calendar.From);
        Assert.Equal(midnight.AddDays(1), calendar.To);
        Assert.Contains(calendar.Bands, band => band.Phase is "day" or "night");

        var legacy = await _client.GetFromJsonAsync<HistoryShape>($"/api/history?metric=temperature&from={from}&to={to}&bucket=hour");
        Assert.Null(legacy!.Range);
        Assert.Null(legacy.Day);

        var csv = await _client.GetAsync("/api/history/export.csv?metric=temperature&range=24h");
        csv.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.StartsWith("time,value,min,max,average,sampleCount", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CalibrationDueRaisesAMaintenanceAlert()
    {
        var created = await _client.PostAsJsonAsync("/api/sensors/climate-01/dht11-01/calibrations", new
        {
            kind = "offset",
            performedBy = "sam",
            result = "applied",
            nextDueUtc = "2020-01-01T00:00:00Z",
            notes = "bench check"
        });
        created.EnsureSuccessStatusCode();
        var record = await created.Content.ReadFromJsonAsync<CalibrationShape>();
        Assert.Equal("temperature", record!.Metric);
        Assert.Equal("climate-01", record.NodeId);
        Assert.Equal("dht11-01", record.SensorId);
        Assert.Equal("overdue", record.DueState);

        var due = await _client.GetFromJsonAsync<List<CalibrationShape>>("/api/calibrations/due");
        Assert.Contains(due!, item => item.Id == record.Id && item.DueState == "overdue");

        var alerts = await _client.GetFromJsonAsync<List<AlertShape>>("/api/alerts?category=maintenance&severity=maintenance");
        Assert.Contains(alerts!, alert => alert.Title == "Calibration overdue" && alert.Category == "maintenance");
    }

    [Fact]
    public async Task OverrideStillRequiresAnEndWithinTwentyFourHours()
    {
        var zero = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Light}/override", new { on = true, durationSeconds = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        var over = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Light}/override", new { on = true, durationSeconds = 86401 });
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
    }

    [Fact]
    public async Task OpenApiListsTheNewRoutes()
    {
        using var bare = _factory.CreateClient();
        var swagger = await bare.GetStringAsync("/swagger/v1/swagger.json");
        Assert.Contains("/api/safety/latches/{nodeId}/{cutoffId}/ack", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/history/export.csv", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/alerts/acknowledge-all", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/calibrations/due", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/stages/{key}/restore-defaults", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/ui/snapshot", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/ui/restart-event", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/system/restarts", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/nodes/{nodeId}/desired-state", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/dosing", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/profile", swagger, StringComparison.Ordinal);
        Assert.Contains("/api/calibration-wizard", swagger, StringComparison.Ordinal);
    }

    private sealed class DashboardShape
    {
        public string OverallStatus { get; set; } = "";
        public string OverallStatusText { get; set; } = "";
        public string StageShortName { get; set; } = "";
        public StartupShape Startup { get; set; } = new();
        public List<MetricShape> Metrics { get; set; } = [];
        public List<DeviceShape> Devices { get; set; } = [];
        public List<ActuatorShape> Actuators { get; set; } = [];
        public List<LatchShape> Latches { get; set; } = [];
    }

    private sealed class StartupShape
    {
        public string State { get; set; } = "";
    }

    private sealed class MetricShape
    {
        public string Metric { get; set; } = "";
        public bool Installed { get; set; }
        public string Status { get; set; } = "";
        public string Unit { get; set; } = "";
        public string DisplayUnit { get; set; } = "";
        public string? NodeId { get; set; }
        public string? SensorId { get; set; }
    }

    private sealed class DeviceShape
    {
        public string? NodeId { get; set; }
    }

    private sealed class ActuatorShape
    {
        public string Kind { get; set; } = "";
        public string Mode { get; set; } = "";
        public bool Held { get; set; }
    }

    private sealed class LatchShape
    {
        public string CutoffId { get; set; } = "";
        public string State { get; set; } = "";
    }

    private sealed class StatusShape
    {
        public List<DeviceShape> Devices { get; set; } = [];
    }

    private sealed class StageShape
    {
        public List<SetpointShape> Setpoints { get; set; } = [];
    }

    private sealed class SetpointShape
    {
        public string Key { get; set; } = "";
        public double? Target { get; set; }
        public double? RangeLow { get; set; }
        public double? RangeHigh { get; set; }
        public double? WarnLow { get; set; }
        public double? WarnHigh { get; set; }
        public double? CritLow { get; set; }
        public double? CritHigh { get; set; }
        public double? Hysteresis { get; set; }
        public int? PersistenceSeconds { get; set; }
        public int? CriticalPersistenceSeconds { get; set; }
        public string Basis { get; set; } = "";
        public string BasisBadge { get; set; } = "";
        public string? AlarmWhenWarning { get; set; }
        public bool IsCustomized { get; set; }
    }

    private sealed class AlertShape
    {
        public long Id { get; set; }
        public string Severity { get; set; } = "";
        public string Category { get; set; } = "";
        public string Key { get; set; } = "";
        public string? Title { get; set; }
        public string? Direction { get; set; }
        public string? Note { get; set; }
        public string? AcknowledgedBy { get; set; }
        public string? Stage { get; set; }
        public double? DurationSeconds { get; set; }
    }

    private sealed class AckCount
    {
        public int Acknowledged { get; set; }
    }

    private sealed class RunShape
    {
        public string ActuatorKind { get; set; } = "";
    }

    private sealed class HistoryShape
    {
        public string Metric { get; set; } = "";
        public bool SensorInstalled { get; set; }
        public DateTimeOffset From { get; set; }
        public DateTimeOffset To { get; set; }
        public string? Range { get; set; }
        public string? Day { get; set; }
        public SummaryShape? Summary { get; set; }
        public List<BandShape> Bands { get; set; } = [];
    }

    private sealed class SummaryShape
    {
        public double? Min { get; set; }
    }

    private sealed class BandShape
    {
        public string Phase { get; set; } = "";
    }

    private sealed class CalibrationShape
    {
        public Guid Id { get; set; }
        public string? SensorId { get; set; }
        public string? NodeId { get; set; }
        public string Metric { get; set; } = "";
        public string DueState { get; set; } = "";
    }
}
