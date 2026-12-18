using System.Net;
using System.Net.Http.Json;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

[Collection("api")]
public class HandoffApiTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;
    private readonly ApiFactory _factory;

    public HandoffApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task HomeUsesTheFruitingProfileAndLeavesUninstalledMetricsOff()
    {
        var home = await _client.GetFromJsonAsync<HomeShape>("/api/dashboard");
        Assert.Equal("fruiting", home!.TargetStage);
        Assert.Equal("agreed", home.DailyStatusRule);
        Assert.Equal("vegetative", home.ActiveStage);
        var temperature = Assert.Single(home.Metrics, metric => metric.Metric == "temperature");
        Assert.Equal("C", temperature.Unit);
        Assert.Equal("air_temp_day_c", temperature.LightsOnParameterKey);
        Assert.Equal(21, temperature.LightsOnTarget);
        Assert.Equal(20, temperature.LightsOnRangeLow);
        Assert.Equal(24, temperature.LightsOnRangeHigh);
        Assert.Equal(home.DayPhase == "day" ? "air_temp_day_c" : "air_temp_night_c", temperature.ParameterKey);
        Assert.Equal(home.DayPhase == "day" ? 21 : 11, temperature.Target);
        Assert.Equal(14, temperature.Days.Count);

        var ph = Assert.Single(home.Metrics, metric => metric.Metric == "ph");
        Assert.True(ph.Installed);
        Assert.Equal("noData", ph.Status);
        Assert.Null(ph.Value);
        Assert.Equal("pH", ph.Unit);
        Assert.All(ph.Days, day => Assert.Equal("noData", day.Status));

        foreach (var metric in new[] { "ec", "co2", "solutionTemperature", "reservoirLevel", "dissolvedOxygen" })
        {
            var tile = Assert.Single(home.Metrics, item => item.Metric == metric);
            Assert.False(tile.Installed);
            Assert.Equal("notInstalled", tile.Status);
        }

        var vpd = Assert.Single(home.Metrics, metric => metric.Metric == "vpd");
        Assert.True(vpd.Installed);

        var inventory = await _client.GetFromJsonAsync<List<InventoryShape>>("/api/metrics");
        var phRow = Assert.Single(inventory!, item => item.Metric == "ph");
        Assert.True(phRow.Installed);
        Assert.Equal("noData", phRow.State);
        Assert.Equal("ezo-ph-01", phRow.SensorId);
        Assert.Equal("climate-01", phRow.NodeId);
        Assert.Contains(inventory!, item => item.Metric == "dli" && !item.Installed && item.State == "notInstalled");
        Assert.Contains(inventory!, item => item.Metric == "ec" && !item.Installed);

        var profile = await _client.GetFromJsonAsync<ProfileShape>("/api/profile");
        Assert.Equal("fruiting", profile!.Key);
        Assert.Equal(21, Assert.Single(profile.Setpoints, item => item.Key == "air_temp_day_c").Target);
        Assert.Equal(11, Assert.Single(profile.Setpoints, item => item.Key == "air_temp_night_c").Target);
        Assert.Equal("source", Assert.Single(profile.Setpoints, item => item.Key == "air_temp_day_c").Basis);
        var night = Assert.Single(profile.Setpoints, item => item.Key == "air_temp_night_c");
        Assert.Equal("night", night.Applies);
        var stored = await _client.GetFromJsonAsync<ProfileShape>("/api/stages/vegetative");
        Assert.Equal("vegetative", stored!.Key);
        Assert.Equal(15, Assert.Single(stored.Setpoints, item => item.Key == "air_temp_night_c").Target);
    }

    [Fact]
    public async Task DailyStripFollowsAlarmsAndLocalDays()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        DateTimeOffset Noon(DateOnly day)
        {
            var local = DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(12, 0)), DateTimeKind.Unspecified);
            var utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
            if (utc <= DateTimeOffset.UtcNow || day != today)
            {
                return utc;
            }

            var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime;
            var earlier = localNow.AddMinutes(-1);
            if (DateOnly.FromDateTime(earlier) != day)
            {
                earlier = localNow;
            }

            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(earlier, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.Readings.Add(new SensorReading
            {
                DeviceId = DemoIds.SensorDevice,
                SensorId = DemoIds.Temperature,
                Metric = SensorMetric.Temperature,
                Value = 21,
                Unit = "C",
                RecordedAt = Noon(today),
                Source = ReadingSource.Push,
                Quality = ReadingQuality.Valid
            });
            db.Readings.Add(new SensorReading
            {
                DeviceId = DemoIds.SensorDevice,
                SensorId = DemoIds.Temperature,
                Metric = SensorMetric.Temperature,
                Value = 12,
                Unit = "C",
                RecordedAt = Noon(today.AddDays(-1)),
                Source = ReadingSource.Push,
                Quality = ReadingQuality.Valid
            });
            db.Alerts.Add(new AlertEvent
            {
                Severity = AlertSeverity.Critical,
                Category = AlertCategory.Crop,
                Key = "crop:air_temp_day_c:test",
                ParameterKey = "air_temp_day_c",
                Message = "hot",
                Active = true,
                CreatedAt = Noon(today)
            });
            db.Alerts.Add(new AlertEvent
            {
                Severity = AlertSeverity.Warning,
                Category = AlertCategory.Crop,
                Key = "crop:air_temp_night_c:test",
                ParameterKey = "air_temp_night_c",
                Message = "cool",
                Active = false,
                CreatedAt = Noon(today.AddDays(-1))
            });
            await db.SaveChangesAsync();
        }

        var home = await _client.GetFromJsonAsync<HomeShape>("/api/dashboard");
        var temperature = Assert.Single(home!.Metrics, metric => metric.Metric == "temperature");
        Assert.Equal(today.AddDays(-13).ToString("yyyy-MM-dd"), temperature.Days[0].Date);
        Assert.Equal(today.ToString("yyyy-MM-dd"), temperature.Days[^1].Date);
        Assert.Equal("critical", temperature.Days[^1].Status);
        Assert.Equal("warning", temperature.Days[^2].Status);
        Assert.Equal("noData", temperature.Days[^3].Status);

        var alerts = await _client.GetFromJsonAsync<List<AlertRow>>("/api/alerts?category=crop");
        Assert.Contains(alerts!, alert => alert.Key == "crop:air_temp_day_c:test");
    }

    [Fact]
    public async Task OverrideDefaultsToThirtyMinutesAndUntilAutoSurvivesRestart()
    {
        var preset = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Light}/override", new { on = true, durationSeconds = 3600 });
        preset.EnsureSuccessStatusCode();
        var hour = await preset.Content.ReadFromJsonAsync<TimerShape>();
        Assert.False(hour!.UntilAuto);
        Assert.InRange(hour.RemainingSeconds!.Value, 3590, 3600);

        var omitted = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Fan}/override", new { on = false });
        omitted.EnsureSuccessStatusCode();
        var halfHour = await omitted.Content.ReadFromJsonAsync<TimerShape>();
        Assert.False(halfHour!.UntilAuto);
        Assert.InRange(halfHour.RemainingSeconds!.Value, 1790, 1800);

        var open = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Exhaust}/override", new { on = true, untilAuto = true, durationSeconds = 60 });
        open.EnsureSuccessStatusCode();
        var until = await open.Content.ReadFromJsonAsync<TimerShape>();
        Assert.True(until!.UntilAuto);
        Assert.Null(until.EndsAt);
        Assert.Null(until.RemainingSeconds);

        var actuators = await _client.GetFromJsonAsync<List<ActuatorShape>>("/api/actuators");
        var exhaust = Assert.Single(actuators!, item => item.Kind == "exhaust");
        Assert.Equal("manual", exhaust.Mode);
        Assert.True(exhaust.Override!.UntilAuto);
        Assert.Null(exhaust.Override.RemainingSeconds);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.Alerts.Add(new AlertEvent
            {
                Severity = AlertSeverity.Warning,
                Category = AlertCategory.Crop,
                Key = "override:does-not-hide",
                Message = "still visible",
                Active = true,
                CreatedAt = DateTimeOffset.UtcNow
            });
            db.SafetyLatches.Add(new SafetyLatch
            {
                Id = Guid.NewGuid(),
                DeviceId = DemoIds.RelayDevice,
                NodeId = "actuator-01",
                CutoffId = "lowlow-cut",
                State = LatchState.Tripped,
                InputActive = true,
                InputKnown = true,
                LatchedUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<GrowService>().RehydrateAsync(CancellationToken.None);
        }

        await using var check = _factory.Services.CreateAsyncScope();
        var saved = check.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
        var restored = await saved.Overrides.SingleAsync(item => item.ActuatorId == DemoIds.Exhaust && item.ClearedAt == null);
        Assert.Null(restored.ExpiresAt);
        var visible = await _client.GetFromJsonAsync<List<AlertRow>>("/api/alerts");
        Assert.Contains(visible!, alert => alert.Key == "override:does-not-hide");
        var blocked = await _client.PostAsJsonAsync($"/api/actuators/{DemoIds.Pump}/override", new { on = true, untilAuto = true });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var home = await _client.GetFromJsonAsync<HomeShape>("/api/dashboard");
        Assert.Equal("held", home!.Startup.State);
        Assert.Equal("Pump held off: low-low cutoff", home.Startup.HeldReason);
        Assert.DoesNotContain("reservoir", home.Startup.HeldReason, StringComparison.OrdinalIgnoreCase);

        var cleared = await _client.DeleteAsync($"/api/actuators/{DemoIds.Exhaust}/override");
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
    }

    [Fact]
    public async Task PhWizardListsTheAtlasOrder()
    {
        var wizard = await _client.GetFromJsonAsync<WizardShape>("/api/calibration-wizard");
        Assert.Equal("ph", wizard!.Metric);
        Assert.False(wizard.TemperatureCompensated);
        Assert.Equal(5, wizard.Steps.Count);
        Assert.Equal("prepare", wizard.Steps[0].Kind);
        Assert.Equal("Mid 7.00", wizard.Steps[1].Name);
        Assert.Equal(7.00, wizard.Steps[1].Standard);
        Assert.True(wizard.Steps[1].ClearsPrior);
        Assert.Equal("low", wizard.Steps[2].Kind);
        Assert.Equal(4.00, wizard.Steps[2].Standard);
        Assert.True(wizard.Steps[2].Required);
        Assert.Equal("high", wizard.Steps[3].Kind);
        Assert.Equal(10.00, wizard.Steps[3].Standard);
        Assert.False(wizard.Steps[3].Required);
        Assert.Equal("finish", wizard.Steps[4].Kind);
    }

    private sealed class HomeShape
    {
        public string ActiveStage { get; set; } = "";
        public string TargetStage { get; set; } = "";
        public string DailyStatusRule { get; set; } = "";
        public string DayPhase { get; set; } = "";
        public StartupShape Startup { get; set; } = new();
        public List<MetricShape> Metrics { get; set; } = [];
    }

    private sealed class StartupShape
    {
        public string State { get; set; } = "";
        public string? HeldReason { get; set; }
    }

    private sealed class MetricShape
    {
        public string Metric { get; set; } = "";
        public bool Installed { get; set; }
        public double? Value { get; set; }
        public string Unit { get; set; } = "";
        public string Status { get; set; } = "";
        public double? Target { get; set; }
        public string? ParameterKey { get; set; }
        public string? LightsOnParameterKey { get; set; }
        public double? LightsOnTarget { get; set; }
        public double? LightsOnRangeLow { get; set; }
        public double? LightsOnRangeHigh { get; set; }
        public List<DayShape> Days { get; set; } = [];
    }

    private sealed class DayShape
    {
        public string Date { get; set; } = "";
        public string Status { get; set; } = "";
    }

    private sealed class InventoryShape
    {
        public string Metric { get; set; } = "";
        public bool Installed { get; set; }
        public string? SensorId { get; set; }
        public string? NodeId { get; set; }
        public string State { get; set; } = "";
    }

    private sealed class ProfileShape
    {
        public string Key { get; set; } = "";
        public List<SetpointShape> Setpoints { get; set; } = [];
    }

    private sealed class SetpointShape
    {
        public string Key { get; set; } = "";
        public double? Target { get; set; }
        public string Basis { get; set; } = "";
        public string Applies { get; set; } = "";
    }

    private sealed class TimerShape
    {
        public bool UntilAuto { get; set; }
        public DateTimeOffset? EndsAt { get; set; }
        public int? RemainingSeconds { get; set; }
    }

    private sealed class ActuatorShape
    {
        public string Kind { get; set; } = "";
        public string Mode { get; set; } = "";
        public OverrideShape? Override { get; set; }
    }

    private sealed class OverrideShape
    {
        public bool UntilAuto { get; set; }
        public int? RemainingSeconds { get; set; }
    }

    private sealed class AlertRow
    {
        public string Key { get; set; } = "";
    }

    private sealed class WizardShape
    {
        public string Metric { get; set; } = "";
        public bool TemperatureCompensated { get; set; }
        public List<StepShape> Steps { get; set; } = [];
    }

    private sealed class StepShape
    {
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public double? Standard { get; set; }
        public bool Required { get; set; }
        public bool ClearsPrior { get; set; }
    }
}
