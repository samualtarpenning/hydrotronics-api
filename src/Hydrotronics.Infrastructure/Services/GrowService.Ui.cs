using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydrotronics.Application.Alerts;
using Hydrotronics.Application.Calibration;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Control;
using Hydrotronics.Application.Dashboard;
using Hydrotronics.Application.Exceptions;
using Hydrotronics.Application.Metrics;
using Hydrotronics.Application.Safety;
using Hydrotronics.Application.Stages;
using Hydrotronics.Application.Text;
using Hydrotronics.Application.Trends;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Hydrotronics.Infrastructure.Services;

public sealed partial class GrowService
{
    public async Task<List<MetricInventoryDto>> MetricsAsync(CancellationToken cancellationToken)
    {
        var sensors = await db.Sensors.AsNoTracking().Include(sensor => sensor.Device).ToListAsync(cancellationToken);
        var installed = sensors.Where(sensor => sensor.Enabled && sensor.Installed).Select(sensor => sensor.Metric).ToHashSet();
        return HomePresentation.InventoryOrder.Select(tile =>
        {
            var metric = HomePresentation.MetricOfTile(tile);
            var present = HomePresentation.Installed(tile, installed);
            var row = metric is SensorMetric measured
                ? sensors.Where(sensor => sensor.Metric == measured && sensor.Installed && sensor.Enabled).OrderByDescending(sensor => sensor.LastValidAt).FirstOrDefault()
                : null;
            var offline = row?.Device?.Status == DeviceStatus.Offline;
            return new MetricInventoryDto
            {
                Metric = tile,
                Installed = present,
                SensorId = row?.SensorId,
                NodeId = row?.Device?.NodeId,
                Unit = tile == "dli" ? "mol" : metric is SensorMetric known ? SensorMetricParser.Unit(known) : "",
                LastValidAt = row?.LastValidAt,
                State = !present ? "notInstalled" : offline ? "offline" : row?.ActiveFault is not null ? "fault" : row?.LastValidAt is null ? "noData" : "ok"
            };
        }).ToList();
    }

    public PhWizardDto CalibrationWizard() => PhWizard.Describe();

