using System.Security.Cryptography;
using System.Text.Json;
using Hydrotronics.Application.AirQuality;
using Hydrotronics.Application.Alerts;
using Hydrotronics.Application.Dashboard;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Control;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Metrics;
using Hydrotronics.Application.Restart;
using Hydrotronics.Application.Stages;
using Hydrotronics.Application.Status;
using Hydrotronics.Application.Trends;
using Hydrotronics.Application.Notifications;
using Hydrotronics.Application.Text;
using Hydrotronics.Application.Time;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Notifications;
using Hydrotronics.Infrastructure.Hosting;
using Hydrotronics.Infrastructure.Options;
using Hydrotronics.Infrastructure.Persistence;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hydrotronics.Infrastructure.Services;

public sealed partial class GrowService(
    HydrotronicsDbContext db,
    IDeviceGateway gateway,
    ILiveNotifier live,
    IOptions<HydrotronicsOptions> options,
    ServiceHealthTracker services,
    GrowSync gate,
    LoopCadence cadence,
    RelayCommandBackoff relayBackoff,
    LiveReadingStore liveReadings,
    TimeProvider time,
    IClockTrust clocks,
    ProcessBoot process,
    ISystemTimeService systemTime,
    AirQualitySmoothingService airQuality,
    ILogger<GrowService> logger,
    IV2TimerControlSource v2Timers,
    ReportRecorder reports,
    ReportsService reportQueries)
{
    private readonly ILiveNotifier _live = new GuardingLiveNotifier(live, logger);
    private readonly IV2TimerControlSource _v2Timers = v2Timers;
    private readonly ReportRecorder _reports = reports;
    private readonly ReportsService _reportQueries = reportQueries;
    private readonly HydrotronicsOptions _options = options.Value;
    private readonly LiveReadingStore _liveReadings = liveReadings;
    private readonly AirQualitySmoothingService _airQuality = airQuality;

    public async Task<DashboardDto> DashboardAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var settings = await SettingsAsync(cancellationToken);
        var local = GrowClock.Local(now, settings.TimeZoneId);
        var stage = await db.Stages.AsNoTracking().FirstOrDefaultAsync(item => item.Key == settings.ActiveStageKey, cancellationToken);
        var devices = await db.Devices.AsNoTracking().Include(device => device.Sensors).Include(device => device.Actuators).OrderBy(device => device.Name).ToListAsync(cancellationToken);
        var readings = await LatestReadingsAsync(now, cancellationToken);
        var parameters = await ParameterStatusAsync(settings, devices.SelectMany(device => device.Sensors).ToList(), readings, now, cancellationToken);
        var actuators = await ActuatorDtosAsync(now, local, cancellationToken);
        var alerts = await db.Alerts.AsNoTracking().Where(alert => alert.Active).OrderByDescending(alert => alert.CreatedAt).Take(50).ToListAsync(cancellationToken);
        var isDay = await IsDayAsync(local, settings, cancellationToken);
        var dto = new DashboardDto
        {
            GeneratedAt = now,
            ServerVersion = ServerVersion.Current,
            Mode = _options.Mode,
            ActiveStage = settings.ActiveStageKey,
            ActiveStageName = stage?.Name ?? settings.ActiveStageKey,
            StageShortName = HomePresentation.StageShortName(settings.ActiveStageKey),
            DayPhase = isDay ? "day" : "night",
            TargetStage = FixedTargets.StageKey,
            DailyStatusRule = DailyStrip.Rule,
            Devices = devices.Select(MapDevice).ToList(),
            Readings = readings.Select(MapReading).ToList(),
            Parameters = parameters,
            Actuators = actuators,
            ActiveAlerts = alerts.Select(alert => MapAlert(alert, now)).ToList()
        };
        await FillHomeAsync(dto, devices, readings, settings, isDay, now, cancellationToken);
        dto.Time = await systemTime.GetAsync(cancellationToken);
        return dto;
    }

    public async Task<List<ReadingDto>> CurrentAsync(CancellationToken cancellationToken)
        => (await LatestReadingsAsync(time.GetUtcNow(), cancellationToken)).Select(MapReading).ToList();

    public async Task<HistoryDto> HistoryAsync(string? metricText, DateTimeOffset? from, DateTimeOffset? to, string? bucket, Guid? deviceId, string? range, string? day, CancellationToken cancellationToken)
    {
        if (!SensorMetricParser.TryParse(metricText, out var metric))
        {
            throw new AppValidationException($"Unknown metric '{metricText}'.");
        }

        var now = time.GetUtcNow();
        var settings = await SettingsAsync(cancellationToken);
        var zone = GrowClock.Zone(settings.TimeZoneId);
        var (start, end, normalizedRange, dayMode) = HistoryWindow.Resolve(now, zone, from, to, range, day);
        var installed = await MetricInstalledAsync(metric, cancellationToken);
        var normalized = string.Equals(bucket, "raw", StringComparison.OrdinalIgnoreCase) ? "raw" : bucket is not null && bucket.Equals("day", StringComparison.OrdinalIgnoreCase) ? "day" : "hour";
        var dto = new HistoryDto
        {
            Metric = SensorMetricParser.Canonical(metric),
            Bucket = normalized,
            SensorInstalled = installed,
            From = start,
            To = end,
            Range = normalizedRange,
            Day = dayMode
        };
        if (normalized == "raw")
        {
            var rows = db.Readings.AsNoTracking().Where(reading => reading.Metric == metric && reading.RecordedAt >= start && reading.RecordedAt <= end && reading.Quality != ReadingQuality.SensorFault);
            if (deviceId is Guid id)
            {
                rows = rows.Where(reading => reading.DeviceId == id);
            }

            dto.Points = await rows.OrderBy(reading => reading.RecordedAt).Take(5000).Select(reading => new HistoryPointDto
            {
                Time = reading.RecordedAt,
                Value = reading.Value
            }).ToListAsync(cancellationToken);
            await FinishHistoryAsync(dto, metric, settings, zone, now, deviceId, cancellationToken);
            return dto;
        }

        if (normalized == "day")
        {
            dto.Points = await DailyPointsAsync(metric, start, end, deviceId, zone, cancellationToken);
            await FinishHistoryAsync(dto, metric, settings, zone, now, deviceId, cancellationToken);
            return dto;
        }

        var hours = db.HourlyAggregates.AsNoTracking().Where(row => row.Metric == metric && row.HourStart >= start && row.HourStart <= end);
        if (deviceId is Guid device)
        {
            hours = hours.Where(row => row.DeviceId == device);
        }

        dto.Points = await hours.OrderBy(row => row.HourStart).Select(row => new HistoryPointDto
        {
            Time = row.HourStart,
            Min = row.Min,
            Max = row.Max,
            Average = row.Average,
            SampleCount = row.SampleCount
        }).ToListAsync(cancellationToken);
        await FinishHistoryAsync(dto, metric, settings, zone, now, deviceId, cancellationToken);
        return dto;
    }

    public async Task<List<DeviceDto>> DevicesAsync(CancellationToken cancellationToken)
        => (await db.Devices.AsNoTracking().OrderBy(device => device.Name).ToListAsync(cancellationToken)).Select(MapDevice).ToList();

    public async Task<DeviceDto> DeviceAsync(Guid id, CancellationToken cancellationToken)
        => MapDevice(await FindDeviceAsync(id, cancellationToken));

    public async Task<CreatedDeviceDto> CreateDeviceAsync(CreateDeviceRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Host))
        {
            throw new AppValidationException("Device name and host are required.");
        }

        var now = time.GetUtcNow();
        var role = ApiTextMaps.ParseRole(request.Role);
        var device = new Device
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            Role = role,
            Host = DeviceHost.Normalize(request.Host),
            MacAddress = request.Mac,
            FirmwareVersion = request.FirmwareVersion,
            CapabilitiesJson = JsonSerializer.Serialize(request.Capabilities ?? []),
            Status = DeviceStatus.Unknown,
            NodeId = NodeIds.Next(await db.Devices.Select(item => item.NodeId).ToListAsync(cancellationToken), role),
            DeviceKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            CreatedAt = now,
            UpdatedAt = now
        };
        AddCapabilities(device, request.Capabilities);
        db.Devices.Add(device);
        await db.SaveChangesAsync(cancellationToken);
        return new CreatedDeviceDto { Device = MapDevice(device), DeviceKey = device.DeviceKey };
    }

    public async Task<DeviceDto> UpdateDeviceAsync(Guid id, UpdateDeviceRequest request, CancellationToken cancellationToken)
    {
        var device = await FindDeviceAsync(id, cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            device.Name = request.Name.Trim();
        }

        if (!string.IsNullOrWhiteSpace(request.Host))
        {
            device.Host = DeviceHost.Normalize(request.Host);
        }

        if (request.FirmwareVersion is not null)
        {
            device.FirmwareVersion = request.FirmwareVersion;
        }

        if (request.ConfigJson is not null)
        {
            device.ConfigJson = request.ConfigJson;
        }

        device.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        var dto = MapDevice(device);
        await _live.DeviceAsync(dto, cancellationToken);
        return dto;
    }

    public async Task<DeviceHealthDto> HealthAsync(Guid id, CancellationToken cancellationToken)
    {
        var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Device not found.");
        var now = time.GetUtcNow();
        return new DeviceHealthDto
        {
            Id = device.Id,
            Status = ApiTextMaps.Camel(device.Status),
            LastSeenAt = device.LastSeenAt,
            AgeSeconds = device.LastSeenAt is DateTimeOffset seen ? (now - seen).TotalSeconds : null,
            FirmwareVersion = device.FirmwareVersion,
            WifiSignalDbm = device.WifiSignalDbm,
            UptimeSeconds = device.UptimeSeconds,
            Online = device.Status == DeviceStatus.Online
        };
    }

    public async Task<DeviceHealthDto> HeartbeatAsync(Guid id, HeartbeatPayload payload, CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        var device = await FindDeviceAsync(id, cancellationToken);
        var now = time.GetUtcNow();
        ApplyPresence(device, payload.Firmware, payload.Mac, payload.UptimeSec, payload.Rssi, payload.Ip, now);
        await _reports.RecordRssiAsync(device, payload.Rssi, now, cancellationToken);
        await ClearAlertAsync($"device:{device.Id}:offline", now, cancellationToken);
        List<Actuator> drifted = [];
        if (payload.Relays is { Count: > 0 })
        {
            await db.Entry(device).Collection(item => item.Actuators).LoadAsync(cancellationToken);
            drifted = await ApplyReportedRelaysAsync(device, payload.Relays.Select(item => item.ToWire()).ToList(), now, cancellationToken);
        }

        await SaveControlAsync(cancellationToken);
        await _live.DeviceAsync(MapDevice(device), cancellationToken);
        foreach (var actuator in drifted)
        {
            await _live.ActuatorAsync(await MapLiveActuatorAsync(actuator, now, null, cancellationToken), cancellationToken);
        }

        return await HealthAsync(id, cancellationToken);
    }

    public async Task PushReadingsAsync(Guid id, IReadOnlyList<WireReading>? readings, CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        var device = await db.Devices.Include(item => item.Sensors).FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Device not found.");
        var now = time.GetUtcNow();
        ApplyPresence(device, device.FirmwareVersion, device.MacAddress, device.UptimeSeconds, device.WifiSignalDbm, device.ReportedIp, now);
        var ingested = await IngestAsync(device, readings ?? [], ReadingSource.Push, now, cancellationToken);
        await SaveControlAsync(cancellationToken);
        if (ingested.Changed.Count > 0)
        {
            await _live.ReadingsAsync(ingested.Changed.Select(MapReading).ToList(), cancellationToken);
        }
    }

    public async Task<List<ActuatorDto>> ActuatorsAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var settings = await SettingsAsync(cancellationToken);
        return await ActuatorDtosAsync(now, GrowClock.Local(now, settings.TimeZoneId), cancellationToken);
    }

    public async Task<TimerDto> CommandAsync(Guid actuatorId, CommandRequest request, CancellationToken cancellationToken)
    {
        if (request.DurationSeconds is not int duration || duration is < 1 or > 86400)
        {
            throw new AppValidationException("Duration must be between 1 second and 24 hours.");
        }

        using var _ = await gate.LockAsync(cancellationToken);
        var actuator = await db.Actuators.Include(item => item.Device).FirstOrDefaultAsync(item => item.Id == actuatorId, cancellationToken) ?? throw new NotFoundException("Actuator not found.");
        if (request.On && await InterlockBlocksAsync(actuator, cancellationToken))
        {
            throw new ConflictException("A safety interlock is blocking this actuator.");
        }

        var now = time.GetUtcNow();
        await CancelActiveShotsAsync(actuatorId, now, cancellationToken);
        var shot = new OneShotTimer
        {
            Id = Guid.NewGuid(),
            ActuatorId = actuatorId,
            DesiredOn = request.On,
            EndsAt = now.AddSeconds(duration),
            CreatedAt = now,
            Reason = request.Reason
        };
        db.OneShots.Add(shot);
        await db.SaveChangesAsync(cancellationToken);
        await EvaluateControlAsync(false, actuatorId, cancellationToken);
        await PublishTimersAsync(cancellationToken);
        return MapShot(shot, actuator.Name, now);
    }

    public async Task<TimerDto> OverrideAsync(Guid actuatorId, CommandRequest request, CancellationToken cancellationToken)
    {
        if (!request.UntilAuto && request.DurationSeconds is < 1 or > 86400)
        {
            throw new AppValidationException("Duration must be between 1 second and 24 hours, or omit it for 30 minutes. Set untilAuto to leave the override on.");
        }

        using var _ = await gate.LockAsync(cancellationToken);
        var actuator = await db.Actuators.FirstOrDefaultAsync(item => item.Id == actuatorId, cancellationToken) ?? throw new NotFoundException("Actuator not found.");
        if (request.On && await InterlockBlocksAsync(actuator, cancellationToken))
        {
            throw new ConflictException("A safety interlock is blocking this actuator.");
        }

        var now = time.GetUtcNow();
        DateTimeOffset? expires = request.UntilAuto ? null : now.AddSeconds(request.DurationSeconds ?? 1800);

        var active = await db.Overrides.Where(item => item.ActuatorId == actuatorId && item.ClearedAt == null && (item.ExpiresAt == null || item.ExpiresAt > now)).ToListAsync(cancellationToken);
        foreach (var item in active)
        {
            item.ClearedAt = now;
            item.EndReason = "cancelled";
        }

        var created = new ManualOverride
        {
            Id = Guid.NewGuid(),
            ActuatorId = actuatorId,
            ForcedOn = request.On,
            ExpiresAt = expires,
            CreatedAt = now,
            Reason = request.Reason
        };
        db.Overrides.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(DeviceHttpClients.OverrideBudget);
        try
        {
            await EvaluateControlAsync(false, actuatorId, budget.Token);
            await PublishTimersAsync(budget.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BadGatewayException($"Could not command {actuator.Name}: Relay command timed out.");
        }

        await ThrowIfRelayCommandFailedAsync(actuator, now, cancellationToken);
        return MapOverride(created, actuator.Name, now);
    }

    public async Task ClearOverrideAsync(Guid actuatorId, CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        if (!await db.Actuators.AnyAsync(item => item.Id == actuatorId, cancellationToken))
        {
            throw new NotFoundException("Actuator not found.");
        }

        var now = time.GetUtcNow();
        var active = await db.Overrides.Where(item => item.ActuatorId == actuatorId && item.ClearedAt == null && (item.ExpiresAt == null || item.ExpiresAt > now)).ToListAsync(cancellationToken);
        if (active.Count == 0)
        {
            throw new ConflictException("No active manual override.");
        }

        foreach (var item in active)
        {
            item.ClearedAt = now;
            item.EndReason = "cancelled";
        }

        await db.SaveChangesAsync(cancellationToken);
        await EvaluateControlAsync(false, actuatorId, cancellationToken);
        await PublishTimersAsync(cancellationToken);
    }

    public async Task<List<TimerDto>> TimersAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var settings = await SettingsAsync(cancellationToken);
        return await TimerDtosAsync(now, GrowClock.Local(now, settings.TimeZoneId), settings, cancellationToken);
    }

    public async Task<TimerDto> ExtendAsync(Guid actuatorId, int additionalSeconds, CancellationToken cancellationToken)
    {
        if (additionalSeconds is < 1 or > 86400)
        {
            throw new AppValidationException("Additional time must be between 1 second and 24 hours.");
        }

        using var _ = await gate.LockAsync(cancellationToken);
        var now = time.GetUtcNow();
        var shot = await ActiveShotAsync(actuatorId, now, cancellationToken) ?? throw new ConflictException("No active one-shot timer.");
        shot.EndsAt = TimerMath.Extend(shot.EndsAt, TimeSpan.FromSeconds(additionalSeconds));
        await db.SaveChangesAsync(cancellationToken);
        await EvaluateControlAsync(false, actuatorId, cancellationToken);
        await PublishTimersAsync(cancellationToken);
        var name = await db.Actuators.Where(item => item.Id == actuatorId).Select(item => item.Name).FirstAsync(cancellationToken);
        return MapShot(shot, name, time.GetUtcNow());
    }

    public async Task CancelTimerAsync(Guid actuatorId, CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        var now = time.GetUtcNow();
        var shot = await ActiveShotAsync(actuatorId, now, cancellationToken) ?? throw new ConflictException("No active one-shot timer.");
        shot.CancelledAt = now;
        shot.EndReason = "cancelled";
        await db.SaveChangesAsync(cancellationToken);
        await EvaluateControlAsync(false, actuatorId, cancellationToken);
        await PublishTimersAsync(cancellationToken);
    }

    public async Task<List<ScheduleDto>> SchedulesAsync(CancellationToken cancellationToken)
        => (await db.Schedules.AsNoTracking().OrderBy(item => item.Name).ToListAsync(cancellationToken)).Select(MapSchedule).ToList();

    public async Task<ScheduleDto> CreateScheduleAsync(ScheduleWriteRequest request, CancellationToken cancellationToken)
    {
        await RequireActuatorAsync(request.ActuatorId, cancellationToken);
        var schedule = new Schedule { Id = Guid.NewGuid() };
        ApplySchedule(schedule, request);
        db.Schedules.Add(schedule);
        await db.SaveChangesAsync(cancellationToken);
        return MapSchedule(schedule);
    }

    public async Task<ScheduleDto> UpdateScheduleAsync(Guid id, ScheduleWriteRequest request, CancellationToken cancellationToken)
    {
        var schedule = await db.Schedules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Schedule not found.");
        await RequireActuatorAsync(request.ActuatorId, cancellationToken);
        ApplySchedule(schedule, request);
        await db.SaveChangesAsync(cancellationToken);
        return MapSchedule(schedule);
    }

    public async Task DeleteScheduleAsync(Guid id, CancellationToken cancellationToken)
    {
        var schedule = await db.Schedules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Schedule not found.");
        db.Schedules.Remove(schedule);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<CycleDto>> CyclesAsync(CancellationToken cancellationToken)
    {
        var cycles = await db.Cycles.AsNoTracking().OrderBy(item => item.Name).ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var settings = await SettingsAsync(cancellationToken);
        var local = GrowClock.Local(now, settings.TimeZoneId);
        var signals = await CycleSignalsAsync(settings, local, cancellationToken);
        return cycles.Select(cycle => MapCycle(cycle, signals, local, now)).ToList();
    }

    public async Task<CycleDto> CreateCycleAsync(CycleWriteRequest request, CancellationToken cancellationToken)
    {
        await RequireActuatorAsync(request.ActuatorId, cancellationToken);
        var cycle = new CycleTimer { Id = Guid.NewGuid(), AnchorUtc = time.GetUtcNow() };
        ApplyCycle(cycle, request);
        db.Cycles.Add(cycle);
        await db.SaveChangesAsync(cancellationToken);
        return MapCycle(cycle, [], GrowClock.Local(time.GetUtcNow(), "UTC"), time.GetUtcNow());
    }

    public async Task<CycleDto> UpdateCycleAsync(Guid id, CycleWriteRequest request, CancellationToken cancellationToken)
    {
        var cycle = await db.Cycles.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Cycle not found.");
        await RequireActuatorAsync(request.ActuatorId, cancellationToken);
        ApplyCycle(cycle, request);
        await db.SaveChangesAsync(cancellationToken);
        return MapCycle(cycle, [], GrowClock.Local(time.GetUtcNow(), "UTC"), time.GetUtcNow());
    }

    public async Task DeleteCycleAsync(Guid id, CancellationToken cancellationToken)
    {
        var cycle = await db.Cycles.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Cycle not found.");
        db.Cycles.Remove(cycle);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<RuleDto>> RulesAsync(CancellationToken cancellationToken)
    {
        var rules = await db.Rules.AsNoTracking().OrderBy(item => item.Name).ToListAsync(cancellationToken);
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        return rules.Select(rule => MapRule(rule, ResolveThreshold(rule.Anchor, rule.ThresholdParameterKey, rule.AbsoluteThreshold, setpoints))).ToList();
    }

    public async Task<RuleDto> CreateRuleAsync(RuleWriteRequest request, CancellationToken cancellationToken)
    {
        await RequireActuatorAsync(request.TargetActuatorId, cancellationToken);
        var rule = new AutomationRule { Id = Guid.NewGuid() };
        ApplyRule(rule, request);
        db.Rules.Add(rule);
        await db.SaveChangesAsync(cancellationToken);
        return MapRule(rule, rule.AbsoluteThreshold);
    }

    public async Task<RuleDto> UpdateRuleAsync(Guid id, RuleWriteRequest request, CancellationToken cancellationToken)
    {
        var rule = await db.Rules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Rule not found.");
        await RequireActuatorAsync(request.TargetActuatorId, cancellationToken);
        ApplyRule(rule, request);
        await db.SaveChangesAsync(cancellationToken);
        return MapRule(rule, rule.AbsoluteThreshold);
    }

    public async Task DeleteRuleAsync(Guid id, CancellationToken cancellationToken)
    {
        var rule = await db.Rules.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Rule not found.");
        db.Rules.Remove(rule);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<InterlockDto>> InterlocksAsync(CancellationToken cancellationToken)
        => (await db.Interlocks.AsNoTracking().OrderByDescending(item => item.Priority).ToListAsync(cancellationToken)).Select(MapInterlock).ToList();

    public async Task<InterlockDto> CreateInterlockAsync(InterlockWriteRequest request, CancellationToken cancellationToken)
    {
        var interlock = new SafetyInterlock { Id = Guid.NewGuid() };
        ApplyInterlock(interlock, request);
        db.Interlocks.Add(interlock);
        await db.SaveChangesAsync(cancellationToken);
        return MapInterlock(interlock);
    }

    public async Task<InterlockDto> UpdateInterlockAsync(Guid id, InterlockWriteRequest request, CancellationToken cancellationToken)
    {
        var interlock = await db.Interlocks.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Interlock not found.");
        ApplyInterlock(interlock, request);
        await db.SaveChangesAsync(cancellationToken);
        return MapInterlock(interlock);
    }

    public async Task DeleteInterlockAsync(Guid id, CancellationToken cancellationToken)
    {
        var interlock = await db.Interlocks.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Interlock not found.");
        db.Interlocks.Remove(interlock);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<StageSummaryDto>> StagesAsync(CancellationToken cancellationToken)
    {
        var settings = await SettingsAsync(cancellationToken);
        return await db.Stages.AsNoTracking().Where(stage => stage.IsGrowthStage).OrderBy(stage => stage.SortOrder).Select(stage => new StageSummaryDto
        {
            Key = stage.Key,
            Name = stage.Name,
            Description = stage.Description,
            Active = stage.Key == settings.ActiveStageKey
        }).ToListAsync(cancellationToken);
    }

    public async Task<ActiveStageDto> ActiveStageAsync(CancellationToken cancellationToken)
    {
        var settings = await SettingsAsync(cancellationToken);
        var stage = await db.Stages.AsNoTracking().FirstOrDefaultAsync(item => item.Key == settings.ActiveStageKey, cancellationToken);
        return new ActiveStageDto
        {
            StageKey = settings.ActiveStageKey,
            Name = stage?.Name ?? settings.ActiveStageKey,
            CultivarType = ApiTextMaps.Camel(settings.CultivarType),
            TimeZoneId = settings.TimeZoneId,
            PhotoperiodStart = settings.PhotoperiodStart.ToString("HH:mm")
        };
    }

    public async Task<ActiveStageDto> SetActiveStageAsync(SetActiveStageRequest request, CancellationToken cancellationToken)
    {
        var stage = await db.Stages.FirstOrDefaultAsync(item => item.Key == request.StageKey, cancellationToken) ?? throw new NotFoundException("Stage not found.");
        if (!stage.IsGrowthStage)
        {
            throw new AppValidationException("That profile is not a selectable growth stage.");
        }

        var settings = await SettingsAsync(cancellationToken);
        settings.ActiveStageKey = stage.Key;
        if (!string.IsNullOrWhiteSpace(request.CultivarType))
        {
            settings.CultivarType = ApiTextMaps.ParseEnum<CultivarType>(request.CultivarType, "cultivar");
        }

        await db.SaveChangesAsync(cancellationToken);
        await _reportQueries.RecordStageChangeAsync(stage.Key, time.GetUtcNow(), null, updateActive: false, cancellationToken);
        return await ActiveStageAsync(cancellationToken);
    }

    public async Task<StageDetailDto> StageAsync(string key, CancellationToken cancellationToken)
    {
        var stage = await db.Stages.AsNoTracking().Include(item => item.Setpoints).FirstOrDefaultAsync(item => item.Key == key, cancellationToken) ?? throw new NotFoundException("Stage not found.");
        var installed = await InstalledMetricsAsync(cancellationToken);
        return new StageDetailDto
        {
            Key = stage.Key,
            Name = stage.Name,
            ShortName = HomePresentation.StageShortName(stage.Key),
            Description = stage.Description,
            Setpoints = stage.Setpoints.OrderBy(item => item.ParameterKey).Select(item => MapSetpoint(item, installed)).ToList()
        };
    }

    public Task<AlertPageDto> AlertsAsync(bool activeOnly, string? status, string? category, string? severity, string? sort, int page, int pageSize, CancellationToken cancellationToken)
        => QueryAlertsAsync(activeOnly, status, category, severity, sort, page, pageSize, cancellationToken);

    public async Task<AlertDto> AcknowledgeAsync(long id, CancellationToken cancellationToken)
    {
        var alert = await db.Alerts.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Alert not found.");
        alert.AcknowledgedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        var dto = MapAlert(alert);
        await _live.AlertAsync(dto, cancellationToken);
        return dto;
    }

    public DiscoveryDto Discovery(DiscoveryInbox inbox) => inbox.Snapshot();

    public void Discover(DiscoveryInbox inbox)
        => inbox.Note("manual", "Discovery scan requested. mDNS is not implemented; this records the request only.");

    private async Task<bool> MetricInstalledAsync(SensorMetric metric, CancellationToken cancellationToken)
    {
        if (metric == SensorMetric.Vpd)
        {
            var metrics = await InstalledMetricsAsync(cancellationToken);
            return metrics.Contains(SensorMetric.Temperature) && metrics.Contains(SensorMetric.Humidity);
        }

        return await db.Sensors.AnyAsync(sensor => sensor.Enabled && sensor.Installed && sensor.Metric == metric, cancellationToken);
    }

    private async Task<HashSet<SensorMetric>> InstalledMetricsAsync(CancellationToken cancellationToken)
        => (await db.Sensors.AsNoTracking().Where(sensor => sensor.Enabled && sensor.Installed).Select(sensor => sensor.Metric).ToListAsync(cancellationToken)).ToHashSet();

    private async Task<Device> FindDeviceAsync(Guid id, CancellationToken cancellationToken)
        => await db.Devices.FirstOrDefaultAsync(device => device.Id == id, cancellationToken) ?? throw new NotFoundException("Device not found.");

    private async Task RequireActuatorAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await db.Actuators.AnyAsync(actuator => actuator.Id == id, cancellationToken))
        {
            throw new NotFoundException("Actuator not found.");
        }
    }

    private async Task<GrowSettings> SettingsAsync(CancellationToken cancellationToken)
        => await db.Settings.FirstAsync(cancellationToken);

    private async Task<OneShotTimer?> ActiveShotAsync(Guid actuatorId, DateTimeOffset now, CancellationToken cancellationToken)
        => await db.OneShots.Where(shot => shot.ActuatorId == actuatorId && shot.CancelledAt == null && shot.EndsAt > now)
            .OrderByDescending(shot => shot.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task CancelActiveShotsAsync(Guid actuatorId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var active = await db.OneShots.Where(shot => shot.ActuatorId == actuatorId && shot.CancelledAt == null && shot.EndsAt > now).ToListAsync(cancellationToken);
        foreach (var shot in active)
        {
            shot.CancelledAt = now;
            shot.EndReason = "cancelled";
        }
    }

    private static void ApplyPresence(Device device, string? firmware, string? mac, long? uptime, int? rssi, string? ip, DateTimeOffset now)
    {
        device.LastSeenAt = now;
        device.Status = DeviceStatus.Online;
        device.UpdatedAt = now;
        if (!string.IsNullOrWhiteSpace(firmware))
        {
            device.FirmwareVersion = firmware;
        }

        if (!string.IsNullOrWhiteSpace(mac))
        {
            device.MacAddress = mac;
        }

        if (uptime is not null)
        {
            device.UptimeSeconds = uptime;
        }

        if (rssi is not null)
        {
            device.WifiSignalDbm = rssi;
        }

        if (!string.IsNullOrWhiteSpace(ip))
        {
            device.ReportedIp = ip;
        }
    }

    private async Task ThrowIfRelayCommandFailedAsync(Actuator actuator, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var command = await db.Commands
            .Where(item => item.ActuatorId == actuator.Id && item.IssuedAt >= since)
            .OrderByDescending(item => item.IssuedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (command is { Succeeded: false })
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(item => item.Id == actuator.DeviceId, cancellationToken);
            throw new BadGatewayException(SafeRelayDetail(actuator.Name, command.Error, device?.DeviceKey));
        }
    }

    internal static string SafeRelayDetail(string actuatorName, string? error, string? deviceKey)
    {
        var detail = string.IsNullOrWhiteSpace(error) ? "Relay command failed." : error.Trim();
        if (!string.IsNullOrWhiteSpace(deviceKey))
        {
            detail = detail.Replace(deviceKey, "[redacted]", StringComparison.Ordinal);
        }

        return $"Could not command {actuatorName}: {detail}";
    }

    private static void AddCapabilities(Device device, IReadOnlyList<string>? capabilities)
    {
        foreach (var capability in capabilities ?? [])
        {
            if (SensorMetricParser.TryParse(capability, out var metric) && metric != SensorMetric.Vpd)
            {
                var air = metric == SensorMetric.AirQuality;
                device.Sensors.Add(new Sensor
                {
                    Id = Guid.NewGuid(),
                    Name = air ? "MQ135 air quality" : capability,
                    Metric = metric,
                    Unit = SensorMetricParser.Unit(metric),
                    Interface = metric is SensorMetric.Temperature or SensorMetric.Humidity
                        ? SensorInterface.Dht11
                        : air ? SensorInterface.Analog : SensorInterface.Unknown,
                    Driver = metric is SensorMetric.Temperature or SensorMetric.Humidity ? "DHT11" : air ? "MQ135" : null,
                    SensorId = NodeIds.SensorIdFor(metric, 0),
                    Enabled = true,
                    Installed = metric is SensorMetric.Temperature or SensorMetric.Humidity || air,
                    PhysicalMin = metric switch
                    {
                        SensorMetric.Temperature => 0,
                        SensorMetric.Humidity => 20,
                        SensorMetric.AirQuality => 0,
                        _ => null
                    },
                    PhysicalMax = metric switch
                    {
                        SensorMetric.Temperature => 50,
                        SensorMetric.Humidity => 80,
                        SensorMetric.AirQuality => 1023,
                        _ => null
                    }
                });
                continue;
            }

            if (ActuatorCapabilities.TryParse(capability, out var kind)
                && device.Actuators.All(actuator => actuator.Kind != kind))
            {
                device.Actuators.Add(new Actuator
                {
                    Id = Guid.NewGuid(),
                    Kind = kind,
                    Name = capability,
                    RelayIndex = ActuatorCapabilities.RelayIndex(kind),
                    MaxRunSeconds = kind == ActuatorKind.Pump ? 900 : null
                });
            }
        }
    }

    private static void ApplySchedule(Schedule schedule, ScheduleWriteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new AppValidationException("Schedule name is required.");
        }

        schedule.Name = request.Name.Trim();
        schedule.ActuatorId = request.ActuatorId;
        schedule.Enabled = request.Enabled;
        schedule.Days = ApiTextMaps.ParseDays(request.Days);
        schedule.StartLocal = ApiTextMaps.ParseTime(request.Start, "start");
        schedule.EndLocal = ApiTextMaps.ParseTime(request.End, "end");
        schedule.DesiredOn = request.DesiredOn;
        schedule.FollowsPhotoperiod = request.FollowsPhotoperiod;
    }

    private static void ApplyCycle(CycleTimer cycle, CycleWriteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new AppValidationException("Cycle name is required.");
        }

        if (request.OnSeconds < 1)
        {
            throw new AppValidationException("Cycle on-seconds must be at least 1.");
        }

        cycle.Name = request.Name.Trim();
        cycle.ActuatorId = request.ActuatorId;
        cycle.Enabled = request.Enabled;
        cycle.OnSeconds = request.OnSeconds;
        cycle.OffSeconds = Math.Max(0, request.OffSeconds);
        cycle.WindowStart = string.IsNullOrWhiteSpace(request.WindowStart) ? null : ApiTextMaps.ParseTime(request.WindowStart, "windowStart");
        cycle.WindowEnd = string.IsNullOrWhiteSpace(request.WindowEnd) ? null : ApiTextMaps.ParseTime(request.WindowEnd, "windowEnd");
        cycle.Days = ApiTextMaps.ParseDays(request.Days);
        cycle.FollowLightWindow = request.FollowLightWindow;
        cycle.LinkIrrigationCount = request.LinkIrrigationCount;
    }

    private static void ApplyRule(AutomationRule rule, RuleWriteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Metric))
        {
            throw new AppValidationException("Rule name and metric are required.");
        }

        if (!SensorMetricParser.TryParse(request.Metric, out var metric))
        {
            throw new AppValidationException($"Unknown metric '{request.Metric}'.");
        }

        rule.Name = request.Name.Trim();
        rule.Enabled = request.Enabled;
        rule.TargetActuatorId = request.TargetActuatorId;
        rule.Phase = ApiTextMaps.ParseEnum<DayPhase>(request.Phase, "phase");
        rule.Metric = metric;
        rule.SourceDeviceId = request.SourceDeviceId;
        rule.Operator = ApiTextMaps.ParseEnum<ComparisonOperator>(request.Operator, "operator");
        rule.Anchor = ApiTextMaps.ParseEnum<ThresholdAnchor>(request.Anchor, "anchor");
        rule.ThresholdParameterKey = request.ThresholdParameterKey;
        rule.AbsoluteThreshold = request.AbsoluteThreshold;
        rule.DesiredOn = request.DesiredOn;
    }

    private static void ApplyInterlock(SafetyInterlock interlock, InterlockWriteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new AppValidationException("Interlock name is required.");
        }

        interlock.Name = request.Name.Trim();
        interlock.Enabled = request.Enabled;
        interlock.Priority = request.Priority;
        interlock.Kind = ApiTextMaps.ParseEnum<InterlockKind>(request.Kind, "kind");
        interlock.DeviceId = request.DeviceId;
        interlock.TargetActuatorId = request.TargetActuatorId;
        interlock.TargetActuatorKind = string.IsNullOrWhiteSpace(request.TargetActuatorKind) ? null : ApiTextMaps.ParseEnum<ActuatorKind>(request.TargetActuatorKind, "actuator kind");
        interlock.Metric = string.IsNullOrWhiteSpace(request.Metric) ? null : SensorMetricParser.TryParse(request.Metric, out var metric) ? metric : throw new AppValidationException($"Unknown metric '{request.Metric}'.");
        interlock.Operator = string.IsNullOrWhiteSpace(request.Operator) ? null : ApiTextMaps.ParseEnum<ComparisonOperator>(request.Operator, "operator");
        interlock.Anchor = ApiTextMaps.ParseEnum<ThresholdAnchor>(request.Anchor, "anchor");
        interlock.ThresholdParameterKey = request.ThresholdParameterKey;
        interlock.Threshold = request.Threshold;
        interlock.MaxRunSeconds = request.MaxRunSeconds;
    }
}
