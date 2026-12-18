using System.Net;
using System.Net.Http.Json;
using Hydrotronics.Application.Restart;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Hydrotronics.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hydrotronics.Tests;

public class RestartRecoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RestartReasonFollowsTheShutdownMarkerAndTheHeartbeatGap()
    {
        Assert.Equal("service_restart", RestartRecovery.Classify(false, false, null, Now));
        Assert.Equal("clean_shutdown", RestartRecovery.Classify(true, true, Now.AddMinutes(-10), Now));
        Assert.Equal("crash", RestartRecovery.Classify(true, false, Now.AddSeconds(-30), Now));
        Assert.Equal("power_loss", RestartRecovery.Classify(true, false, Now.AddHours(-3), Now));
        Assert.Equal("power_loss", RestartRecovery.Classify(true, false, null, Now));
    }

    [Fact]
    public void UntrustedTimeHoldsLightsAndTurnsOtherOutputsOff()
    {
        Assert.Equal((true, "hold"), RestartRecovery.Hold(ActuatorKind.Light, false, null, true));
        Assert.Equal((false, "no_trusted_time"), RestartRecovery.Hold(ActuatorKind.Fan, false, true, true));
        Assert.Equal((false, "no_trusted_time"), RestartRecovery.Hold(ActuatorKind.Exhaust, false, true, true));
        Assert.Equal((false, "no_trusted_time"), RestartRecovery.Hold(ActuatorKind.Pump, true, true, true));
        Assert.False(RestartRecovery.Expired(Now.AddMinutes(-1), Now, false));
        Assert.True(RestartRecovery.Expired(Now.AddMinutes(-1), Now, true));
        Assert.Equal("power_loss", RestartRecovery.DoseAbortCause("power_loss"));
        Assert.Equal("server_restart", RestartRecovery.DoseAbortCause("crash"));
    }

    [Fact]
    public void ALatchBeatsAScheduleAndAnAckPlanStaysOff()
    {
        var planned = RestartRecovery.Plan(true, ActuatorKind.Pump, false, true, true, true, "schedule", "Irrigation window.", null, "Pump held off: leak");
        Assert.False(planned.On);
        Assert.Equal("interlock", planned.Source);
        Assert.True(planned.Command);
    }
}

