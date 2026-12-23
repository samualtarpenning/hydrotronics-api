using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Control;
using Hydrotronics.Application.Dashboard;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Restart;
using Hydrotronics.Application.Stages;
using Hydrotronics.Application.Text;
using Hydrotronics.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Services;

public sealed partial class GrowService
{
    public async Task RehydrateAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        var now = time.GetUtcNow();
        var trusted = clocks.IsTrusted;
        var runtime = await db.ServerRuntime.FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
        var hadRuntime = runtime is not null;
        var reason = RestartRecovery.Classify(hadRuntime, runtime?.CleanShutdown ?? false, runtime?.LastSeenUtc, now);
        var previousBoot = runtime?.BootId;
        var boot = process.Id;
        if (previousBoot == boot)
        {
            boot = Guid.NewGuid().ToString("N");
        }

        int? downtime = runtime?.LastSeenUtc is DateTimeOffset seen
            ? (int)Math.Clamp((now - seen).TotalSeconds, 0, int.MaxValue)
            : null;
        var restart = new RestartEvent
        {
            Component = "server",
            ComponentId = "hub",
            Reason = reason,
            BootId = boot,
            PreviousBootId = previousBoot,
            DowntimeSeconds = downtime,
            OccurredUtc = runtime?.LastSeenUtc ?? now,
            RecordedUtc = now
        };
        db.RestartEvents.Add(restart);
        if (trusted)
        {
            await ExpireDuringDowntimeAsync(now, cancellationToken);
        }
        else
        {
            logger.LogInformation("Clock is not trusted. Override expiry, timer expiry, and schedule edges are held.");
        }

        var untilAuto = await db.Overrides.Where(item => item.ClearedAt == null && item.ExpiresAt == null).ToListAsync(cancellationToken);
        foreach (var item in untilAuto)
        {
            logger.LogInformation("Override {OverrideId} is Until Auto and was restored with no end time.", item.Id);
        }

        await AbortOpenDosesAsync(reason, now, cancellationToken);
        await LockDosingAsync(now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await ProjectDesiredAsync(now, cancellationToken);
        var global = await db.StateRevisions.FirstOrDefaultAsync(item => item.Scope == "global", cancellationToken);
        if (global is null)
        {
            db.StateRevisions.Add(new StateRevision { Scope = "global", Revision = 1, UpdatedUtc = now });
        }

        runtime ??= new ServerRuntime { Id = 1 };
        runtime.StartedUtc = now;
        runtime.CleanShutdown = false;
        runtime.LastSeenUtc = now;
        runtime.BootId = boot;
        runtime.SnapshotSeq++;
        if (!hadRuntime)
        {
            db.ServerRuntime.Add(runtime);
        }

        await db.SaveChangesAsync(cancellationToken);
        await HydrateLiveReadingsAsync(now, cancellationToken);
        cadence.LastReadingPersistUtc ??= now;
        logger.LogInformation("Server restart recorded as {Reason}. Snapshot {SnapshotSeq}. Time trusted: {TimeTrusted}.", reason, runtime.SnapshotSeq, trusted);
        await _live.RestartAsync(MapRestart(restart), cancellationToken);
    }