    public async Task<string> HistoryCsvAsync(string? metric, DateTimeOffset? from, DateTimeOffset? to, string? bucket, Guid? deviceId, string? range, string? day, CancellationToken cancellationToken)
    {
        var history = await HistoryAsync(metric, from, to, bucket, deviceId, range, day, cancellationToken);
        var csv = new StringBuilder();
        csv.AppendLine("time,value,min,max,average,sampleCount");
        foreach (var point in history.Points)
        {
            csv.Append(point.Time.ToString("O", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Value?.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Min?.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Max?.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Average?.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(point.SampleCount?.ToString(CultureInfo.InvariantCulture))
                .AppendLine();
        }

        return csv.ToString();
    }

    public async Task<List<ActuatorRunDto>> ActuatorHistoryAsync(Guid actuatorId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        var actuator = await db.Actuators.AsNoTracking().FirstOrDefaultAsync(item => item.Id == actuatorId, cancellationToken) ?? throw new NotFoundException("Actuator not found.");
        var now = time.GetUtcNow();
        var end = to ?? now;
        var start = from ?? end.AddHours(-24);
        return await RunsAsync(actuator, start, end, cancellationToken);
    }

    public async Task<StageDetailDto> SaveSetpointsAsync(string key, SaveSetpointsRequest request, CancellationToken cancellationToken)
    {
        var stage = await db.Stages.Include(item => item.Setpoints).FirstOrDefaultAsync(item => item.Key == key, cancellationToken) ?? throw new NotFoundException("Stage not found.");
        if (request.Setpoints.Count == 0)
        {
            throw new AppValidationException("At least one setpoint is required.");
        }

        foreach (var write in request.Setpoints)
        {
            var row = stage.Setpoints.FirstOrDefault(item => item.ParameterKey == write.Key) ?? throw new AppValidationException($"Setpoint '{write.Key}' was not found.");
            SetpointValidator.Validate(write.Key, write.Target, write.RangeLow, write.RangeHigh, write.WarnLow, write.WarnHigh, write.CritLow, write.CritHigh, write.Hysteresis, write.PersistenceSeconds, write.CriticalPersistenceSeconds);
            row.Target = write.Target;
            row.RangeLow = write.RangeLow;
            row.RangeHigh = write.RangeHigh;
            row.WarnLow = write.WarnLow;
            row.WarnHigh = write.WarnHigh;
            row.CritLow = write.CritLow;
            row.CritHigh = write.CritHigh;
            row.Hysteresis = write.Hysteresis;
            row.PersistenceSeconds = write.PersistenceSeconds;
            row.CriticalPersistenceSeconds = write.CriticalPersistenceSeconds;
            row.AlarmWhenWarning = AlertCopy.AlarmWhen(row.WarnLow, row.WarnHigh);
            row.AlarmWhenCritical = AlertCopy.AlarmWhen(row.CritLow, row.CritHigh);
            row.IsCustomized = true;
        }

        await db.SaveChangesAsync(cancellationToken);
        return await StageAsync(key, cancellationToken);
    }

    public async Task<StageDetailDto> RestoreDefaultsAsync(string key, CancellationToken cancellationToken)
    {
        var stage = await db.Stages.Include(item => item.Setpoints).FirstOrDefaultAsync(item => item.Key == key, cancellationToken) ?? throw new NotFoundException("Stage not found.");
        foreach (var row in stage.Setpoints)
        {
            row.IsCustomized = false;
        }

        await db.SaveChangesAsync(cancellationToken);
        await StageProfileImporter.RefreshAsync(db, time.GetUtcNow(), cancellationToken);
        return await StageAsync(key, cancellationToken);
    }

    public async Task<AcknowledgeAllDto> AcknowledgeAllAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var pending = await db.Alerts.Where(alert => alert.Active && alert.AcknowledgedAt == null).ToListAsync(cancellationToken);
        foreach (var alert in pending)
        {
            alert.AcknowledgedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var alert in pending)
        {
            await _live.AlertAsync(MapAlert(alert, now), cancellationToken);
        }

        return new AcknowledgeAllDto { Acknowledged = pending.Count };
    }

    public async Task<AlertDto> NoteAsync(long id, AlertNoteRequest request, CancellationToken cancellationToken)
    {
        var alert = await db.Alerts.FirstOrDefaultAsync(item => item.Id == id, cancellationToken) ?? throw new NotFoundException("Alert not found.");
        alert.Note = request.Note;
        if (!string.IsNullOrWhiteSpace(request.By))
        {
            alert.AcknowledgedBy = request.By.Trim();
        }

        await db.SaveChangesAsync(cancellationToken);
        var dto = MapAlert(alert, time.GetUtcNow());
        await _live.AlertAsync(dto, cancellationToken);
        return dto;
    }

    public async Task<List<SafetyLatchDto>> LatchesAsync(CancellationToken cancellationToken)
        => (await db.SafetyLatches.AsNoTracking().OrderBy(latch => latch.NodeId).ThenBy(latch => latch.CutoffId).ToListAsync(cancellationToken)).Select(MapLatch).ToList();

    public async Task<(int Status, object Body)> AcknowledgeLatchAsync(string nodeId, string cutoffId, LatchAckRequest request, CancellationToken cancellationToken)
    {
        var fingerprint = (request.By ?? "") + "\n" + (request.Note ?? "");
        var latch = await db.SafetyLatches.FirstOrDefaultAsync(item => item.NodeId == nodeId && item.CutoffId == cutoffId, cancellationToken);
        var deviceOffline = false;
        if (latch?.DeviceId is Guid deviceId)
        {
            var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(item => item.Id == deviceId, cancellationToken);
            deviceOffline = device?.Status == DeviceStatus.Offline;
        }

        var previousOutcome = latch?.State == LatchState.Cleared ? "cleared" : latch?.LastRefusalReason;
        var decision = LatchAck.Decide(
            latch is not null,
            latch is null ? "" : LatchName(latch.State),
            latch?.InputKnown ?? false,
            latch?.InputActive ?? false,
            deviceOffline,
            request.CommandId,
            latch?.AckCommandId,
            fingerprint,
            latch?.AckFingerprint,
            previousOutcome);
        if (decision.Outcome == LatchAckOutcome.MissingKey)
        {
            return (400, new { error = "missing_idempotency_key" });
        }

        if (decision.Outcome == LatchAckOutcome.NotFound || latch is null)
        {
            return (404, new { error = "not_found" });
        }

        if (decision.Replayed && decision.Outcome != LatchAckOutcome.KeyReuse && !string.IsNullOrWhiteSpace(latch.AckResponseJson))
        {
            return (latch.AckHttpStatus ?? 200, ReplayBody(latch.AckResponseJson));
        }

        var now = time.GetUtcNow();
        (int Status, object Body, string Outcome) result = decision.Outcome switch
        {
            LatchAckOutcome.KeyReuse => (409, new { error = "key_reuse", state = LatchName(latch.State) }, "key_reuse"),
            LatchAckOutcome.AlreadyCleared => (200, new { state = "cleared", replayed = true, nodeId, cutoffId, commandId = request.CommandId }, "cleared"),
            LatchAckOutcome.ClearInProgress => (409, new { error = "clear_in_progress", state = "clearing" }, "clear_in_progress"),
            LatchAckOutcome.InputUnknown => (409, new { error = "input_state_unknown", state = "tripped" }, "input_state_unknown"),
            LatchAckOutcome.InputTripped => (409, new { error = "input_tripped", state = "tripped", message = "The cutoff input is still active." }, "input_tripped"),
            _ => (200, new { commandId = request.CommandId, nodeId, cutoffId, state = "cleared", replayed = false }, "cleared")
        };

        if (decision.Outcome == LatchAckOutcome.Cleared)
        {
            latch.State = LatchState.Cleared;
            latch.ClearedUtc = now;
            latch.ClearSentUtc = null;
            latch.AckBy = request.By;
            latch.AckNote = request.Note;
            latch.AckUtc = now;
            latch.LastRefusalReason = null;
        }
        else if (decision.Outcome is LatchAckOutcome.InputTripped or LatchAckOutcome.InputUnknown)
        {
            latch.LastRefusalReason = result.Outcome;
            latch.State = LatchState.Tripped;
        }
        else if (decision.Outcome == LatchAckOutcome.ClearInProgress)
        {
            latch.LastRefusalReason = result.Outcome;
        }

        if (!decision.Replayed && decision.Outcome != LatchAckOutcome.KeyReuse)
        {
            latch.AckCommandId = request.CommandId;
            latch.AckFingerprint = fingerprint;
            latch.AckHttpStatus = result.Status;
            latch.AckResponseJson = JsonSerializer.Serialize(result.Body);
        }

        await TouchDesiredRevisionAsync(nodeId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await _live.LatchesAsync(await LatchesAsync(cancellationToken), cancellationToken);
        return (result.Status, result.Body);
    }

    private static Dictionary<string, object?> ReplayBody(string json)
    {
        using var document = JsonDocument.Parse(json);
        var replay = new Dictionary<string, object?>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            replay[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => property.Value.TryGetInt64(out var whole) ? whole : property.Value.GetDouble(),
                JsonValueKind.Null => null,
                _ => property.Value.GetRawText()
            };
        }

        replay["replayed"] = true;
        return replay;
    }

    public async Task<List<CalibrationDto>> CalibrationsAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Calibrations.AsNoTracking().Include(item => item.Sensor).ThenInclude(sensor => sensor!.Device).OrderByDescending(item => item.PerformedUtc).ToListAsync(cancellationToken);
        return rows.Select(item => MapCalibration(item, time.GetUtcNow())).ToList();
    }