[Collection("api")]
public class RestartApiTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;
    private readonly ApiFactory _factory;

    public RestartApiTests(ApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task StartupReloadsStateExpiresTimersAndDoesNotRestartThePump()
    {
        var snapshot = await _client.GetFromJsonAsync<SnapshotShape>("/api/ui/snapshot");
        Assert.NotNull(snapshot);
        Assert.True(snapshot!.SnapshotSeq >= 1);
        Assert.Equal("vegetative", snapshot.ActiveStage);
        Assert.True(snapshot.TimeTrusted);
        Assert.True(snapshot.Dosing.Locked);
        Assert.True(snapshot.Schedules.Count >= 2);
        Assert.Contains(snapshot.Setpoints, item => item.Key == "air_temp_day_c");
        Assert.Equal("service_restart", snapshot.LatestRestart!.Reason);

        Guid futureId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
            var runtime = await db.ServerRuntime.SingleAsync();
            runtime.CleanShutdown = false;
            runtime.LastSeenUtc = DateTimeOffset.UtcNow.AddHours(-3);
            futureId = Guid.NewGuid();
            db.Overrides.Add(new ManualOverride
            {
                Id = Guid.NewGuid(),
                ActuatorId = DemoIds.Pump,
                ForcedOn = true,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-5),
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
                Reason = "old override"
            });
            db.OneShots.Add(new OneShotTimer
            {
                Id = futureId,
                ActuatorId = DemoIds.Light,
                DesiredOn = true,
                EndsAt = DateTimeOffset.UtcNow.AddHours(2),
                CreatedAt = DateTimeOffset.UtcNow,
                Reason = "still running"
            });
            db.OneShots.Add(new OneShotTimer
            {
                Id = Guid.NewGuid(),
                ActuatorId = DemoIds.Pump,
                DesiredOn = true,
                EndsAt = DateTimeOffset.UtcNow.AddMinutes(-10),
                CreatedAt = DateTimeOffset.UtcNow.AddHours(-1),
                Reason = "missed pulse"
            });
            db.Doses.Add(new DoseRecord
            {
                DoseId = "dose-1",
                NodeId = "actuator-01",
                ActuatorId = DemoIds.Pump,
                Status = "started",
                RequestedMl = 5,
                DeliveredMl = 1,
                StartedUtc = DateTimeOffset.UtcNow.AddMinutes(-2)
            });
            db.SafetyLatches.Add(new SafetyLatch
            {
                Id = Guid.NewGuid(),
                DeviceId = DemoIds.RelayDevice,
                NodeId = "actuator-01",
                CutoffId = "leak-cut",
                State = LatchState.Tripped,
                InputActive = true,
                InputKnown = true,
                LatchedUtc = DateTimeOffset.UtcNow.AddMinutes(-30)
            });
            db.Alerts.Add(new AlertEvent
            {
                Severity = AlertSeverity.Warning,
                Category = AlertCategory.Crop,
                Key = "restart:kept",
                Message = "still acknowledged",
                Active = true,
                AcknowledgedAt = DateTimeOffset.UtcNow.AddMinutes(-20),
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-25)
            });
            db.Readings.Add(new SensorReading
            {
                DeviceId = DemoIds.SensorDevice,
                SensorId = DemoIds.Temperature,
                Metric = SensorMetric.Temperature,
                Value = 21.5,
                Unit = "C",
                RecordedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                Source = ReadingSource.Push,
                Quality = ReadingQuality.Valid
            });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<GrowService>().RehydrateAsync(CancellationToken.None);
        }

        await using var check = _factory.Services.CreateAsyncScope();
        var saved = check.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
        var expired = await saved.Overrides.SingleAsync(item => item.Reason == "old override");
        Assert.Equal("expired_during_downtime", expired.EndReason);
        Assert.NotNull(expired.ClearedAt);
        var future = await saved.OneShots.SingleAsync(item => item.Id == futureId);
        Assert.Null(future.CancelledAt);
        var missed = await saved.OneShots.SingleAsync(item => item.Reason == "missed pulse");
        Assert.Equal("expired_during_downtime", missed.EndReason);
        var dose = await saved.Doses.SingleAsync(item => item.DoseId == "dose-1");
        Assert.Equal("aborted", dose.Status);
        Assert.Equal("power_loss", dose.AbortCause);
        Assert.Equal(1, dose.DeliveredMl);
        var latch = await saved.SafetyLatches.SingleAsync(item => item.CutoffId == "leak-cut");
        Assert.Equal(LatchState.Tripped, latch.State);
        var pump = await saved.Actuators.SingleAsync(item => item.Id == DemoIds.Pump);
        Assert.False(pump.IsOn);
        Assert.False(pump.DesiredOn);
        Assert.Equal("interlock", pump.DesiredSource);
        Assert.DoesNotContain(await saved.Commands.Where(item => item.ActuatorId == DemoIds.Pump).ToListAsync(), item => item.RequestedOn);
        var alert = await saved.Alerts.SingleAsync(item => item.Key == "restart:kept");
        Assert.NotNull(alert.AcknowledgedAt);
        Assert.Contains(await saved.Readings.ToListAsync(), reading => reading.Value == 21.5);

        var reloaded = await _client.GetFromJsonAsync<SnapshotShape>("/api/ui/snapshot");
        Assert.True(reloaded!.SnapshotSeq > snapshot.SnapshotSeq);
        Assert.Equal("power_loss", reloaded.LatestRestart!.Reason);
        Assert.Contains(reloaded.Readings, reading => reading.Value == 21.5);
        Assert.Contains(reloaded.Latches, item => item.State == "tripped");
        Assert.Equal("all_off", reloaded.DesiredStates.Single(item => item.NodeId == "actuator-01").OfflinePolicy.MissingCache);

        var desired = await _client.GetAsync("/api/nodes/actuator-01/desired-state");
        desired.EnsureSuccessStatusCode();
        var body = await desired.Content.ReadAsStringAsync();
        Assert.DoesNotContain("failsafeOn", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("all_off", body, StringComparison.Ordinal);
        using var second = new HttpRequestMessage(HttpMethod.Get, "/api/nodes/actuator-01/desired-state");
        second.Headers.TryAddWithoutValidation("If-None-Match", desired.Headers.ETag!.Tag);
        var notModified = await _client.SendAsync(second);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);

        var ui = await _client.PostAsJsonAsync("/api/ui/restart-event", new { reason = "normal_exit", bootId = "ui-1" });
        ui.EnsureSuccessStatusCode();
        var after = await saved.Actuators.AsNoTracking().SingleAsync(item => item.Id == DemoIds.Pump);
        Assert.False(after.IsOn);
        Assert.Equal(LatchState.Tripped, (await saved.SafetyLatches.AsNoTracking().SingleAsync(item => item.CutoffId == "leak-cut")).State);

        var log = await _client.GetFromJsonAsync<List<RestartShape>>("/api/system/restarts");
        Assert.Contains(log!, item => item.Component == "ui" && item.Reason == "normal_exit");
        Assert.Contains(log!, item => item.Reason == "power_loss");
    }
}

