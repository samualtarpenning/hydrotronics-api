using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hydrotronics.Application.Alerts;
using Hydrotronics.Application.Calibration;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Dashboard;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hydrotronics.Tests;

public class ScreenGapLogicTests
{
    [Fact]
    public void DailyStripOverlapUsesTheHalfOpenLocalDay()
    {
        var start = new DateTimeOffset(2026, 12, 16, 6, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(1);
        var noon = start.AddHours(12);
        Assert.True(DailyStrip.Overlaps(noon, noon, start, end));
        Assert.False(DailyStrip.Overlaps(end, end, start, end));
        Assert.True(DailyStrip.Overlaps(start.AddHours(-1), noon, start, end));
        Assert.False(DailyStrip.Overlaps(start.AddDays(-2), start, start, end));
        Assert.Equal("agreed", DailyStrip.Rule);
    }

    [Fact]
    public void CropAndFaultCopyUseScreenTextAndTheCrossedBound()
    {
        var since = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        var copy = AlertCopy.ForCrop("rh_day_pct", "%RH", 50, 70, 40, 80, 30, 90, LatchSeverity.Warning, AlarmDirection.High, since.AddMinutes(-40), since);
        Assert.Equal("Humidity high", copy.Title);
        Assert.Equal("Above warning 80 % for 40 min", copy.Detail);
        Assert.Equal(80, copy.Threshold);
        Assert.Equal("50–70 %", copy.TargetText);
        Assert.DoesNotContain("Vegetative", copy.TargetText, StringComparison.Ordinal);

        var hot = AlertCopy.ForCrop("air_temp_day_c", "degC", 20, 24, 17, 27, 14, 30, LatchSeverity.Critical, AlarmDirection.High, since.AddMinutes(-5), since);
        Assert.Equal("Air temperature high", hot.Title);
        Assert.Equal("Above critical 30 °C for 5 min", hot.Detail);
        Assert.Equal(30, hot.Threshold);
        Assert.Equal("20–24 °C", AlertCopy.WithoutStage("20–24 °C · Vegetative"));

        Assert.Equal("pH probe not responding", AlertCopy.FaultTitle(SensorMetric.Ph, SensorFaultKind.Stale));
        Assert.Equal("No valid reading within the stale limit.", AlertCopy.FaultDetail(SensorFaultKind.Stale));
        Assert.Equal("value < 17 or value > 29", AlertCopy.AlarmWhen(17, 29));
        Assert.Equal("value > 1.5", AlertCopy.AlarmWhen(null, 1.5));
    }

    [Fact]
    public void HeldTextBlamesTheReservoirOnlyWhenThatSensorIsInstalled()
    {
        Assert.Equal("Pump held off: low-low cutoff", HomePresentation.HeldReason("lowlow-cut", false));
        Assert.Equal("Pump held off: reservoir low", HomePresentation.HeldReason("lowlow-cut", false, reservoirInstalled: true));
        Assert.Equal("Pump held off: leak", HomePresentation.HeldReason("leak-cut", false));
        Assert.Equal("Pump held off: max run time", HomePresentation.HeldReason(null, true));
    }

    [Fact]
    public void PhStabilityUsesTheLastMinuteOfSamples()
    {
        var waiting = PhStability.Evaluate([7.0, 7.01]);
        Assert.Equal("Waiting for readings", waiting.Label);
        Assert.False(waiting.ReadyToCapture);

        var stable = PhStability.Evaluate([7.00, 7.01, 7.00]);
        Assert.True(stable.Stable);
        Assert.Equal("Stable · ready to capture", stable.Label);
        Assert.Equal(0.01, stable.Drift);

        var drifting = PhStability.Evaluate([6.0, 6.5, 6.1]);
        Assert.False(drifting.Stable);
        Assert.StartsWith("Drifting", drifting.Label, StringComparison.Ordinal);
        Assert.Equal(0.5, drifting.Drift);
    }
}

[Collection("api")]
public class ScreenGapApiTests
{
    [Fact]
    public async Task HomeShowsDliStartingTextAndOnlyTheFourActuators()
    {
        using var factory = new GapFactory();
        var client = Client(factory);
        var home = await client.GetFromJsonAsync<HomeBody>("/api/dashboard");
        Assert.Equal("agreed", home!.DailyStatusRule);
        Assert.Equal("starting", home.Startup.State);
        Assert.Equal("Starting up", home.Startup.Title);
        var dli = Assert.Single(home.Metrics, metric => metric.Metric == "dli");
        Assert.False(dli.Installed);
        Assert.Equal("notInstalled", dli.Status);
        Assert.Equal("mol", dli.Unit);
        Assert.Equal(14, dli.Days.Count);
        Assert.All(dli.Days, day => Assert.Equal("noData", day.Status));
        Assert.Equal(["Circulation fan", "Exhaust fan", "Irrigation pump", "Lights"], home.Actuators.Select(item => item.Name).Order().ToArray());
        Assert.Equal(["exhaust", "fan", "light", "pump"], home.Actuators.Select(item => item.Kind).Order().ToArray());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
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
        }