    private async Task HydrateLiveReadingsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now.AddHours(-48);
        var recent = await db.Readings.AsNoTracking()
            .Where(reading => reading.RecordedAt >= since)
            .OrderBy(reading => reading.RecordedAt)
            .ToListAsync(cancellationToken);
        _liveReadings.Hydrate(recent);
        var air = recent
            .Where(reading => reading.Metric == SensorMetric.AirQuality && reading.Quality == ReadingQuality.Valid && reading.SensorId is not null)
            .Select(reading => (reading.SensorId!.Value, reading.RecordedAt, reading.Value));
        _airQuality.Hydrate(air, now);
    }

    public async Task<UiSnapshotDto> SnapshotAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var settings = await SettingsAsync(cancellationToken);
        var stage = await db.Stages.AsNoTracking().FirstOrDefaultAsync(item => item.Key == settings.ActiveStageKey, cancellationToken);
        var runtime = await db.ServerRuntime.AsNoTracking().FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
        var latest = await db.RestartEvents.AsNoTracking().OrderByDescending(item => item.Id).FirstOrDefaultAsync(cancellationToken);
        var global = await db.StateRevisions.AsNoTracking().FirstOrDefaultAsync(item => item.Scope == "global", cancellationToken);
        var dosing = await db.DosingStates.AsNoTracking().FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
        var local = GrowClock.Local(now, settings.TimeZoneId);
        return new UiSnapshotDto
        {
            SnapshotSeq = runtime?.SnapshotSeq ?? 0,
            GeneratedAt = now,
            TimeTrusted = clocks.IsTrusted,
            ActiveStage = settings.ActiveStageKey,
            ActiveStageName = stage?.Name ?? settings.ActiveStageKey,
            StageShortName = HomePresentation.StageShortName(settings.ActiveStageKey),
            ProfileSchemaVersion = settings.ProfileSchemaVersion,
            GlobalRevision = global?.Revision ?? 0,
            TargetStage = FixedTargets.StageKey,
            Setpoints = (await StageAsync(FixedTargets.StageKey, cancellationToken)).Setpoints,
            LatestRestart = latest is null ? null : MapRestart(latest),
            Schedules = await SchedulesAsync(cancellationToken),
            Cycles = await CyclesAsync(cancellationToken),
            Alerts = (await AlertsAsync(true, null, null, null, null, 1, 200, cancellationToken)).Items,
            Timers = await TimerDtosAsync(now, local, settings, cancellationToken),
            Readings = await CurrentAsync(cancellationToken),
            Latches = await LatchesAsync(cancellationToken),
            Calibrations = await CalibrationsAsync(cancellationToken),
            DesiredStates = await DesiredStatesAsync(cancellationToken),
            Actuators = await ActuatorDtosAsync(now, local, cancellationToken),
            Dosing = MapDosing(dosing)
        };
    }

    public async Task<DesiredStateDto> DesiredStateAsync(string nodeId, CancellationToken cancellationToken)
    {
        var device = await db.Devices.AsNoTracking().Include(item => item.Actuators).FirstOrDefaultAsync(item => item.NodeId == nodeId, cancellationToken)
            ?? throw new NotFoundException("Node not found.");
        var states = await DesiredStatesAsync(cancellationToken);
        return states.FirstOrDefault(item => item.NodeId == device.NodeId) ?? throw new NotFoundException("Node has no outputs.");
    }

    public async Task<List<RestartEventDto>> RestartsAsync(CancellationToken cancellationToken)
        => (await db.RestartEvents.AsNoTracking().OrderByDescending(item => item.Id).Take(200).ToListAsync(cancellationToken)).Select(MapRestart).ToList();

    public async Task<RestartEventDto> RecordUiRestartAsync(UiRestartRequest request, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "unknown" : request.Reason.Trim().ToLowerInvariant();
        if (reason is not ("normal_exit" or "crash" or "killed" or "os_restart" or "unknown"))
        {
            throw new AppValidationException("UI restart reason must be normal_exit, crash, killed, os_restart, or unknown.");
        }

        var now = time.GetUtcNow();
        var row = new RestartEvent
        {
            Component = "ui",
            ComponentId = "ui",
            Reason = reason,
            BootId = request.BootId,
            PreviousBootId = request.PreviousBootId,
            DowntimeSeconds = request.DowntimeSeconds,
            OccurredUtc = now,
            RecordedUtc = now
        };
        db.RestartEvents.Add(row);
        await NextSnapshotAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var dto = MapRestart(row);
        await _live.RestartAsync(dto, cancellationToken);
        return dto;
    }

    public async Task<DosingStateDto> DosingAsync(CancellationToken cancellationToken)
        => MapDosing(await db.DosingStates.AsNoTracking().FirstOrDefaultAsync(item => item.Id == 1, cancellationToken));

    private async Task ExpireDuringDowntimeAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var overrides = await db.Overrides.Where(item => item.ClearedAt == null && item.ExpiresAt <= now).ToListAsync(cancellationToken);
        foreach (var item in overrides)
        {
            item.ClearedAt = now;
            item.EndReason = "expired_during_downtime";
            logger.LogInformation("Override {OverrideId} expired_during_downtime at {ExpiresUtc}.", item.Id, item.ExpiresAt);
        }

        var shots = await db.OneShots.Where(item => item.CancelledAt == null && item.EndsAt <= now).ToListAsync(cancellationToken);
        foreach (var shot in shots)
        {
            shot.CancelledAt = now;
            shot.EndReason = "expired_during_downtime";
            logger.LogInformation("One-shot {TimerId} expired_during_downtime at {EndsAt}.", shot.Id, shot.EndsAt);
        }
    }

    private async Task AbortOpenDosesAsync(string restartReason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = await db.Doses.Where(item => item.Status == "started").ToListAsync(cancellationToken);
        var cause = RestartRecovery.DoseAbortCause(restartReason);
        foreach (var dose in open)
        {
            dose.Status = "aborted";
            dose.EndedUtc = now;
            dose.AbortCause = cause;
            logger.LogInformation("Dose {DoseId} aborted ({Cause}). The remainder will not be delivered.", dose.DoseId, cause);
        }
    }

    private async Task LockDosingAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var doses = await db.Doses.ToListAsync(cancellationToken);
        var state = await db.DosingStates.FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
        if (state is null)
        {
            state = new DosingState { Id = 1 };
            db.DosingStates.Add(state);
        }

        state.Locked = true;
        state.LockReason = "restart_until_probes_valid";
        state.LockedUtc = now;
        state.StartedCount = doses.Count;
        state.CompletedCount = doses.Count(item => item.Status == "completed");
        state.AbortedCount = doses.Count(item => item.Status == "aborted");
    }

    private async Task ProjectDesiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var snapshot = await LoadSnapshotAsync(now, cancellationToken);
        var dirty = new List<string>();
        foreach (var device in snapshot.Devices)
        {
            foreach (var actuator in device.Actuators)
            {
                var online = device.Status != DeviceStatus.Offline;
                var input = new ActuatorControlInput(
                    new ActuatorSignal(actuator.Id, actuator.Kind, actuator.DeviceId, actuator.IsOn, actuator.TurnedOnAt, actuator.MaxRunSeconds, actuator.MaxRunLatched),
                    online,
                    snapshot.Local,
                    now,
                    snapshot.IsDay,
                    snapshot.Schedules,
                    snapshot.Cycles,
                    snapshot.Shots,
                    snapshot.Overrides,
                    snapshot.Rules,
                    snapshot.Interlocks,
                    snapshot.V2Timers);
                var decision = ControlDecisionEngine.Decide(input);
                var latch = actuator.Kind == ActuatorKind.Pump ? await PumpLatchReasonAsync(actuator, cancellationToken) : null;
                var plan = RestartRecovery.Plan(
                    clocks.IsTrusted,
                    actuator.Kind,
                    actuator.Continuous,
                    actuator.DesiredOn,
                    actuator.IsOn,
                    decision.DesiredOn,
                    ApiTextMaps.Camel(decision.Source),
                    decision.Reason,
                    EngineExpires(actuator, snapshot, decision.Source, now),
                    latch);
                if (RememberDesired(actuator, plan))
                {
                    dirty.Add(device.NodeId ?? device.Id.ToString());
                }
            }
        }

        foreach (var node in dirty.Distinct())
        {
            await BumpRevisionAsync("node:" + node, now, cancellationToken);
        }
    }

    private async Task<List<DesiredStateDto>> DesiredStatesAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var devices = await db.Devices.AsNoTracking().Include(device => device.Actuators).OrderBy(device => device.NodeId).ToListAsync(cancellationToken);
        var revisions = await db.StateRevisions.AsNoTracking().ToDictionaryAsync(item => item.Scope, item => item, cancellationToken);
        var latches = await LatchesAsync(cancellationToken);
        var trusted = clocks.IsTrusted;
        return devices.Where(device => device.Actuators.Count > 0).Select(device =>
        {
            var nodeId = device.NodeId ?? device.Id.ToString();
            revisions.TryGetValue("node:" + nodeId, out var revision);
            return new DesiredStateDto
            {
                NodeId = nodeId,
                Revision = revision?.Revision ?? 0,
                IssuedUtc = revision?.UpdatedUtc ?? now,
                TimeTrusted = trusted,
                ServerTimeUtc = now,
                Outputs = device.Actuators.OrderBy(actuator => actuator.RelayIndex).Select(actuator => new DesiredOutputDto
                {
                    ActuatorId = actuator.Id,
                    Actuator = ApiTextMaps.Camel(actuator.Kind),
                    State = actuator.DesiredOn == true ? "on" : "off",
                    Source = actuator.DesiredSource ?? "hold",
                    ExpiresUtc = trusted ? actuator.DesiredExpiresUtc : null,
                    EndsInS = trusted && actuator.DesiredExpiresUtc is DateTimeOffset ends && ends > now ? (int)Math.Ceiling((ends - now).TotalSeconds) : null,
                    MaxOnSeconds = actuator.MaxRunSeconds
                }).ToList(),
                Latches = latches.Where(latch => latch.NodeId == nodeId || latch.DeviceId == device.Id).ToList()
            };
        }).ToList();
    }

    private static bool RememberDesired(Actuator actuator, OutputPlan plan)
    {
        if (actuator.DesiredOn == plan.On && actuator.DesiredSource == plan.Source && actuator.DesiredReason == plan.Reason && actuator.DesiredExpiresUtc == plan.ExpiresUtc)
        {
            return false;
        }

        actuator.DesiredOn = plan.On;
        actuator.DesiredSource = plan.Source;
        actuator.DesiredReason = plan.Reason;
        actuator.DesiredExpiresUtc = plan.ExpiresUtc;
        return true;
    }

    private async Task BumpRevisionAsync(string scope, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await db.StateRevisions.FirstOrDefaultAsync(item => item.Scope == scope, cancellationToken);
        if (row is null)
        {
            db.StateRevisions.Add(new StateRevision { Scope = scope, Revision = 1, UpdatedUtc = now });
            return;
        }

        row.Revision++;
        row.UpdatedUtc = now;
    }

    private async Task TouchDesiredRevisionAsync(string nodeId, CancellationToken cancellationToken)
    {
        await BumpRevisionAsync("node:" + nodeId, time.GetUtcNow(), cancellationToken);
        await NextSnapshotAsync(cancellationToken);
    }

    private async Task NextSnapshotAsync(CancellationToken cancellationToken)
    {
        var runtime = await db.ServerRuntime.FirstOrDefaultAsync(item => item.Id == 1, cancellationToken);
        if (runtime is not null)
        {
            runtime.SnapshotSeq++;
        }
    }

    private static RestartEventDto MapRestart(RestartEvent row) => new()
    {
        Id = row.Id,
        Component = row.Component,
        ComponentId = row.ComponentId,
        Reason = row.Reason,
        BootId = row.BootId,
        PreviousBootId = row.PreviousBootId,
        DowntimeSeconds = row.DowntimeSeconds,
        CachedRevision = row.CachedRevision,
        CachedHash = row.CachedHash,
        OccurredUtc = row.OccurredUtc,
        RecordedUtc = row.RecordedUtc
    };

    private static DosingStateDto MapDosing(DosingState? state) => new()
    {
        Locked = state?.Locked ?? false,
        LockReason = state?.LockReason,
        StartedCount = state?.StartedCount ?? 0,
        CompletedCount = state?.CompletedCount ?? 0,
        AbortedCount = state?.AbortedCount ?? 0,
        LockedUtc = state?.LockedUtc,
        CalibrationPaused = state?.CalibrationPaused ?? false,
        CalibrationPauseReason = state?.CalibrationPauseReason,
        CalibrationPausedUtc = state?.CalibrationPausedUtc
    };
}