public class UntrustedApiFactory : ApiFactory
{
    protected override string TimeTrust => "untrusted";
}

[Collection("api")]
public class UntrustedRestartTests : IClassFixture<UntrustedApiFactory>
{
    private readonly HttpClient _client;
    private readonly UntrustedApiFactory _factory;

    public UntrustedRestartTests(UntrustedApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Api-Key", "test-key");
    }

    [Fact]
    public async Task NoTrustedTimeKeepsLightsAndForcesTheOtherOutputsOff()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HydrotronicsDbContext>();
        var light = await db.Actuators.SingleAsync(item => item.Id == DemoIds.Light);
        var fan = await db.Actuators.SingleAsync(item => item.Id == DemoIds.Fan);
        light.IsOn = true;
        light.DesiredOn = null;
        fan.IsOn = true;
        fan.DesiredOn = true;
        db.Overrides.Add(new ManualOverride
        {
            Id = Guid.NewGuid(),
            ActuatorId = DemoIds.Fan,
            ForcedOn = true,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            Reason = "held override"
        });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<GrowService>().RehydrateAsync(CancellationToken.None);

        var savedLight = await db.Actuators.SingleAsync(item => item.Id == DemoIds.Light);
        var savedFan = await db.Actuators.SingleAsync(item => item.Id == DemoIds.Fan);
        Assert.True(savedLight.DesiredOn);
        Assert.Equal("hold", savedLight.DesiredSource);
        Assert.False(savedFan.DesiredOn);
        Assert.Equal("no_trusted_time", savedFan.DesiredSource);
        var held = await db.Overrides.SingleAsync(item => item.Reason == "held override");
        Assert.Null(held.ClearedAt);

        var snapshot = await _client.GetFromJsonAsync<SnapshotShape>("/api/ui/snapshot");
        Assert.False(snapshot!.TimeTrusted);
        var policy = snapshot.DesiredStates.Single(item => item.NodeId == "actuator-01").OfflinePolicy;
        Assert.Equal("cached_schedule", policy.Mode);
        Assert.Equal("all_off", policy.MissingCache);
        Assert.Equal("continuous_off", policy.NoTrustedTime);
    }
}

file sealed class SnapshotShape
{
    public long SnapshotSeq { get; set; }
    public bool TimeTrusted { get; set; }
    public string ActiveStage { get; set; } = "";
    public RestartShape? LatestRestart { get; set; }
    public List<ScheduleShape> Schedules { get; set; } = [];
    public List<SetpointShape> Setpoints { get; set; } = [];
    public DosingShape Dosing { get; set; } = new();
    public List<ReadingShape> Readings { get; set; } = [];
    public List<LatchShape> Latches { get; set; } = [];
    public List<DesiredShape> DesiredStates { get; set; } = [];
}

file sealed class RestartShape
{
    public string Component { get; set; } = "";
    public string Reason { get; set; } = "";
}

file sealed class ScheduleShape;

file sealed class SetpointShape
{
    public string Key { get; set; } = "";
}

file sealed class DosingShape
{
    public bool Locked { get; set; }
}

file sealed class ReadingShape
{
    public double? Value { get; set; }
}

file sealed class LatchShape
{
    public string State { get; set; } = "";
}

file sealed class DesiredShape
{
    public string NodeId { get; set; } = "";
    public PolicyShape OfflinePolicy { get; set; } = new();
}

file sealed class PolicyShape
{
    public string Mode { get; set; } = "";
    public string MissingCache { get; set; } = "";
    public string NoTrustedTime { get; set; } = "";
}