        var held = await client.GetFromJsonAsync<HomeBody>("/api/dashboard");
        Assert.Equal("held", held!.Startup.State);
        Assert.Equal("Pump held off: low-low cutoff", held.Startup.HeldReason);
        Assert.Equal(4, held.Actuators.Count);
    }

    [Fact]
    public async Task DailyStatusFollowsAlarmOverlapAndEscalation()
    {
        using var factory = new GapFactory();
        var client = Client(factory);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        DateTimeOffset At(DateOnly day, int hour)
        {
            var local = DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(hour, 0)), DateTimeKind.Unspecified);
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

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            foreach (var day in new[] { today, today.AddDays(-1), today.AddDays(-2) })
            {
                db.Readings.Add(Reading(SensorMetric.Temperature, DemoIds.Temperature, 21, "C", At(day, 12)));
            }

            db.Alerts.Add(new AlertEvent
            {
                Severity = AlertSeverity.Warning,
                Category = AlertCategory.Crop,
                Key = "gap:still-open",
                ParameterKey = "air_temp_night_c",
                Message = "open",
                Active = true,
                CreatedAt = At(today.AddDays(-2), 8)
            });
            var escalated = new AlertEvent
            {
                Severity = AlertSeverity.Critical,
                Category = AlertCategory.Crop,
                Key = "gap:escalated",
                ParameterKey = "air_temp_day_c",
                Message = "escalated",
                Active = true,
                CreatedAt = At(today.AddDays(-2), 12)
            };
            db.Alerts.Add(escalated);
            await db.SaveChangesAsync();
            db.AlertSeveritySpans.Add(new AlertSeveritySpan
            {
                AlertId = escalated.Id,
                ParameterKey = "air_temp_day_c",
                Severity = AlertSeverity.Warning,
                StartedAt = At(today.AddDays(-2), 12),
                EndedAt = At(today.AddDays(-1), 18)
            });
            db.AlertSeveritySpans.Add(new AlertSeveritySpan
            {
                AlertId = escalated.Id,
                ParameterKey = "air_temp_day_c",
                Severity = AlertSeverity.Critical,
                StartedAt = At(today.AddDays(-1), 18)
            });
            await db.SaveChangesAsync();
        }

        var home = await client.GetFromJsonAsync<HomeBody>("/api/dashboard");
        var temperature = Assert.Single(home!.Metrics, metric => metric.Metric == "temperature");
        Assert.Equal("noData", temperature.Days.Single(day => day.Date == today.AddDays(-3).ToString("yyyy-MM-dd")).Status);
        Assert.Equal("warning", temperature.Days.Single(day => day.Date == today.AddDays(-2).ToString("yyyy-MM-dd")).Status);
        Assert.Equal("critical", temperature.Days.Single(day => day.Date == today.AddDays(-1).ToString("yyyy-MM-dd")).Status);
        Assert.Equal("critical", temperature.Days.Single(day => day.Date == today.ToString("yyyy-MM-dd")).Status);
    }

    [Fact]
    public async Task HistoryNowIsLiveAndTodayIsSeparateFromTheWindow()
    {
        using var factory = new GapFactory();
        var client = Client(factory);
        var now = DateTimeOffset.UtcNow;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var dayStart = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        var earlier = dayStart < now ? dayStart : now;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            db.Readings.Add(Reading(SensorMetric.Temperature, DemoIds.Temperature, 18, "C", earlier));
            db.Readings.Add(Reading(SensorMetric.Temperature, DemoIds.Temperature, 30, "C", now));
            db.HourlyAggregates.Add(new HourlyAggregate
            {
                DeviceId = DemoIds.SensorDevice,
                Metric = SensorMetric.Temperature,
                HourStart = now.AddHours(-2),
                Min = 1,
                Max = 2,
                Average = 1.5,
                SampleCount = 4
            });
            await db.SaveChangesAsync();
        }

        var history = await client.GetFromJsonAsync<HistoryBody>("/api/history?metric=temperature&range=24h");
        Assert.Equal(30, history!.Summary.Now);
        Assert.Equal(1, history.Summary.Min);
        Assert.Equal(2, history.Summary.Max);
        Assert.Equal(1.5, history.Summary.Average);
        Assert.Equal(18, history.Summary.TodayMin);
        Assert.Equal(30, history.Summary.TodayMax);
        Assert.Equal(24, history.Summary.TotalHours);
    }

    [Fact]
    public async Task SavingProfileSetpointsRefreshesTheAlarmLines()
    {
        using var factory = new GapFactory();
        var client = Client(factory);
        var before = await client.GetFromJsonAsync<ProfileBody>("/api/profile");
        var day = Assert.Single(before!.Setpoints, item => item.Key == "air_temp_day_c");
        var saved = await client.PutAsJsonAsync("/api/profile/setpoints", new
        {
            setpoints = new[]
            {
                new
                {
                    key = day.Key,
                    target = day.Target,
                    rangeLow = day.RangeLow,
                    rangeHigh = day.RangeHigh,
                    warnLow = day.WarnLow,
                    warnHigh = 29,
                    critLow = day.CritLow,
                    critHigh = day.CritHigh,
                    hysteresis = day.Hysteresis,
                    persistenceSeconds = day.PersistenceSeconds,
                    criticalPersistenceSeconds = day.CriticalPersistenceSeconds
                }
            }
        });
        saved.EnsureSuccessStatusCode();
        var edited = await saved.Content.ReadFromJsonAsync<ProfileBody>();
        Assert.Equal("value < 17 or value > 29", Assert.Single(edited!.Setpoints, item => item.Key == "air_temp_day_c").AlarmWhenWarning);
        var night = Assert.Single(edited.Setpoints, item => item.Key == "air_temp_night_c");
        Assert.Contains("value < 8", night.AlarmWhenWarning, StringComparison.Ordinal);

        var restored = await client.PostAsync("/api/profile/restore-defaults", null);
        restored.EnsureSuccessStatusCode();
        var again = await restored.Content.ReadFromJsonAsync<ProfileBody>();
        Assert.Equal("value < 17 or value > 27", Assert.Single(again!.Setpoints, item => item.Key == "air_temp_day_c").AlarmWhenWarning);
    }

    [Fact]
    public async Task RaisedAlarmsUseTheScreenTitleDetailAndThreshold()
    {
        using var factory = new GapFactory();
        var client = Client(factory);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            foreach (var schedule in db.Schedules)
            {
                schedule.Enabled = false;
            }

            var device = await db.Devices.SingleAsync(item => item.Id == DemoIds.SensorDevice);
            device.Host = "off://not-simulated";
            var humiditySensor = await db.Sensors.SingleAsync(item => item.Id == DemoIds.Humidity);
            humiditySensor.PhysicalMax = 100;
            db.Readings.Add(Reading(SensorMetric.Humidity, DemoIds.Humidity, 85, "%", DateTimeOffset.UtcNow));
            db.AlarmMemory.Add(new AlarmMemoryRow
            {
                Key = "crop:rh_day_pct",
                Severity = (int)LatchSeverity.Clear,
                Direction = (int)AlarmDirection.High,
                WarningSince = DateTimeOffset.UtcNow.AddMinutes(-40),
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<GrowService>().TickAsync(CancellationToken.None);
        }

        var warning = await client.GetFromJsonAsync<List<AlertBody>>("/api/alerts?category=crop");
        var humidity = Assert.Single(warning!, alert => alert.Title == "Humidity high");
        Assert.Equal("Above warning 80 % for 40 min", humidity.Detail);
        Assert.Equal(80, humidity.Threshold);
        Assert.Equal("50–70 %", humidity.TargetText);
        Assert.DoesNotContain("·", humidity.TargetText, StringComparison.Ordinal);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var memory = await db.AlarmMemory.SingleAsync(item => item.Key == "crop:rh_day_pct");
            memory.CriticalSince = DateTimeOffset.UtcNow.AddMinutes(-10);
            db.Readings.Add(Reading(SensorMetric.Humidity, DemoIds.Humidity, 95, "%", DateTimeOffset.UtcNow.AddSeconds(2)));
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<GrowService>().TickAsync(CancellationToken.None);
        }

        var critical = await client.GetFromJsonAsync<List<AlertBody>>("/api/alerts?category=crop");
        var escalated = Assert.Single(critical!, alert => alert.Key.StartsWith("crop:rh_day_pct", StringComparison.Ordinal));
        Assert.Equal("critical", escalated.Severity);
        Assert.Equal("Humidity high", escalated.Title);
        Assert.Equal("Above critical 90 % for 10 min", escalated.Detail);
        Assert.Equal(90, escalated.Threshold);
        await using var check = factory.Services.CreateAsyncScope();
        var spans = await check.ServiceProvider.GetRequiredService<HydrotronicsDbContext>().AlertSeveritySpans.Where(span => span.ParameterKey == "rh_day_pct").ToListAsync();
        Assert.Contains(spans, span => span.Severity == AlertSeverity.Warning && span.EndedAt != null);
        Assert.Contains(spans, span => span.Severity == AlertSeverity.Critical && span.EndedAt == null);
    }

    [Fact]
    public async Task StalePhProbeSaysNotResponding()
    {
        using var factory = new GapFactory();
        var client = Client(factory);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var device = await db.Devices.SingleAsync(item => item.Id == DemoIds.SensorDevice);
            device.Host = "off://not-simulated";
            var probe = await db.Sensors.SingleAsync(item => item.Id == DemoIds.Ph);
            probe.LastValidAt = DateTimeOffset.UtcNow.AddMinutes(-10);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<GrowService>().TickAsync(CancellationToken.None);
        }

        var alerts = await client.GetFromJsonAsync<List<AlertBody>>("/api/alerts?category=sensorFault");
        var stale = Assert.Single(alerts!, alert => alert.Title == "pH probe not responding");
        Assert.Equal("No valid reading within the stale limit.", stale.Detail);
    }

    [Fact]
    public async Task HistoryActuatorPushIncludesCycleAndTimer()
    {
        using var factory = new GapFactory { CaptureLive = true };
        var client = Client(factory);
        var command = await client.PostAsJsonAsync($"/api/actuators/{DemoIds.Pump}/commands", new { on = true, durationSeconds = 90, reason = "gap" });
        command.EnsureSuccessStatusCode();
        var published = factory.Notifier.Actuators.Last(item => item.Id == DemoIds.Pump);
        Assert.NotNull(published.Timer);
        Assert.Equal("oneShot", published.Timer.Kind);
        Assert.NotNull(published.Cycle);
        Assert.False(string.IsNullOrWhiteSpace(published.Cycle.Phase));
        var actuators = await client.GetFromJsonAsync<List<ActuatorBody>>("/api/actuators");
        var pump = Assert.Single(actuators!, item => item.Kind == "pump");
        Assert.Equal(pump.Timer!.Kind, published.Timer.Kind);
        Assert.Equal(pump.Cycle!.Phase, published.Cycle.Phase);
    }

    [Fact]
    public async Task CalibrationSessionPausesDosingAndOnlyLogsPoints()
    {
        using var factory = new GapFactory();
        var client = Client(factory);
        var before = await client.GetFromJsonAsync<DosingBody>("/api/dosing");
        Assert.True(before!.Locked);
        Assert.Equal("restart_until_probes_valid", before.LockReason);
        Assert.False(before.CalibrationPaused);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            Assert.Empty(await db.Calibrations.ToListAsync());
            Assert.Empty(await db.Commands.ToListAsync());
        }

        var started = await client.PostAsJsonAsync("/api/calibration-wizard/session", new { performedBy = "sam" });
        started.EnsureSuccessStatusCode();
        var session = await started.Content.ReadFromJsonAsync<SessionBody>();
        Assert.Equal("prepare", session!.StepKind);
        Assert.Equal("Prepare", session.StepName);
        Assert.Equal(1, session.Step);
        Assert.Equal(5, session.StepCount);
        Assert.True(session.DosingPaused);
        Assert.Equal("Waiting for readings", session.Stability.Label);

        var dosing = await client.GetFromJsonAsync<DosingBody>("/api/dosing");
        Assert.True(dosing!.Locked);
        Assert.Equal("restart_until_probes_valid", dosing.LockReason);
        Assert.True(dosing.CalibrationPaused);
        Assert.Equal("calibration", dosing.CalibrationPauseReason);

        var mid = await client.PostAsync("/api/calibration-wizard/session/advance", null);
        mid.EnsureSuccessStatusCode();
        Assert.Equal("mid", (await mid.Content.ReadFromJsonAsync<SessionBody>())!.StepKind);
        var skippedEarly = await client.PostAsync("/api/calibration-wizard/session/skip", null);
        Assert.Equal(HttpStatusCode.Conflict, skippedEarly.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Readings.Add(Reading(SensorMetric.Ph, DemoIds.Ph, 7.00, "pH", now.AddSeconds(-20)));
            db.Readings.Add(Reading(SensorMetric.Ph, DemoIds.Ph, 7.01, "pH", now.AddSeconds(-10)));
            db.Readings.Add(Reading(SensorMetric.Ph, DemoIds.Ph, 7.00, "pH", now.AddSeconds(-5)));
            await db.SaveChangesAsync();
        }

        var ready = await client.GetFromJsonAsync<SessionBody>("/api/calibration-wizard/session");
        Assert.Equal("Stable · ready to capture", ready!.Stability.Label);
        Assert.True(ready.Stability.ReadyToCapture);

        var low = await client.PostAsync("/api/calibration-wizard/session/advance", null);
        low.EnsureSuccessStatusCode();
        Assert.Equal("low", (await low.Content.ReadFromJsonAsync<SessionBody>())!.StepKind);
        var high = await client.PostAsync("/api/calibration-wizard/session/advance", null);
        high.EnsureSuccessStatusCode();
        var highSession = await high.Content.ReadFromJsonAsync<SessionBody>();
        Assert.Equal("high", highSession!.StepKind);
        Assert.True(highSession.CanSkip);
        var finish = await client.PostAsync("/api/calibration-wizard/session/skip", null);
        finish.EnsureSuccessStatusCode();
        var skipped = await finish.Content.ReadFromJsonAsync<SessionBody>();
        Assert.Equal("finish", skipped!.StepKind);
        Assert.True(skipped.HighSkipped);
        var done = await client.PostAsync("/api/calibration-wizard/session/finish", null);
        done.EnsureSuccessStatusCode();
        Assert.Equal("finished", (await done.Content.ReadFromJsonAsync<SessionBody>())!.Status);

        var after = await client.GetFromJsonAsync<DosingBody>("/api/dosing");
        Assert.True(after!.Locked);
        Assert.Equal("restart_until_probes_valid", after.LockReason);
        Assert.False(after.CalibrationPaused);
        var records = await client.GetFromJsonAsync<List<CalibrationBody>>("/api/calibrations");
        Assert.Contains(records!, item => item.Kind == "mid" && item.Result == "logged");
        Assert.Contains(records!, item => item.Kind == "low" && item.Result == "logged");
        Assert.DoesNotContain(records!, item => item.Kind == "high");

        var again = await client.PostAsJsonAsync("/api/calibration-wizard/session", new { performedBy = "sam" });
        again.EnsureSuccessStatusCode();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GrowService>().RehydrateAsync(CancellationToken.None);
        }

        var duringRestart = await client.GetFromJsonAsync<DosingBody>("/api/dosing");
        Assert.True(duringRestart!.CalibrationPaused);
        Assert.True(duringRestart.Locked);
        var cancelled = await client.PostAsync("/api/calibration-wizard/session/cancel", null);
        cancelled.EnsureSuccessStatusCode();
        Assert.Equal("cancelled", (await cancelled.Content.ReadFromJsonAsync<SessionBody>())!.Status);
        var released = await client.GetFromJsonAsync<DosingBody>("/api/dosing");
        Assert.False(released!.CalibrationPaused);
        Assert.True(released.Locked);
        Assert.Equal("restart_until_probes_valid", released.LockReason);

        var soon = await client.PostAsJsonAsync("/api/sensors/climate-01/ezo-ph-01/calibrations", new
        {
            kind = "offset",
            performedBy = "sam",
            result = "applied",
            nextDueUtc = DateTimeOffset.UtcNow.AddDays(3)
        });
        soon.EnsureSuccessStatusCode();
        Assert.Equal("dueSoon", (await soon.Content.ReadFromJsonAsync<CalibrationBody>())!.DueState);
        await using var commands = factory.Services.CreateAsyncScope();
        Assert.Empty(await commands.ServiceProvider.GetRequiredService<HydrotronicsDbContext>().Commands.ToListAsync());
    }

    private static HttpClient Client(GapFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
        return client;
    }

    private static SensorReading Reading(SensorMetric metric, Guid sensorId, double value, string unit, DateTimeOffset at) => new()
    {
        DeviceId = DemoIds.SensorDevice,
        SensorId = sensorId,
        Metric = metric,
        Value = value,
        Unit = unit,
        RecordedAt = at,
        Source = ReadingSource.Push,
        Quality = ReadingQuality.Valid
    };

    private sealed class HomeBody
    {
        public string DailyStatusRule { get; set; } = "";
        public StartupBody Startup { get; set; } = new();
        public List<MetricBody> Metrics { get; set; } = [];
        public List<ActuatorBody> Actuators { get; set; } = [];
    }

    private sealed class StartupBody
    {
        public string State { get; set; } = "";
        public string? Title { get; set; }
        public string? HeldReason { get; set; }
    }

    private sealed class MetricBody
    {
        public string Metric { get; set; } = "";
        public bool Installed { get; set; }
        public string Status { get; set; } = "";
        public string Unit { get; set; } = "";
        public List<DayBody> Days { get; set; } = [];
    }

    private sealed class DayBody
    {
        public string Date { get; set; } = "";
        public string Status { get; set; } = "";
    }

    private sealed class ActuatorBody
    {
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public TimerBody? Timer { get; set; }
        public CycleBody? Cycle { get; set; }
    }

    private sealed class TimerBody
    {
        public string Kind { get; set; } = "";
    }

    private sealed class CycleBody
    {
        public string? Phase { get; set; }
    }

    private sealed class HistoryBody
    {
        public SummaryBody Summary { get; set; } = new();
    }

    private sealed class SummaryBody
    {
        public double? Now { get; set; }
        public double? Min { get; set; }
        public double? Max { get; set; }
        public double? Average { get; set; }
        public double? TodayMin { get; set; }
        public double? TodayMax { get; set; }
        public double TotalHours { get; set; }
    }

    private sealed class ProfileBody
    {
        public List<SetpointBody> Setpoints { get; set; } = [];
    }

    private sealed class SetpointBody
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
        public string? AlarmWhenWarning { get; set; }
    }

    private sealed class AlertBody
    {
        public string Key { get; set; } = "";
        public string Severity { get; set; } = "";
        public string? Title { get; set; }
        public string? Detail { get; set; }
        public double? Threshold { get; set; }
        public string? TargetText { get; set; }
    }

    private sealed class DosingBody
    {
        public bool Locked { get; set; }
        public string? LockReason { get; set; }
        public bool CalibrationPaused { get; set; }
        public string? CalibrationPauseReason { get; set; }
    }

    private sealed class SessionBody
    {
        public string Status { get; set; } = "";
        public int Step { get; set; }
        public int StepCount { get; set; }
        public string StepKind { get; set; } = "";
        public string StepName { get; set; } = "";
        public bool CanSkip { get; set; }
        public bool HighSkipped { get; set; }
        public bool DosingPaused { get; set; }
        public StabilityBody Stability { get; set; } = new();
    }

    private sealed class StabilityBody
    {
        public string Label { get; set; } = "";
        public bool ReadyToCapture { get; set; }
    }

    private sealed class CalibrationBody
    {
        public string Kind { get; set; } = "";
        public string Result { get; set; } = "";
        public string DueState { get; set; } = "";
    }
}