    public async Task<List<CalibrationDto>> CalibrationsDueAsync(CancellationToken cancellationToken)
    {
        await SyncCalibrationAlarmsAsync(cancellationToken);
        var now = time.GetUtcNow();
        var horizon = now.AddDays(7);
        var rows = await db.Calibrations.AsNoTracking().Include(item => item.Sensor).ThenInclude(sensor => sensor!.Device).Where(item => item.NextDueUtc != null && item.NextDueUtc <= horizon).OrderBy(item => item.NextDueUtc).ToListAsync(cancellationToken);
        return rows.Select(item => MapCalibration(item, now)).ToList();
    }

    public async Task<List<CalibrationDto>> SensorCalibrationsAsync(string nodeId, string sensorId, CancellationToken cancellationToken)
    {
        var sensor = await FindSensorAsync(nodeId, sensorId, cancellationToken);
        var rows = await db.Calibrations.AsNoTracking().Include(item => item.Sensor).ThenInclude(item => item!.Device).Where(item => item.SensorId == sensor.Id).OrderByDescending(item => item.PerformedUtc).ToListAsync(cancellationToken);
        return rows.Select(item => MapCalibration(item, time.GetUtcNow())).ToList();
    }

    public async Task<CalibrationDto> RecordCalibrationAsync(string nodeId, string sensorId, CalibrationWriteRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Kind) || string.IsNullOrWhiteSpace(request.PerformedBy))
        {
            throw new AppValidationException("Calibration kind and performedBy are required.");
        }

        var sensor = await FindSensorAsync(nodeId, sensorId, cancellationToken);
        var row = new CalibrationRecord
        {
            Id = Guid.NewGuid(),
            SensorId = sensor.Id,
            Metric = sensor.Metric,
            Kind = request.Kind.Trim(),
            PerformedBy = request.PerformedBy.Trim(),
            PerformedUtc = request.PerformedUtc ?? time.GetUtcNow(),
            PointsJson = request.PointsJson,
            Result = string.IsNullOrWhiteSpace(request.Result) ? "applied" : request.Result.Trim(),
            NextDueUtc = request.NextDueUtc,
            Notes = request.Notes
        };
        db.Calibrations.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        await SyncCalibrationAlarmsAsync(cancellationToken);
        row.Sensor = sensor;
        return MapCalibration(row, time.GetUtcNow());
    }

    private async Task<Dictionary<string, List<DailyStatusDto>>> DailyStripsAsync(GrowSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var zone = GrowClock.Zone(settings.TimeZoneId);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var startLocal = today.AddDays(-(DailyStrip.Length - 1)).ToDateTime(TimeOnly.MinValue);
        var startUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        var readings = await db.Readings.AsNoTracking()
            .Where(item => item.RecordedAt >= startUtc && item.RecordedAt <= now && item.Quality != ReadingQuality.SensorFault)
            .Select(item => new { item.Metric, item.RecordedAt })
            .ToListAsync(cancellationToken);
        readings.AddRange(_liveReadings.SamplesSince(startUtc)
            .Where(item => item.RecordedAt <= now && item.Quality != ReadingQuality.SensorFault)
            .Select(item => new { item.Metric, item.RecordedAt }));
        var spans = await db.AlertSeveritySpans.AsNoTracking()
            .Where(span => span.ParameterKey != null && (span.Severity == AlertSeverity.Warning || span.Severity == AlertSeverity.Critical) && span.StartedAt <= now && (span.EndedAt == null || span.EndedAt > startUtc))
            .Select(span => new { span.AlertId, span.ParameterKey, span.Severity, span.StartedAt, span.EndedAt })
            .ToListAsync(cancellationToken);
        var covered = spans.Select(span => span.AlertId).ToHashSet();
        var alerts = await db.Alerts.AsNoTracking()
            .Where(item => item.ParameterKey != null && (item.Severity == AlertSeverity.Warning || item.Severity == AlertSeverity.Critical) && item.CreatedAt <= now && (item.ClearedAt == null || item.ClearedAt > startUtc))
            .Select(item => new { item.Id, item.ParameterKey, item.Severity, item.CreatedAt, item.ClearedAt, item.Active })
            .ToListAsync(cancellationToken);
        var buckets = HomePresentation.InventoryOrder.ToDictionary(tile => tile, _ => (Readings: new HashSet<DateOnly>(), Warning: new HashSet<DateOnly>(), Critical: new HashSet<DateOnly>()), StringComparer.Ordinal);
        foreach (var reading in readings)
        {
            var tile = SensorMetricParser.Canonical(reading.Metric);
            if (!buckets.TryGetValue(tile, out var bucket))
            {
                continue;
            }

            bucket.Readings.Add(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(reading.RecordedAt, zone).DateTime));
        }

        foreach (var span in spans)
        {
            MarkAlarmDays(buckets, zone, today, span.ParameterKey, span.Severity, span.StartedAt, span.EndedAt);
        }

        foreach (var alert in alerts.Where(item => !covered.Contains(item.Id)))
        {
            var ended = alert.ClearedAt ?? (alert.Active ? null : alert.CreatedAt);
            MarkAlarmDays(buckets, zone, today, alert.ParameterKey, alert.Severity, alert.CreatedAt, ended);
        }

        return buckets.ToDictionary(pair => pair.Key, pair => DailyStrip.Build(today, pair.Value.Readings, pair.Value.Warning, pair.Value.Critical), StringComparer.Ordinal);
    }

    private static void MarkAlarmDays(
        Dictionary<string, (HashSet<DateOnly> Readings, HashSet<DateOnly> Warning, HashSet<DateOnly> Critical)> buckets,
        TimeZoneInfo zone,
        DateOnly today,
        string? parameterKey,
        AlertSeverity severity,
        DateTimeOffset started,
        DateTimeOffset? ended)
    {
        if (parameterKey is null)
        {
            return;
        }

        var tile = parameterKey == "dli_mol"
            ? "dli"
            : ParameterSensors.PrimaryMetric(parameterKey) is SensorMetric measured ? SensorMetricParser.Canonical(measured) : null;
        if (tile is null || !buckets.TryGetValue(tile, out var bucket))
        {
            return;
        }

        for (var offset = 0; offset < DailyStrip.Length; offset++)
        {
            var date = today.AddDays(-offset);
            var dayStart = LocalUtc(date.ToDateTime(TimeOnly.MinValue), zone);
            if (!DailyStrip.Overlaps(started, ended, dayStart, dayStart.AddDays(1)))
            {
                continue;
            }

            if (severity == AlertSeverity.Critical)
            {
                bucket.Critical.Add(date);
            }
            else
            {
                bucket.Warning.Add(date);
            }
        }
    }

    private async Task FillHomeAsync(DashboardDto dto, List<Device> devices, List<SensorReading> readings, GrowSettings settings, bool isDay, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        var strips = await DailyStripsAsync(settings, now, cancellationToken);
        var installed = devices.SelectMany(device => device.Sensors).Where(sensor => sensor.Enabled && sensor.Installed).Select(sensor => sensor.Metric).ToHashSet();
        var metrics = new List<DashboardMetricDto>();
        foreach (var tile in HomePresentation.InventoryOrder)
        {
            var metric = HomePresentation.MetricOfTile(tile);
            var present = HomePresentation.Installed(tile, installed);
            var (dayKey, nightKey, alwaysKey) = HomePresentation.ParameterKeys(tile);
            var parameterKey = alwaysKey ?? (isDay ? dayKey : nightKey);
            var lightsOnKey = dayKey ?? alwaysKey;
            setpoints.TryGetValue(parameterKey ?? "", out var bounds);
            setpoints.TryGetValue(lightsOnKey ?? "", out var lightsOn);
            var reading = metric is SensorMetric measured
                ? readings.Where(item => item.Metric == measured).OrderByDescending(item => item.RecordedAt).FirstOrDefault()
                : null;
            var sensor = metric is SensorMetric measuredMetric
                ? devices.SelectMany(device => device.Sensors).FirstOrDefault(item => item.Metric == measuredMetric && item.Installed && item.Enabled)
                : null;
            var device = sensor is null ? null : devices.FirstOrDefault(item => item.Id == sensor.DeviceId);
            var faulted = reading?.Quality == ReadingQuality.SensorFault || !string.IsNullOrEmpty(sensor?.ActiveFault);
            var sample = new HomeMetricReading(reading?.Value, faulted, device?.Status == DeviceStatus.Offline, reading?.RecordedAt);
            var band = bounds is null ? null : new HomeMetricBounds(bounds.Target, bounds.RangeLow, bounds.RangeHigh, bounds.WarnLow, bounds.WarnHigh, bounds.CritLow, bounds.CritHigh);
            var evaluation = HomePresentation.Evaluate(present, present ? sample : null, band);
            var unit = tile == "dli" ? "mol" : metric is SensorMetric known ? SensorMetricParser.Unit(known) : "";
            metrics.Add(new DashboardMetricDto
            {
                Metric = tile,
                Installed = present,
                Value = present && !faulted ? reading?.Value : null,
                Unit = unit,
                DisplayUnit = unit,
                Status = evaluation.Status,
                Direction = evaluation.Direction,
                Target = bounds?.Target,
                RangeLow = bounds?.RangeLow,
                RangeHigh = bounds?.RangeHigh,
                WarnLow = bounds?.WarnLow,
                WarnHigh = bounds?.WarnHigh,
                CritLow = bounds?.CritLow,
                CritHigh = bounds?.CritHigh,
                BandPosition = evaluation.BandPosition,
                ParameterKey = parameterKey,
                LightsOnParameterKey = lightsOnKey,
                LightsOnTarget = lightsOn?.Target,
                LightsOnRangeLow = lightsOn?.RangeLow,
                LightsOnRangeHigh = lightsOn?.RangeHigh,
                RecordedAt = reading?.RecordedAt,
                Days = strips[tile]
            });
        }

        dto.Metrics = metrics;
        dto.Latches = await LatchesAsync(cancellationToken);
        var latched = dto.Latches.FirstOrDefault(latch => latch.State is "tripped" or "clearing");
        var maxRun = devices.SelectMany(device => device.Actuators).Any(actuator => actuator.Kind == ActuatorKind.Pump && actuator.MaxRunLatched);
        var reservoirInstalled = devices.SelectMany(device => device.Sensors).Any(sensor => sensor.Installed && sensor.Enabled && sensor.Metric == SensorMetric.ReservoirLevel);
        var heldReason = HomePresentation.HeldReason(latched?.CutoffId, maxRun && latched is null, reservoirInstalled);
        var waiting = devices.SelectMany(device => device.Sensors).Any(sensor => sensor.Installed && sensor.Enabled && sensor.Metric is SensorMetric.Temperature or SensorMetric.Humidity && sensor.LastValidAt is null);
        dto.Startup = heldReason is not null
            ? new DashboardStartupDto { State = "held", Title = "Pump held off", Detail = heldReason, HeldReason = heldReason }
            : waiting
                ? new DashboardStartupDto { State = "starting", Title = "Starting up", Detail = "The first temperature and humidity samples have not arrived." }
                : new DashboardStartupDto { State = "normal" };
        var alertSeverities = dto.ActiveAlerts.Select(alert => alert.Severity);
        dto.OverallStatus = HomePresentation.Overall(metrics.Select(metric => metric.Status), alertSeverities);
        dto.OverallStatusText = HomePresentation.OverallText(dto.OverallStatus);
        var banner = dto.ActiveAlerts.OrderByDescending(alert => HomePresentation.BannerRank(alert.Severity)).ThenByDescending(alert => alert.CreatedAt).FirstOrDefault();
        foreach (var alert in dto.ActiveAlerts)
        {
            alert.Stage = settings.ActiveStageKey;
        }

        dto.Banner = banner is null ? null : new DashboardBannerDto
        {
            Severity = banner.Severity == "sensorFault" ? "fault" : banner.Severity,
            Title = banner.Title ?? banner.Message,
            Detail = banner.Detail,
            MoreCount = Math.Max(0, dto.ActiveAlerts.Count - 1),
            AlertId = banner.Id
        };
    }

    private async Task FinishHistoryAsync(HistoryDto dto, SensorMetric metric, GrowSettings settings, TimeZoneInfo zone, DateTimeOffset now, Guid? deviceId, CancellationToken cancellationToken)
    {
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        dto.Bands = Bands(metric, dto.From, dto.To, zone, settings, setpoints);
        var summary = Summarize(dto, setpoints, metric, zone, settings);
        dto.Summary = summary;
        var latest = db.Readings.AsNoTracking().Where(reading => reading.Metric == metric && reading.Quality != ReadingQuality.SensorFault && reading.RecordedAt <= now);
        var today = db.Readings.AsNoTracking().Where(reading => reading.Metric == metric && reading.Quality != ReadingQuality.SensorFault && reading.RecordedAt <= now);
        if (deviceId is Guid id)
        {
            latest = latest.Where(reading => reading.DeviceId == id);
            today = today.Where(reading => reading.DeviceId == id);
        }

        var local = TimeZoneInfo.ConvertTime(now, zone);
        var dayStart = LocalUtc(local.Date, zone);
        var samples = await today.Where(reading => reading.RecordedAt >= dayStart && reading.RecordedAt < dayStart.AddDays(1)).Select(reading => reading.Value).ToListAsync(cancellationToken);
        var liveToday = _liveReadings.SamplesSince(dayStart)
            .Where(reading => reading.Metric == metric && reading.Quality != ReadingQuality.SensorFault && reading.RecordedAt <= now && reading.RecordedAt < dayStart.AddDays(1) && (deviceId is null || reading.DeviceId == deviceId))
            .Select(reading => reading.Value);
        samples.AddRange(liveToday);
        var storedNow = await latest.OrderByDescending(reading => reading.RecordedAt).Select(reading => new { reading.Value, reading.RecordedAt, reading.DeviceId }).FirstOrDefaultAsync(cancellationToken);
        var liveNow = _liveReadings.LatestMetric(metric);
        if (liveNow is not null && liveNow.Quality == ReadingQuality.SensorFault)
        {
            liveNow = null;
        }

        if (deviceId is Guid liveDevice && liveNow is not null && liveNow.DeviceId != liveDevice)
        {
            liveNow = null;
        }

        summary.Now = liveNow is not null && (storedNow is null || liveNow.RecordedAt >= storedNow.RecordedAt)
            ? liveNow.Value
            : storedNow?.Value;
        summary.TodayMin = samples.Count == 0 ? null : samples.Min();
        summary.TodayMax = samples.Count == 0 ? null : samples.Max();
        summary.TotalHours = (dto.To - dto.From).TotalHours;
        var pumps = await db.Actuators.AsNoTracking().Where(actuator => actuator.Kind == ActuatorKind.Pump).ToListAsync(cancellationToken);
        var runs = new List<ActuatorRunDto>();
        foreach (var pump in pumps)
        {
            runs.AddRange(await RunsAsync(pump, dto.From, dto.To, cancellationToken));
        }

        dto.ActuatorRuns = runs;
    }

    private async Task<List<HistoryPointDto>> DailyPointsAsync(SensorMetric metric, DateTimeOffset start, DateTimeOffset end, Guid? deviceId, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var query = db.HourlyAggregates.AsNoTracking().Where(row => row.Metric == metric && row.HourStart >= start && row.HourStart < end);
        if (deviceId is Guid id)
        {
            query = query.Where(row => row.DeviceId == id);
        }

        var hours = await query.ToListAsync(cancellationToken);
        return hours.GroupBy(row => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(row.HourStart, zone).Date))
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var localMidnight = DateTime.SpecifyKind(group.Key.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
                var count = group.Sum(row => row.SampleCount);
                return new HistoryPointDto
                {
                    Time = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localMidnight, zone), TimeSpan.Zero),
                    Min = group.Min(row => row.Min),
                    Max = group.Max(row => row.Max),
                    Average = count == 0 ? group.Average(row => row.Average) : group.Sum(row => row.Average * row.SampleCount) / count,
                    SampleCount = count
                };
            }).ToList();
    }

    private async Task<List<ActuatorRunDto>> RunsAsync(Actuator actuator, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        var events = await db.ActuatorEvents.AsNoTracking()
            .Where(item => item.ActuatorId == actuator.Id && item.At <= end)
            .OrderBy(item => item.At)
            .Select(item => new ActuatorSample(item.At, item.IsOn))
            .ToListAsync(cancellationToken);
        return ActuatorRuns.Build(events, start, end).Select(run => new ActuatorRunDto
        {
            ActuatorId = actuator.Id,
            ActuatorKind = ApiTextMaps.Camel(actuator.Kind),
            OnFromUtc = run.From,
            ToUtc = run.To
        }).ToList();
    }

    private async Task<AlertPageDto> QueryAlertsAsync(bool activeOnly, string? status, string? category, string? severity, string? sort, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Alerts.AsNoTracking().AsQueryable();
        if (string.Equals(status, "history", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(alert => !alert.Active);
        }
        else if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase) || activeOnly)
        {
            query = query.Where(alert => alert.Active);
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var parsed = ParseCategory(category);
            query = query.Where(alert => alert.Category == parsed);
        }

        if (!string.IsNullOrWhiteSpace(severity))
        {
            var parsed = ParseSeverity(severity);
            query = query.Where(alert => alert.Severity == parsed);
        }

        var total = await query.CountAsync(cancellationToken);
        var size = Math.Clamp(pageSize <= 0 ? 200 : pageSize, 1, 200);
        var index = Math.Max(1, page);
        List<AlertEvent> rows;
        if (string.Equals(sort, "severity", StringComparison.OrdinalIgnoreCase))
        {
            rows = await query.ToListAsync(cancellationToken);
            rows = rows.OrderByDescending(alert => HomePresentation.BannerRank(ApiTextMaps.Camel(alert.Severity))).ThenByDescending(alert => alert.CreatedAt)
                .Skip((index - 1) * size).Take(size).ToList();
        }
        else
        {
            rows = await query.OrderByDescending(alert => alert.CreatedAt).Skip((index - 1) * size).Take(size).ToListAsync(cancellationToken);
        }

        var now = time.GetUtcNow();
        var stageKey = (await SettingsAsync(cancellationToken)).ActiveStageKey;
        var items = rows.Select(alert => MapAlert(alert, now)).ToList();
        foreach (var item in items)
        {
            item.Stage = stageKey;
        }

        return new AlertPageDto { Total = total, Items = items };
    }

    private async Task SyncCalibrationAlarmsAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var latest = (await db.Calibrations.AsNoTracking().Include(item => item.Sensor).ToListAsync(cancellationToken))
            .GroupBy(item => item.SensorId)
            .Select(group => group.OrderByDescending(item => item.PerformedUtc).First())
            .ToList();
        foreach (var row in latest)
        {
            var key = $"calibration:{row.SensorId}";
            if (row.NextDueUtc is DateTimeOffset due && due <= now)
            {
                var name = row.Sensor?.Name ?? row.SensorId.ToString();
                await RaiseAlertAsync(key, AlertSeverity.Maintenance, AlertCategory.Maintenance, $"{name} calibration is overdue.", null, null, row.Sensor?.DeviceId, now, cancellationToken, "Calibration overdue", $"{name} was due {due:yyyy-MM-dd}.", null, null, null, null);
            }
            else
            {
                await ClearAlertAsync(key, now, cancellationToken);
            }
        }
    }

    private async Task<Sensor> FindSensorAsync(string nodeId, string sensorId, CancellationToken cancellationToken)
        => await db.Sensors.Include(sensor => sensor.Device).FirstOrDefaultAsync(sensor => sensor.Device!.NodeId == nodeId && sensor.SensorId == sensorId, cancellationToken)
           ?? throw new NotFoundException("Sensor not found.");

    private async Task<string?> PumpLatchReasonAsync(Actuator actuator, CancellationToken cancellationToken)
    {
        if (actuator.Kind != ActuatorKind.Pump)
        {
            return null;
        }

        var latch = await db.SafetyLatches.AsNoTracking().Where(item => item.State != LatchState.Cleared).OrderBy(item => item.CutoffId).FirstOrDefaultAsync(cancellationToken);
        var reservoirInstalled = await ReservoirInstalledAsync(cancellationToken);
        return latch is null ? null : HomePresentation.HeldReason(latch.CutoffId, false, reservoirInstalled);
    }

    private static string? HeldReasonFor(Actuator actuator, IReadOnlyList<SafetyLatch> latches, bool reservoirInstalled)
    {
        if (actuator.Kind != ActuatorKind.Pump)
        {
            return actuator.MaxRunLatched ? HomePresentation.HeldReason(null, true) : null;
        }

        var latch = latches.FirstOrDefault(item => item.State != LatchState.Cleared);
        return HomePresentation.HeldReason(latch?.CutoffId, actuator.MaxRunLatched && latch is null, reservoirInstalled);
    }

    private Task<bool> ReservoirInstalledAsync(CancellationToken cancellationToken)
        => db.Sensors.AsNoTracking().AnyAsync(sensor => sensor.Installed && sensor.Enabled && sensor.Metric == SensorMetric.ReservoirLevel, cancellationToken);

    private static SetpointDto MapSetpoint(ParameterSetpoint item, IReadOnlySet<SensorMetric> installed) => new()
    {
        Key = item.ParameterKey,
        Label = item.Label,
        Unit = item.Unit,
        SensorBinding = item.SensorBinding,
        Active = ParameterSensors.IsMeasurable(item.ParameterKey, installed),
        Target = item.Target,
        RangeLow = item.RangeLow,
        RangeHigh = item.RangeHigh,
        WarnLow = item.WarnLow,
        WarnHigh = item.WarnHigh,
        CritLow = item.CritLow,
        CritHigh = item.CritHigh,
        Hysteresis = item.Hysteresis,
        PersistenceSeconds = item.PersistenceSeconds,
        CriticalPersistenceSeconds = item.CriticalPersistenceSeconds,
        Basis = item.Basis,
        BasisBadge = HomePresentation.BasisBadge(item.Basis),
        Applies = HomePresentation.Applies(item.ParameterKey),
        AlarmWhenWarning = item.AlarmWhenWarning,
        AlarmWhenCritical = item.AlarmWhenCritical,
        LowSideAlarmActiveWhen = item.LowSideAlarmActiveWhen,
        IsCustomized = item.IsCustomized,
        Notes = item.Notes,
        SourcesJson = item.SourcesJson,
        Sources = ReadSources(item.SourcesJson)
    };

    private static List<string> ReadSources(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static SafetyLatchDto MapLatch(SafetyLatch latch) => new()
    {
        Id = latch.Id,
        DeviceId = latch.DeviceId,
        NodeId = latch.NodeId,
        CutoffId = latch.CutoffId,
        State = LatchName(latch.State),
        InputActive = latch.InputActive,
        InputKnown = latch.InputKnown,
        LastRefusalReason = latch.LastRefusalReason,
        LatchedUtc = latch.LatchedUtc,
        AckBy = latch.AckBy,
        AckUtc = latch.AckUtc,
        AckNote = latch.AckNote,
        ClearedUtc = latch.ClearedUtc
    };

    private static string LatchName(LatchState state) => state switch
    {
        LatchState.Tripped => "tripped",
        LatchState.Clearing => "clearing",
        _ => "cleared"
    };

    private static CalibrationDto MapCalibration(CalibrationRecord row, DateTimeOffset now)
    {
        var due = "ok";
        if (row.NextDueUtc is DateTimeOffset next)
        {
            due = next <= now ? "overdue" : next <= now.AddDays(7) ? "dueSoon" : "ok";
        }

        return new CalibrationDto
        {
            Id = row.Id,
            SensorRowId = row.SensorId,
            SensorId = row.Sensor?.SensorId,
            NodeId = row.Sensor?.Device?.NodeId,
            Metric = SensorMetricParser.Canonical(row.Metric),
            Kind = row.Kind,
            PerformedUtc = row.PerformedUtc,
            PerformedBy = row.PerformedBy,
            PointsJson = row.PointsJson,
            Result = row.Result,
            NextDueUtc = row.NextDueUtc,
            Notes = row.Notes,
            DueState = due
        };
    }

    private static AlertCategory ParseCategory(string text)
    {
        var token = text.Trim().Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        return token switch
        {
            "crop" => AlertCategory.Crop,
            "sensorfault" or "sensor" => AlertCategory.SensorFault,
            "device" => AlertCategory.Device,
            "actuator" => AlertCategory.Actuator,
            "interlock" => AlertCategory.Interlock,
            "maintenance" => AlertCategory.Maintenance,
            _ => throw new AppValidationException($"Unknown alert category '{text}'.")
        };
    }

    private static AlertSeverity ParseSeverity(string text)
    {
        var token = text.Trim().Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        return token switch
        {
            "info" => AlertSeverity.Info,
            "warning" => AlertSeverity.Warning,
            "critical" => AlertSeverity.Critical,
            "sensorfault" => AlertSeverity.SensorFault,
            "maintenance" => AlertSeverity.Maintenance,
            _ => throw new AppValidationException($"Unknown alert severity '{text}'.")
        };
    }

    private static List<HistoryBandDto> Bands(SensorMetric metric, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone, GrowSettings settings, IReadOnlyDictionary<string, ParameterSetpoint> setpoints)
    {
        var keys = metric switch
        {
            SensorMetric.Temperature => ("air_temp_day_c", "air_temp_night_c"),
            SensorMetric.Humidity => ("rh_day_pct", "rh_night_pct"),
            SensorMetric.Vpd => ("vpd_day_kpa", "vpd_night_kpa"),
            _ => ((string?)null, (string?)null)
        };
        if (keys.Item1 is null)
        {
            var key = HomePresentation.ParameterKeys(SensorMetricParser.Canonical(metric)).AlwaysKey;
            if (key is null || !setpoints.TryGetValue(key, out var single))
            {
                return [];
            }

            return [Band(from, to, "always", single)];
        }

        setpoints.TryGetValue(keys.Item1, out var day);
        setpoints.TryGetValue(keys.Item2!, out var night);
        var hours = setpoints.GetValueOrDefault("photoperiod_h")?.Target ?? 16;
        var window = PhotoperiodWindow.FromHours(settings.PhotoperiodStart, hours);
        var bands = new List<HistoryBandDto>();
        var localStart = TimeZoneInfo.ConvertTime(from, zone).Date.AddDays(-1);
        var localEnd = TimeZoneInfo.ConvertTime(to, zone).Date.AddDays(1);
        for (var dayDate = localStart; dayDate <= localEnd; dayDate = dayDate.AddDays(1))
        {
            var dayFrom = LocalUtc(dayDate.Add(window.Start.ToTimeSpan()), zone);
            var dayTo = dayFrom.Add(TimeSpan.FromHours(hours >= 24 ? 24 : hours));
            AddClipped(bands, dayFrom, dayTo, from, to, "day", day);
            AddClipped(bands, dayTo, dayFrom.AddDays(1), from, to, "night", night);
        }

        return bands;
    }

    private static void AddClipped(List<HistoryBandDto> bands, DateTimeOffset start, DateTimeOffset end, DateTimeOffset windowStart, DateTimeOffset windowEnd, string phase, ParameterSetpoint? setpoint)
    {
        var from = start < windowStart ? windowStart : start;
        var to = end > windowEnd ? windowEnd : end;
        if (to <= from || setpoint is null)
        {
            return;
        }

        bands.Add(Band(from, to, phase, setpoint));
    }

    private static HistoryBandDto Band(DateTimeOffset from, DateTimeOffset to, string phase, ParameterSetpoint setpoint) => new()
    {
        FromUtc = from,
        ToUtc = to,
        Phase = phase,
        RangeLow = setpoint.RangeLow,
        RangeHigh = setpoint.RangeHigh,
        WarnLow = setpoint.WarnLow,
        WarnHigh = setpoint.WarnHigh
    };

    private static DateTimeOffset LocalUtc(DateTime local, TimeZoneInfo zone)
        => new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone), TimeSpan.Zero);

    private static HistorySummaryDto Summarize(HistoryDto dto, IReadOnlyDictionary<string, ParameterSetpoint> setpoints, SensorMetric metric, TimeZoneInfo zone, GrowSettings settings)
    {
        var points = dto.Points;
        double? min = points.Count == 0 ? null : points.Min(point => point.Min ?? point.Value);
        double? max = points.Count == 0 ? null : points.Max(point => point.Max ?? point.Value);
        var weighted = points.Sum(point => (point.Average ?? point.Value ?? 0) * (point.SampleCount ?? 1));
        var weight = points.Sum(point => point.SampleCount ?? (point.Value is null && point.Average is null ? 0 : 1));
        var hours = settings.PhotoperiodStart;
        _ = hours;
        var inTarget = 0d;
        var outOfRange = 0;
        foreach (var point in points)
        {
            var value = point.Average ?? point.Value;
            if (value is not double sample)
            {
                continue;
            }

            var local = TimeZoneInfo.ConvertTime(point.Time, zone);
            var phaseHours = setpoints.GetValueOrDefault("photoperiod_h")?.Target ?? 16;
            var window = PhotoperiodWindow.FromHours(settings.PhotoperiodStart, phaseHours);
            var keys = metric switch
            {
                SensorMetric.Temperature => ("air_temp_day_c", "air_temp_night_c"),
                SensorMetric.Humidity => ("rh_day_pct", "rh_night_pct"),
                SensorMetric.Vpd => ("vpd_day_kpa", "vpd_night_kpa"),
                _ => ((string?)null, (string?)null)
            };
            ParameterSetpoint? band = null;
            if (keys.Item1 is null)
            {
                var key = HomePresentation.ParameterKeys(SensorMetricParser.Canonical(metric)).AlwaysKey;
                if (key is not null)
                {
                    setpoints.TryGetValue(key, out band);
                }
            }
            else
            {
                var time = TimeOnly.FromDateTime(local.DateTime);
                var day = ScheduleWindow.Contains(time, window.Start, window.End);
                setpoints.TryGetValue(day ? keys.Item1 : keys.Item2!, out band);
            }

            if (band?.RangeLow is double low && band.RangeHigh is double high)
            {
                if (sample < low || sample > high)
                {
                    outOfRange++;
                }
                else
                {
                    inTarget += dto.Bucket == "day" ? 24 : 1;
                }
            }
        }

        var latest = points.LastOrDefault();
        return new HistorySummaryDto
        {
            Now = latest?.Value ?? latest?.Average,
            Min = min,
            Max = max,
            Average = weight == 0 ? null : weighted / weight,
            TimeInTargetHours = inTarget,
            HoursOutOfRange = outOfRange
        };
    }
}