public sealed class RecordingNotifier : ILiveNotifier
{
    public List<ActuatorDto> Actuators { get; } = [];

    public Task ActuatorAsync(ActuatorDto actuator, CancellationToken cancellationToken)
    {
        Actuators.Add(actuator);
        return Task.CompletedTask;
    }

    public Task ReadingsAsync(IReadOnlyList<ReadingDto> readings, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task DeviceAsync(DeviceDto device, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task AlertAsync(AlertDto alert, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task TimersAsync(IReadOnlyList<TimerDto> timers, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task SystemStatusAsync(SystemStatusDto status, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task TimeAsync(SystemTimeDto time, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task LatchesAsync(IReadOnlyList<SafetyLatchDto> latches, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task RestartAsync(RestartEventDto restart, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task CameraStillAsync(CameraStillDto still, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class GapFactory : WebApplicationFactory<Program>
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"hydro-gap-{Guid.NewGuid():N}.db");
    private readonly string _timersDatabase = Path.Combine(Path.GetTempPath(), $"hydro-gap-timers-{Guid.NewGuid():N}.db");
    public RecordingNotifier Notifier { get; } = new();
    public bool CaptureLive { get; init; }

    public GapFactory()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Hydrotronics", $"Data Source={_database}");
        Environment.SetEnvironmentVariable("Hydrotronics__LoopEnabled", "false");
        Environment.SetEnvironmentVariable("Hydrotronics__Mode", "Simulated");
        Environment.SetEnvironmentVariable("Hydrotronics__SeedDemo", "true");
        Environment.SetEnvironmentVariable("HostMetrics__Source", "Push");
        Environment.SetEnvironmentVariable("Auth__ApiKey", "test-key");
        Environment.SetEnvironmentVariable("Hydrotronics__TimeTrust", "trusted");
        Environment.SetEnvironmentVariable("Hydrotronics__TimeHelperPath", TestClock.AbsentHelperPath);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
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
            ["Hydrotronics:TimeTrust"] = "trusted",
            ["Hydrotronics:TimeHelperPath"] = TestClock.AbsentHelperPath,
            ["TimersService:BaseUrl"] = "",
            ["TimersService:DatabasePath"] = _timersDatabase
        }));
        if (CaptureLive)
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ILiveNotifier>();
                services.AddSingleton<ILiveNotifier>(Notifier);
            });
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var database in new[] { _database, _timersDatabase })
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var candidate = database + suffix;
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
        }
    }
}
