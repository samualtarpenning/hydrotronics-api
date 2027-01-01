using System.Diagnostics;
using System.Text.Json;
using Hydrotronics.Application.Reports;
using Hydrotronics.Application.Aggregation;
using Hydrotronics.Application.AirQuality;
using Hydrotronics.Application.Alerts;
using Hydrotronics.Application.Contracts;
using Hydrotronics.Application.Dashboard;
using Hydrotronics.Application.Control;
using Hydrotronics.Application.Devices;
using Hydrotronics.Application.Metrics;
using Hydrotronics.Application.Restart;
using Hydrotronics.Application.Stages;
using Hydrotronics.Application.Text;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Devices;
using Hydrotronics.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Services;

public sealed partial class GrowService
{
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        var now = time.GetUtcNow();
        await StepAsync("polling", now, async () =>
        {
            await PollAsync(now, cancellationToken);
            await MarkOfflineAsync(now, cancellationToken);
        }, cancellationToken);
        var faultsOk = true;
        try
        {
            await EvaluateFaultsAndAlarmsAsync(now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            faultsOk = false;
            services.Mark("automation", false, ex.Message, now);
            logger.LogWarning(ex, "Alarm step failed.");
        }

        try
        {
            await EvaluateControlAsync(false, null, cancellationToken);
            var stamp = time.GetUtcNow();
            services.Mark("scheduler", true, null, stamp);
            services.Mark("timers", true, null, stamp);
            if (faultsOk)
            {
                services.Mark("automation", true, null, stamp);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var stamp = time.GetUtcNow();
            services.Mark("scheduler", false, ex.Message, stamp);
            services.Mark("timers", false, ex.Message, stamp);
            services.Mark("automation", false, ex.Message, stamp);
            logger.LogWarning(ex, "Control step failed.");
        }

        try
        {
            await SyncCalibrationAlarmsAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Calibration alarm step failed.");
        }

        await StepAsync("aggregation", now, async () =>
        {
            await PersistReadingsIfDueAsync(now, cancellationToken);
            await AggregateIfDueAsync(now, cancellationToken);
        }, cancellationToken);
        try
        {
            await PublishTimersAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Timer publish failed.");
        }
    }

    public async Task ReassertAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        await EvaluateControlAsync(true, null, cancellationToken);
    }

    public async Task EvaluateControlNowAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.LockAsync(cancellationToken);
        await EvaluateControlAsync(false, null, cancellationToken);
    }

    public Task<bool> HasV2IntervalRulesAsync(CancellationToken cancellationToken)
        => _v2Timers.HasEnabledIntervalRulesAsync(cancellationToken);

    public async Task PublishTimersUpdatedAsync(CancellationToken cancellationToken)
        => await PublishTimersAsync(cancellationToken);

    private async Task StepAsync(string name, DateTimeOffset now, Func<Task> action, CancellationToken cancellationToken)
    {
        try
        {
            await action();
            services.Mark(name, true, null, now);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.Mark(name, false, ex.Message, now);
            logger.LogWarning(ex, "{Service} step failed.", name);
        }
    }

    private async Task PollAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var devices = await db.Devices.Include(device => device.Sensors).Include(device => device.Actuators).ToListAsync(cancellationToken);
        var changed = new List<SensorReading>();
        var drifted = new List<Actuator>();
        foreach (var device in devices)
        {
            var result = await gateway.PollAsync(new DeviceEndpoint(device.Id, device.Role, device.Host, device.DeviceKey), cancellationToken);
            if (!result.Success)
            {
                logger.LogWarning("Poll failed for {Device}: {Error}", device.Name, result.Error);
                continue;
            }

            ApplyPresence(device, result.Firmware, result.Mac, result.UptimeSeconds, result.Rssi, result.Ip, now);
            await _reports.RecordRssiAsync(device, result.Rssi, now, cancellationToken);
            await ClearAlertAsync($"device:{device.Id}:offline", now, cancellationToken);
            changed.AddRange((await IngestAsync(device, result.Readings, ReadingSource.Poll, now, cancellationToken)).Changed);
            drifted.AddRange(await ApplyReportedRelaysAsync(device, result.Relays, now, cancellationToken));
        }

        await SaveControlAsync(cancellationToken);
        // Broadcast only readings whose value or error state changed. The kiosk
        // then reloads GET /api/dashboard and GET /api/readings/current, which
        // both read the in-memory live store.
        if (changed.Count > 0)
        {
            await _live.ReadingsAsync(changed.Select(MapReading).ToList(), cancellationToken);
        }

        foreach (var actuator in drifted)
        {
            await _live.ActuatorAsync(await MapLiveActuatorAsync(actuator, now, null, cancellationToken), cancellationToken);
        }
    }

    private async Task<List<Actuator>> ApplyReportedRelaysAsync(Device device, IReadOnlyList<RelayWire> relays, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var changed = new List<Actuator>();
        foreach (var relay in relays)
        {
            var actuator = device.Actuators.FirstOrDefault(item => item.RelayIndex == relay.Index);
            if (actuator is null)
            {
                continue;
            }

            if (actuator.IsOn != relay.On)
            {
                db.ActuatorEvents.Add(new ActuatorEvent { ActuatorId = actuator.Id, IsOn = relay.On, Source = CommandSource.None, At = now });
                _reports.RecordDeviceRelayReport(actuator, device.Id, relay.On, now);
                actuator.IsOn = relay.On;
                actuator.StateChangedAt = now;
                actuator.TurnedOnAt = relay.On ? actuator.TurnedOnAt ?? now : null;
                if (!string.IsNullOrWhiteSpace(relay.Reason))
                {
                    actuator.LastCommandReason = relay.Reason;
                }

                changed.Add(actuator);
            }

            var mismatchKey = $"actuator:{actuator.Id}:gpio-mismatch";
            if (relay.Mismatch == true)
            {
                await RaiseAlertAsync(
                    mismatchKey,
                    AlertSeverity.Warning,
                    AlertCategory.Actuator,
                    $"{actuator.Name} GPIO readback does not match the commanded state.",
                    relay.On ? 1 : 0,
                    null,
                    device.Id,
                    now,
                    cancellationToken,
                    $"{actuator.Name} GPIO mismatch",
                    "The relay board reported that the pin readback disagrees with the commanded state.");
            }
            else if (relay.Mismatch == false)
            {
                await ClearAlertAsync(mismatchKey, now, cancellationToken);
            }
        }

        return changed;
    }

    private async Task MarkOfflineAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(5, _options.HeartbeatTimeoutSeconds));
        var devices = await db.Devices.ToListAsync(cancellationToken);
        foreach (var device in devices)
        {
            var seen = device.LastSeenAt ?? device.CreatedAt;
            var next = now - seen > timeout
                ? DeviceStatus.Offline
                : device.LastSeenAt is null ? DeviceStatus.Unknown : DeviceStatus.Online;
            if (device.Status == next)
            {
                continue;
            }

            device.Status = next;
            device.UpdatedAt = now;
            if (next == DeviceStatus.Offline)
            {
                await RaiseAlertAsync($"device:{device.Id}:offline", AlertSeverity.Critical, AlertCategory.Device, $"{device.Name} is offline.", null, null, device.Id, now, cancellationToken, $"{device.Name} is offline", "No heartbeat within the timeout.");
            }
            else
            {
                await ClearAlertAsync($"device:{device.Id}:offline", now, cancellationToken);
            }

            await _live.DeviceAsync(MapDevice(device), cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<IngestResult> IngestAsync(Device device, IReadOnlyList<WireReading> readings, ReadingSource source, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var policy = await SensorFaultPolicyLoader.LoadAsync(db, cancellationToken);
        var stored = new List<SensorReading>();
        var changed = new List<SensorReading>();
        foreach (var reading in readings)
        {
            if (!SensorMetricParser.TryParse(reading.Metric, out var metric))
            {
                continue;
            }

            var sensor = device.Sensors.FirstOrDefault(item => item.Enabled && item.Installed && item.Metric == metric);
            if (reading.Value is null || !string.IsNullOrWhiteSpace(reading.Error))
            {
                var error = reading.Error ?? "Sensor read failed.";
                if (sensor is not null)
                {
                    sensor.LastFailureAt = now;
                    sensor.LastFailureError = error;
                    if (_liveReadings.NoteError(sensor.Id, error) && _liveReadings.LatestForSensor(sensor.Id) is SensorReading previous)
                    {
                        changed.Add(previous);
                    }
                }

                continue;
            }

            if (metric == SensorMetric.AirQuality)
            {
                sensor = EnsureAirQualitySensor(device);
            }

            var quality = ReadingQuality.Valid;
            if (sensor is not null && await IsSampleFaultAsync(sensor, policy, reading.Value.Value, now, cancellationToken))
            {
                quality = ReadingQuality.SensorFault;
            }
            else if (sensor is not null)
            {
                sensor.LastValidAt = now;
                sensor.LastFailureAt = null;
                sensor.LastFailureError = null;
            }

            var row = new SensorReading
            {
                DeviceId = device.Id,
                SensorId = sensor?.Id,
                Metric = metric,
                Value = reading.Value.Value,
                Unit = SensorMetricParser.StoredUnit(metric, reading.Unit),
                RecordedAt = now,
                Source = source,
                Quality = quality
            };
            stored.Add(row);
            var recorded = _liveReadings.Record(row);
            var advisoryChanged = false;
            if (metric == SensorMetric.AirQuality && quality == ReadingQuality.Valid && sensor is not null)
            {
                advisoryChanged = _airQuality.Record(sensor.Id, now, reading.Value.Value);
            }

            if (recorded || advisoryChanged)
            {
                changed.Add(row);
            }
        }

        foreach (var vpd in await DeriveVpdAsync(device, stored, now, cancellationToken))
        {
            stored.Add(vpd);
            if (_liveReadings.Record(vpd))
            {
                changed.Add(vpd);
            }
        }

        return new IngestResult(changed);
    }

    private Sensor EnsureAirQualitySensor(Device device)
    {
        var sensor = device.Sensors.FirstOrDefault(item => item.Metric == SensorMetric.AirQuality);
        if (sensor is null)
        {
            var channel = device.Sensors.Count == 0 ? 0 : device.Sensors.Max(item => item.Channel) + 1;
            sensor = new Sensor
            {
                Id = Guid.NewGuid(),
                DeviceId = device.Id,
                Name = "MQ135 air quality",
                Metric = SensorMetric.AirQuality,
                Unit = SensorMetricParser.Unit(SensorMetric.AirQuality),
                Interface = SensorInterface.Analog,
                Driver = "MQ135",
                SensorId = "mq135-01",
                Channel = channel,
                Enabled = true,
                Installed = true,
                PhysicalMin = 0,
                PhysicalMax = 1023
            };
            device.Sensors.Add(sensor);
            // The device is already tracked. A client-set Guid on a store-generated key is
            // otherwise treated as an existing row and the insert never happens.
            db.Entry(sensor).State = EntityState.Added;
        }
        else
        {
            sensor.Enabled = true;
            sensor.Installed = true;
            sensor.Unit = SensorMetricParser.Unit(SensorMetric.AirQuality);
            if (sensor.Interface == SensorInterface.Unknown)
            {
                sensor.Interface = SensorInterface.Analog;
            }

            sensor.Driver ??= "MQ135";
            sensor.PhysicalMin ??= 0;
            sensor.PhysicalMax ??= 1023;
            if (string.IsNullOrWhiteSpace(sensor.SensorId))
            {
                sensor.SensorId = "mq135-01";
            }
        }

        var capabilities = ReadCapabilities(device.CapabilitiesJson);
        if (!capabilities.Any(item => SensorMetricParser.TryParse(item, out var metric) && metric == SensorMetric.AirQuality))
        {
            capabilities.Add("airQuality");
            device.CapabilitiesJson = JsonSerializer.Serialize(capabilities);
        }

        return sensor;
    }

    private async Task<bool> IsSampleFaultAsync(Sensor sensor, SensorFaultPolicy policy, double value, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (min, max) = EffectiveRange(sensor, policy);
        if ((min is double lower && value < lower) || (max is double upper && value > upper))
        {
            return true;
        }

        var rate = policy.RateFor(sensor.Metric);
        if (rate is null)
        {
            return false;
        }

        var earlier = await RateBaselineAsync(sensor.Id, now, cancellationToken);
        return SensorFaultDetector.IsRateOfChangeFault(earlier, now, value, rate.Value);
    }

    private async Task<List<SamplePoint>> RateBaselineAsync(Guid sensorId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var live = _liveReadings.RateBaseline(sensorId, now);
        if (live.Count > 0)
        {
            return live.ToList();
        }

        var windowStart = now - SensorFaultDetector.MinimumRateWindow;
        var baseline = await db.Readings.AsNoTracking()
            .Where(item => item.SensorId == sensorId && item.Quality == ReadingQuality.Valid && item.RecordedAt <= windowStart)
            .OrderByDescending(item => item.RecordedAt)
            .Select(item => new { item.RecordedAt, item.Value })
            .FirstOrDefaultAsync(cancellationToken);
        if (baseline is not null)
        {
            return [new SamplePoint(baseline.RecordedAt, baseline.Value)];
        }

        var oldest = await db.Readings.AsNoTracking()
            .Where(item => item.SensorId == sensorId && item.Quality == ReadingQuality.Valid && item.RecordedAt < now)
            .OrderBy(item => item.RecordedAt)
            .Select(item => new { item.RecordedAt, item.Value })
            .FirstOrDefaultAsync(cancellationToken);
        return oldest is null ? [] : [new SamplePoint(oldest.RecordedAt, oldest.Value)];
    }

    private async Task<List<SensorReading>> DeriveVpdAsync(Device device, IReadOnlyList<SensorReading> batch, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var temperature = batch.LastOrDefault(item => item.Metric == SensorMetric.Temperature && item.Quality == ReadingQuality.Valid)
            ?? PreferLive(_liveReadings.Latest(device.Id, SensorMetric.Temperature), await db.Readings
                .Where(item => item.DeviceId == device.Id && item.Metric == SensorMetric.Temperature && item.Quality == ReadingQuality.Valid)
                .OrderByDescending(item => item.RecordedAt)
                .FirstOrDefaultAsync(cancellationToken));
        var humidity = batch.LastOrDefault(item => item.Metric == SensorMetric.Humidity && item.Quality == ReadingQuality.Valid)
            ?? PreferLive(_liveReadings.Latest(device.Id, SensorMetric.Humidity), await db.Readings
                .Where(item => item.DeviceId == device.Id && item.Metric == SensorMetric.Humidity && item.Quality == ReadingQuality.Valid)
                .OrderByDescending(item => item.RecordedAt)
                .FirstOrDefaultAsync(cancellationToken));
        if (temperature is null || humidity is null || (temperature.RecordedAt - humidity.RecordedAt).Duration() > TimeSpan.FromMinutes(2))
        {
            return [];
        }

        var vpd = VpdCalculator.FromRelativeHumidity(temperature.Value, humidity.Value);
        if (vpd is null)
        {
            return [];
        }

        return
        [
            new SensorReading
            {
                DeviceId = device.Id,
                Metric = SensorMetric.Vpd,
                Value = vpd.Value,
                Unit = "kPa",
                RecordedAt = now,
                Source = ReadingSource.Derived,
                Quality = ReadingQuality.Derived
            }
        ];
    }

    private async Task EvaluateFaultsAndAlarmsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var policy = await SensorFaultPolicyLoader.LoadAsync(db, cancellationToken);
        var sensors = await db.Sensors.Include(sensor => sensor.Device).Where(sensor => sensor.Enabled && sensor.Installed).ToListAsync(cancellationToken);
        foreach (var sensor in sensors)
        {
            var windowStart = now.AddMinutes(-policy.StuckWindowMinutes);
            var liveSamples = _liveReadings.ValidSamples(sensor.Id, windowStart, now);
            var samples = liveSamples.Count > 0
                ? liveSamples.ToList()
                : await db.Readings.AsNoTracking()
                    .Where(item => item.SensorId == sensor.Id && item.RecordedAt >= windowStart && item.Quality != ReadingQuality.SensorFault)
                    .OrderBy(item => item.RecordedAt)
                    .Select(item => new SamplePoint(item.RecordedAt, item.Value))
                    .ToListAsync(cancellationToken);
            var latestLive = _liveReadings.LatestForSensor(sensor.Id);
            var latest = latestLive?.Value ?? await db.Readings.AsNoTracking().Where(item => item.SensorId == sensor.Id).OrderByDescending(item => item.RecordedAt).Select(item => (double?)item.Value).FirstOrDefaultAsync(cancellationToken);
            var (min, max) = EffectiveRange(sensor, policy);
            var fault = SensorFaultDetector.Detect(new FaultInput(
                sensor.Metric,
                latest,
                sensor.LastValidAt,
                now,
                sensor.Device?.CreatedAt ?? sensor.LastValidAt ?? now,
                policy.StaleFor(sensor.Metric),
                min,
                max,
                samples,
                sensor.Metric != SensorMetric.AirQuality,
                policy.StuckMinChangeFor(sensor.Metric, sensor.Interface),
                policy.StuckWindowMinutes,
                policy.RateFor(sensor.Metric)));
            var key = $"fault:{sensor.Id}";
            if (fault is SensorFaultKind kind)
            {
                sensor.ActiveFault = kind.ToString();
                var faultTitle = AlertCopy.FaultTitle(sensor.Metric, kind);
                var faultDetail = AlertCopy.FaultDetail(kind);
                await RaiseAlertAsync(key, AlertSeverity.SensorFault, AlertCategory.SensorFault, $"{faultTitle}. {faultDetail}", latest, null, sensor.DeviceId, now, cancellationToken, faultTitle, faultDetail);
            }
            else
            {
                sensor.ActiveFault = null;
                await ClearAlertAsync(key, now, cancellationToken);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        var settings = await SettingsAsync(cancellationToken);
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        var installed = sensors.Select(sensor => sensor.Metric).ToHashSet();
        var isDay = await IsDayAsync(GrowClock.Local(now, settings.TimeZoneId), settings, cancellationToken);
        var memories = await db.AlarmMemory.ToDictionaryAsync(item => item.Key, cancellationToken);
        foreach (var setpoint in setpoints.Values)
        {
            var key = "crop:" + setpoint.ParameterKey;
            var metric = ParameterSensors.PrimaryMetric(setpoint.ParameterKey);
            if (metric is null || !ParameterSensors.IsMeasurable(setpoint.ParameterKey, installed) || setpoint.Hysteresis is null || setpoint.PersistenceSeconds is null or 0)
            {
                continue;
            }

            if (!ParameterSensors.PhaseApplies(ParameterSensors.PhaseOf(setpoint.ParameterKey), isDay))
            {
                await WriteMemoryAsync(key, AlarmMemory.Fresh(), now, memories, cancellationToken);
                await ClearAlertAsync(key, now, cancellationToken);
                continue;
            }

            if (sensors.Any(sensor => sensor.Metric == metric && !string.IsNullOrEmpty(sensor.ActiveFault)))
            {
                await ClearAlertAsync(key, now, cancellationToken);
                continue;
            }

            var sample = PreferLive(
                _liveReadings.LatestMetric(metric.Value) is SensorReading live && live.Quality != ReadingQuality.SensorFault ? live : null,
                await db.Readings.AsNoTracking()
                    .Where(item => item.Metric == metric && item.Quality != ReadingQuality.SensorFault)
                    .OrderByDescending(item => item.RecordedAt)
                    .FirstOrDefaultAsync(cancellationToken));
            if (sample is null)
            {
                continue;
            }

            var previous = memories.TryGetValue(key, out var row)
                ? new AlarmMemory((LatchSeverity)row.Severity, (AlarmDirection)row.Direction, row.WarningSince, row.CriticalSince)
                : AlarmMemory.Fresh();
            var evaluation = AlarmEvaluator.Evaluate(previous, sample.Value, new SetpointLimits(
                new ThresholdBand(setpoint.WarnLow, setpoint.WarnHigh),
                new ThresholdBand(setpoint.CritLow, setpoint.CritHigh),
                setpoint.Hysteresis.Value,
                setpoint.PersistenceSeconds.Value,
                setpoint.CriticalPersistenceSeconds ?? setpoint.PersistenceSeconds.Value), now);
            await WriteMemoryAsync(key, evaluation.Memory, now, memories, cancellationToken);
            var severity = evaluation.Memory.Severity == LatchSeverity.Critical ? AlertSeverity.Critical : AlertSeverity.Warning;
            switch (evaluation.Transition)
            {
                case AlarmTransition.RaiseWarning:
                case AlarmTransition.DropToWarning:
                case AlarmTransition.RaiseCritical:
                case AlarmTransition.EscalateToCritical:
                    var direction = evaluation.Memory.Direction == AlarmDirection.None ? null : evaluation.Memory.Direction.ToString().ToLowerInvariant();
                    var since = evaluation.Memory.Severity == LatchSeverity.Critical ? evaluation.Memory.CriticalSince : evaluation.Memory.WarningSince;
                    var copy = AlertCopy.ForCrop(setpoint.ParameterKey, setpoint.Unit, setpoint.RangeLow, setpoint.RangeHigh, setpoint.WarnLow, setpoint.WarnHigh, setpoint.CritLow, setpoint.CritHigh, evaluation.Memory.Severity, evaluation.Memory.Direction, since, now);
                    await RaiseAlertAsync(key, severity, AlertCategory.Crop, copy.Message, sample.Value, copy.Threshold, null, now, cancellationToken, copy.Title, copy.Detail, setpoint.ParameterKey, setpoint.Unit, direction, copy.TargetText);
                    break;
                case AlarmTransition.Clear:
                    await ClearAlertAsync(key, now, cancellationToken);
                    break;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task EvaluateControlAsync(bool forceAll, Guid? forceActuator, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var snapshot = await LoadSnapshotAsync(now, cancellationToken);
        var dirtyNodes = new List<string>();
        foreach (var device in snapshot.Devices.Where(device => device.Actuators.Count > 0))
        {
            var online = device.Status != DeviceStatus.Offline;
            foreach (var actuator in device.Actuators)
            {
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
                if (decision.LatchMaxRun)
                {
                    actuator.MaxRunLatched = true;
                }

                if (decision.ClearMaxRunLatch)
                {
                    actuator.MaxRunLatched = false;
                }

                var latchReason = actuator.Kind == ActuatorKind.Pump ? await PumpLatchReasonAsync(actuator, cancellationToken) : null;
                var expires = EngineExpires(actuator, snapshot, decision.Source, now);
                var plan = RestartRecovery.Plan(clocks.IsTrusted, actuator.Kind, actuator.Continuous, actuator.DesiredOn, actuator.IsOn, decision.DesiredOn, ApiTextMaps.Camel(decision.Source), decision.Reason, expires, latchReason);
                if (RememberDesired(actuator, plan))
                {
                    dirtyNodes.Add(device.NodeId ?? device.Id.ToString());
                }

                var actuatorToken = ReportSources.ActuatorToken(actuator.Kind);
                var rule = WinningRule(actuator, snapshot, decision);
                if (!plan.Command)
                {
                    await RecordRuleOutcomeAsync(rule, actuatorToken, decision, latchReason, issued: false, success: true, now, cancellationToken);
                    continue;
                }

                var desired = plan.On;
                var force = forceAll || forceActuator == actuator.Id;
                if (!force && desired == actuator.IsOn)
                {
                    await RecordRuleOutcomeAsync(rule, actuatorToken, decision, latchReason, issued: false, success: true, now, cancellationToken);
                    continue;
                }

                var source = plan.Source switch
                {
                    "interlock" => CommandSource.Interlock,
                    "no_trusted_time" => CommandSource.SafeOff,
                    "hold" => CommandSource.None,
                    _ => decision.Source
                };
                var reason = plan.Reason;
                var duration = desired ? Duration(decision, actuator, snapshot, now) : null;
                if (relayBackoff.ShouldSkip(actuator.Id, desired, now, force))
                {
                    await RecordRuleOutcomeAsync(rule, actuatorToken, decision, latchReason ?? "Relay command backoff.", issued: false, success: false, now, cancellationToken);
                    continue;
                }

                RelayCommandResult result;
                var started = Stopwatch.GetTimestamp();
                try
                {
                    using var commandTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    commandTimeout.CancelAfter(DeviceHttpClients.TotalTimeout);
                    result = await gateway.SetRelayAsync(new DeviceEndpoint(device.Id, device.Role, device.Host, device.DeviceKey), actuator.RelayIndex, desired, duration, commandTimeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    result = new RelayCommandResult(false, desired, "Relay command timed out.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Relay command failed for {Device} actuator {Actuator}.", device.Name, actuator.Name);
                    device.Status = DeviceStatus.Offline;
                    device.UpdatedAt = now;
                    result = new RelayCommandResult(false, desired, ex.Message);
                }

                var latencyMs = (int)Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 0, int.MaxValue);
                try
                {
                    db.Commands.Add(new ActuatorCommand
                    {
                        ActuatorId = actuator.Id,
                        DeviceId = device.Id,
                        RequestedOn = desired,
                        Source = source,
                        Reason = reason,
                        IssuedAt = now,
                        Succeeded = result.Success,
                        Error = result.Error,
                        DurationSeconds = duration,
                        RuleId = rule.Id,
                        RuleName = rule.Name,
                        LatencyMs = latencyMs,
                        ReportSource = ReportSources.CommandSourceToken(source)
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Actuator command recording failed for {Actuator}. The relay command already went out.", actuator.Name);
                }
                await RecordRuleOutcomeAsync(rule, actuatorToken, decision, result.Success ? latchReason : result.Error ?? "Relay command failed.", issued: true, success: result.Success, now, cancellationToken);
                if (result.Success)
                {
                    relayBackoff.RecordSuccess(actuator.Id);
                }

                if (result.Success || device.Status == DeviceStatus.Offline)
                {
                    if (actuator.IsOn != desired)
                    {
                        db.ActuatorEvents.Add(new ActuatorEvent { ActuatorId = actuator.Id, IsOn = desired, Source = source, At = now });
                    }

                    if (desired && !actuator.IsOn)
                    {
                        actuator.TurnedOnAt = now;
                    }

                    if (!desired)
                    {
                        actuator.TurnedOnAt = null;
                    }

                    actuator.IsOn = desired;
                    actuator.StateChangedAt = now;
                    actuator.LastCommandSource = source;
                    actuator.LastCommandReason = reason;
                    await ClearAlertAsync($"actuator:{actuator.Id}:command", now, cancellationToken);
                    if (result.Relays is { Count: > 0 })
                    {
                        await ApplyReportedRelaysAsync(device, result.Relays, now, cancellationToken);
                    }
                }
                else
                {
                    if (relayBackoff.RecordFailure(actuator.Id, desired, now))
                    {
                        logger.LogWarning("Could not command {Actuator} on {Device}: {Error}", actuator.Name, device.Name, result.Error);
                    }

                    await RaiseAlertAsync($"actuator:{actuator.Id}:command", AlertSeverity.Warning, AlertCategory.Actuator, $"Could not command {actuator.Name}: {result.Error}", null, null, device.Id, now, cancellationToken);
                }

                await _live.ActuatorAsync(await MapLiveActuatorAsync(actuator, now, latchReason, cancellationToken), cancellationToken);
            }
        }

        foreach (var node in dirtyNodes.Distinct())
        {
            await BumpRevisionAsync("node:" + node, now, cancellationToken);
        }

        if (dirtyNodes.Count > 0)
        {
            await NextSnapshotAsync(cancellationToken);
        }

        await SaveControlAsync(cancellationToken);
    }

    private async Task SaveControlAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Save failed after control. Dropping report rows and retrying actuator state.");
            foreach (var entry in db.ChangeTracker.Entries().ToList())
            {
                if (entry.Entity is RuleHistoryEntry or RssiSample or RssiHourly)
                {
                    entry.State = EntityState.Detached;
                }
                else if (entry.Entity is ActuatorCommand command
                    && command.ReportSource == "system"
                    && command.Reason.StartsWith("Device reported", StringComparison.Ordinal))
                {
                    entry.State = EntityState.Detached;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<bool> InterlockBlocksAsync(Actuator actuator, CancellationToken cancellationToken)
    {
        var snapshot = await LoadSnapshotAsync(time.GetUtcNow(), cancellationToken);
        var device = snapshot.Devices.First(item => item.Id == actuator.DeviceId);
        var input = new ActuatorControlInput(
            new ActuatorSignal(actuator.Id, actuator.Kind, actuator.DeviceId, actuator.IsOn, actuator.TurnedOnAt, actuator.MaxRunSeconds, actuator.MaxRunLatched),
            device.Status != DeviceStatus.Offline,
            snapshot.Local,
            snapshot.Now,
            snapshot.IsDay,
            snapshot.Schedules,
            snapshot.Cycles,
            snapshot.Shots,
            snapshot.Overrides,
            snapshot.Rules,
            snapshot.Interlocks,
            snapshot.V2Timers);
        var decision = ControlDecisionEngine.Decide(input);
        if (actuator.Kind == ActuatorKind.Pump && await PumpLatchReasonAsync(actuator, cancellationToken) is not null)
        {
            return true;
        }

        return decision.Source == CommandSource.Interlock && decision.DesiredOn == false;
    }

    private async Task PersistReadingsIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.ReadingPersistIntervalMinutes));
        if (cadence.LastReadingPersistUtc is not DateTimeOffset last)
        {
            cadence.LastReadingPersistUtc = now;
            return;
        }

        if (now - last < interval)
        {
            return;
        }

        foreach (var reading in _liveReadings.LatestSnapshot())
        {
            db.Readings.Add(new SensorReading
            {
                DeviceId = reading.DeviceId,
                SensorId = reading.SensorId,
                Metric = reading.Metric,
                Value = reading.Value,
                Unit = reading.Unit,
                RecordedAt = reading.RecordedAt,
                Source = reading.Source,
                Quality = reading.Quality
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        _liveReadings.Trim(now);
        cadence.LastReadingPersistUtc = now;
    }

    private async Task AggregateIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (cadence.LastAggregationUtc is DateTimeOffset last && now - last < TimeSpan.FromMinutes(Math.Max(1, _options.AggregationIntervalMinutes)))
        {
            return;
        }

        var since = now.AddHours(-48);
        var stored = await db.Readings.AsNoTracking()
            .Where(reading => reading.RecordedAt >= since)
            .Select(reading => new ReadingSample(reading.DeviceId, reading.Metric, reading.Value, reading.RecordedAt, reading.Quality))
            .ToListAsync(cancellationToken);
        var live = _liveReadings.SamplesSince(since)
            .Select(reading => new ReadingSample(reading.DeviceId, reading.Metric, reading.Value, reading.RecordedAt, reading.Quality));
        var samples = stored
            .Concat(live)
            .GroupBy(sample => (sample.DeviceId, sample.Metric, sample.RecordedAt, sample.Value, sample.Quality))
            .Select(group => group.First())
            .ToList();
        // Air quality uses the same hourly buckets as temperature, humidity, and pH.
        // Live MQ135 samples older than the 48-hour memory window survive in these rows.
        var buckets = HourlyAggregator.Aggregate(samples);
        var existingFrom = HourlyAggregator.FloorToHour(since);
        var existing = await db.HourlyAggregates.Where(row => row.HourStart >= existingFrom).ToListAsync(cancellationToken);
        foreach (var bucket in buckets)
        {
            var row = existing.FirstOrDefault(item => item.DeviceId == bucket.DeviceId && item.Metric == bucket.Metric && item.HourStart == bucket.HourStart);
            if (row is null)
            {
                db.HourlyAggregates.Add(new HourlyAggregate
                {
                    DeviceId = bucket.DeviceId,
                    Metric = bucket.Metric,
                    HourStart = bucket.HourStart,
                    Min = bucket.Min,
                    Max = bucket.Max,
                    Average = bucket.Average,
                    SampleCount = bucket.SampleCount
                });
            }
            else
            {
                row.Min = bucket.Min;
                row.Max = bucket.Max;
                row.Average = bucket.Average;
                row.SampleCount = bucket.SampleCount;
            }
        }

        var cutoff = now.AddDays(-Math.Max(1, _options.RawRetentionDays));
        await db.Readings.Where(reading => reading.RecordedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        cadence.LastAggregationUtc = now;
    }

    private async Task PublishTimersAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var settings = await SettingsAsync(cancellationToken);
        var timers = await TimerDtosAsync(now, GrowClock.Local(now, settings.TimeZoneId), settings, cancellationToken);
        await _live.TimersAsync(timers, cancellationToken);
    }

    private async Task<ControlSnapshot> LoadSnapshotAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var settings = await SettingsAsync(cancellationToken);
        var local = GrowClock.Local(now, settings.TimeZoneId);
        var devices = await db.Devices.Include(device => device.Actuators).Include(device => device.Sensors).ToListAsync(cancellationToken);
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        var window = PhotoperiodWindow.FromHours(settings.PhotoperiodStart, setpoints.GetValueOrDefault("photoperiod_h")?.Target ?? 16);
        var irrigations = Math.Max(1, (int)Math.Round(setpoints.GetValueOrDefault("irrigations_per_day")?.Target ?? 6));
        var schedules = await db.Schedules.AsNoTracking().Where(schedule => schedule.Enabled).ToListAsync(cancellationToken);
        var cycles = await db.Cycles.AsNoTracking().Where(cycle => cycle.Enabled).ToListAsync(cancellationToken);
        var scheduleSignals = schedules.Select(schedule => ToScheduleSignal(schedule, window)).ToList();
        var lightIds = devices.SelectMany(device => device.Actuators).Where(actuator => actuator.Kind == ActuatorKind.Light).Select(actuator => actuator.Id).ToHashSet();
        var isDay = DayPhaseResolver.IsDay(local, scheduleSignals.Where(signal => lightIds.Contains(signal.ActuatorId)));
        var shots = await db.OneShots.AsNoTracking().Where(shot => shot.CancelledAt == null && shot.EndsAt > now).ToListAsync(cancellationToken);
        var overrides = await db.Overrides.AsNoTracking().Where(item => item.ClearedAt == null && (item.ExpiresAt == null || item.ExpiresAt > now)).ToListAsync(cancellationToken);
        var rules = await db.Rules.AsNoTracking().ToListAsync(cancellationToken);
        var interlocks = await db.Interlocks.AsNoTracking().ToListAsync(cancellationToken);
        var policy = await SensorFaultPolicyLoader.LoadAsync(db, cancellationToken);
        var installed = devices.SelectMany(device => device.Sensors).Where(sensor => sensor.Enabled && sensor.Installed).Select(sensor => sensor.Metric).ToHashSet();
        var recent = await db.Readings.AsNoTracking()
            .Where(reading => reading.Quality != ReadingQuality.SensorFault && reading.RecordedAt >= now.AddHours(-6))
            .Select(reading => new { reading.Metric, reading.Value, reading.RecordedAt })
            .ToListAsync(cancellationToken);
        var liveRecent = _liveReadings.LatestSnapshot()
            .Where(reading => reading.Quality != ReadingQuality.SensorFault && reading.RecordedAt >= now.AddHours(-6))
            .Select(reading => new { reading.Metric, reading.Value, reading.RecordedAt });
        var latest = recent.Concat(liveRecent).GroupBy(reading => reading.Metric).ToDictionary(group => group.Key, group => group.OrderByDescending(reading => reading.RecordedAt).First());
        bool Healthy(SensorMetric metric, Guid? deviceId)
        {
            if (metric == SensorMetric.Vpd)
            {
                return Healthy(SensorMetric.Temperature, deviceId) && Healthy(SensorMetric.Humidity, deviceId);
            }

            var sensors = devices.SelectMany(device => device.Sensors).Where(sensor => sensor.Enabled && sensor.Installed && sensor.Metric == metric && (deviceId is null || sensor.DeviceId == deviceId)).ToList();
            return sensors.Count > 0 && sensors.All(sensor => string.IsNullOrEmpty(sensor.ActiveFault) && sensor.LastValidAt is DateTimeOffset seen && (now - seen).TotalSeconds <= policy.StaleFor(metric));
        }

        double? ValueOf(SensorMetric metric)
        {
            if (!Healthy(metric, null) || !latest.TryGetValue(metric, out var sample))
            {
                return null;
            }

            return (now - sample.RecordedAt).TotalSeconds <= policy.StaleFor(metric) ? sample.Value : null;
        }

        var ruleSignals = new List<RuleSignal>();
        foreach (var rule in rules)
        {
            var threshold = ResolveThreshold(rule.Anchor, rule.ThresholdParameterKey, rule.AbsoluteThreshold, setpoints);
            if (threshold is null)
            {
                continue;
            }

            var sensorInstalled = rule.Metric == SensorMetric.Vpd
                ? installed.Contains(SensorMetric.Temperature) && installed.Contains(SensorMetric.Humidity)
                : installed.Contains(rule.Metric);
            ruleSignals.Add(new RuleSignal(rule.Id, rule.TargetActuatorId, rule.Enabled, rule.Phase, rule.Metric, rule.Operator, threshold.Value, rule.DesiredOn, sensorInstalled, Healthy(rule.Metric, rule.SourceDeviceId), ValueOf(rule.Metric)));
        }

        var interlockSignals = new List<InterlockSignal>();
        foreach (var interlock in interlocks)
        {
            double? threshold = interlock.Threshold;
            var metricInstalled = false;
            var sourceHealthy = false;
            double? metricValue = null;
            if (interlock.Metric is SensorMetric metric)
            {
                threshold = ResolveThreshold(interlock.Anchor, interlock.ThresholdParameterKey, interlock.Threshold, setpoints);
                metricInstalled = metric == SensorMetric.Vpd
                    ? installed.Contains(SensorMetric.Temperature) && installed.Contains(SensorMetric.Humidity)
                    : installed.Contains(metric);
                sourceHealthy = Healthy(metric, null);
                metricValue = ValueOf(metric);
            }

            var deviceOnline = true;
            if (interlock.DeviceId is Guid deviceId)
            {
                var match = devices.FirstOrDefault(device => device.Id == deviceId);
                deviceOnline = match is not null && match.Status != DeviceStatus.Offline;
            }
            interlockSignals.Add(new InterlockSignal(interlock.Id, interlock.Name, interlock.Enabled, interlock.Priority, interlock.Kind, interlock.DeviceId, deviceOnline, interlock.TargetActuatorId, interlock.TargetActuatorKind, interlock.Metric, interlock.Operator, threshold, metricInstalled, sourceHealthy, metricValue, interlock.MaxRunSeconds));
        }

        var v2 = await _v2Timers.EvaluateAsync(now, cancellationToken);
        return new ControlSnapshot(now, local, isDay, devices, scheduleSignals, cycles.Select(cycle => ToCycleSignal(cycle, window, irrigations)).ToList(), shots.Select(shot => new OneShotSignal(shot.Id, shot.ActuatorId, shot.DesiredOn, shot.EndsAt, shot.CreatedAt, shot.CancelledAt, shot.Reason)).ToList(), overrides.Select(item => new ManualOverrideSignal(item.Id, item.ActuatorId, item.ForcedOn, item.ExpiresAt, item.CreatedAt, item.ClearedAt, item.Reason)).ToList(), ruleSignals, interlockSignals, v2);
    }

    private static DateTimeOffset? EngineExpires(Actuator actuator, ControlSnapshot snapshot, CommandSource source, DateTimeOffset now)
    {
        if (source == CommandSource.ManualOverride)
        {
            return snapshot.Overrides.Where(item => item.ActuatorId == actuator.Id && item.ClearedAt == null && (item.ExpiresAt == null || item.ExpiresAt > now))
                .OrderByDescending(item => item.CreatedAt)
                .Select(item => item.ExpiresAt)
                .FirstOrDefault();
        }

        if (source == CommandSource.OneShot)
        {
            return snapshot.Shots.Where(item => item.ActuatorId == actuator.Id && item.CancelledAt == null && item.EndsAt > now)
                .OrderByDescending(item => item.CreatedAt)
                .Select(item => (DateTimeOffset?)item.EndsAt)
                .FirstOrDefault();
        }

        return null;
    }

    private static int? Duration(ActuatorDecision decision, Actuator actuator, ControlSnapshot snapshot, DateTimeOffset now)
    {
        int? duration = null;
        if (decision.Source == CommandSource.OneShot)
        {
            var shot = snapshot.Shots.Where(item => item.ActuatorId == actuator.Id && item.CancelledAt is null && item.EndsAt > now).OrderByDescending(item => item.CreatedAt).FirstOrDefault();
            if (shot is not null)
            {
                duration = TimerMath.RemainingSeconds(shot.EndsAt, now);
            }
        }
        else if (decision.Source == CommandSource.Cycle)
        {
            foreach (var cycle in snapshot.Cycles.Where(item => item.ActuatorId == actuator.Id))
            {
                var phase = CycleMath.Evaluate(snapshot.Local, now, cycle);
                if (phase.On && phase.RemainingSeconds is int remaining)
                {
                    duration = remaining;
                }
            }
        }
        else if (decision.Source == CommandSource.TimerRule)
        {
            var timer = snapshot.V2Timers.FirstOrDefault(item => item.ActuatorId == actuator.Id);
            if (timer?.RemainingSeconds is int remaining)
            {
                duration = remaining;
            }
        }

        int? cap = actuator.MaxRunSeconds;
        foreach (var interlock in snapshot.Interlocks.Where(item => item.Enabled && item.Kind == InterlockKind.MaxRunTime && item.MaxRunSeconds is not null && (item.TargetActuatorId is null || item.TargetActuatorId == actuator.Id) && (item.TargetActuatorKind is null || item.TargetActuatorKind == actuator.Kind)))
        {
            cap = cap is null ? interlock.MaxRunSeconds : Math.Min(cap.Value, interlock.MaxRunSeconds!.Value);
        }

        if (cap is int seconds)
        {
            var elapsed = actuator.IsOn && actuator.TurnedOnAt is DateTimeOffset onAt ? (int)(now - onAt).TotalSeconds : 0;
            var left = Math.Max(1, seconds - Math.Max(0, elapsed));
            duration = duration is null ? left : Math.Min(duration.Value, left);
        }

        return duration is > 0 ? duration : null;
    }

    private async Task<List<SensorReading>> LatestReadingsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sensors = await db.Sensors.AsNoTracking().Where(sensor => sensor.Enabled && sensor.Installed).ToListAsync(cancellationToken);
        var readings = new List<SensorReading>();
        foreach (var sensor in sensors)
        {
            var reading = PreferLive(
                _liveReadings.LatestForSensor(sensor.Id),
                await db.Readings.AsNoTracking().Where(item => item.SensorId == sensor.Id).OrderByDescending(item => item.RecordedAt).FirstOrDefaultAsync(cancellationToken));
            if (reading is not null)
            {
                readings.Add(reading);
            }
        }

        var vpd = PreferLive(
            _liveReadings.LatestVpd() is SensorReading liveVpd && liveVpd.RecordedAt >= now.AddHours(-6) ? liveVpd : null,
            await db.Readings.AsNoTracking().Where(item => item.Metric == SensorMetric.Vpd && item.RecordedAt >= now.AddHours(-6)).OrderByDescending(item => item.RecordedAt).FirstOrDefaultAsync(cancellationToken));
        if (vpd is not null)
        {
            readings.Add(vpd);
        }

        return readings;
    }

    private static SensorReading? PreferLive(SensorReading? live, SensorReading? stored)
    {
        if (live is null)
        {
            return stored;
        }

        if (stored is null || live.RecordedAt >= stored.RecordedAt)
        {
            return live;
        }

        return stored;
    }

    private async Task<List<ParameterStatusDto>> ParameterStatusAsync(GrowSettings settings, List<Sensor> sensors, List<SensorReading> readings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        var installed = sensors.Where(sensor => sensor.Enabled && sensor.Installed).Select(sensor => sensor.Metric).ToHashSet();
        var isDay = await IsDayAsync(GrowClock.Local(now, settings.TimeZoneId), settings, cancellationToken);
        var alerts = await db.Alerts.AsNoTracking().Where(alert => alert.Active && alert.Key.StartsWith("crop:")).ToListAsync(cancellationToken);
        var list = new List<ParameterStatusDto>();
        foreach (var setpoint in setpoints.Values.OrderBy(item => item.ParameterKey))
        {
            var metric = ParameterSensors.PrimaryMetric(setpoint.ParameterKey);
            var active = ParameterSensors.IsMeasurable(setpoint.ParameterKey, installed);
            double? value = null;
            DateTimeOffset? recorded = null;
            if (setpoint.ParameterKey == "air_temp_24h_avg_c" && active)
            {
                var storedTemps = await db.Readings
                    .Where(item => item.Metric == SensorMetric.Temperature && item.Quality != ReadingQuality.SensorFault && item.RecordedAt >= now.AddHours(-24))
                    .Select(item => new { item.DeviceId, item.RecordedAt, item.Value })
                    .ToListAsync(cancellationToken);
                var liveTemps = _liveReadings.SamplesSince(now.AddHours(-24))
                    .Where(item => item.Metric == SensorMetric.Temperature && item.Quality != ReadingQuality.SensorFault)
                    .Select(item => new { item.DeviceId, item.RecordedAt, item.Value });
                var temps = storedTemps.Concat(liveTemps)
                    .GroupBy(item => (item.DeviceId, item.RecordedAt, item.Value))
                    .Select(group => group.First().Value)
                    .ToList();
                value = temps.Count == 0 ? null : temps.Average();
                recorded = value is null ? null : now;
            }
            else if (metric is SensorMetric measured)
            {
                var reading = readings.Where(item => item.Metric == measured && item.Quality != ReadingQuality.SensorFault).OrderByDescending(item => item.RecordedAt).FirstOrDefault();
                value = reading?.Value;
                recorded = reading?.RecordedAt;
            }

            var alert = alerts.FirstOrDefault(item => item.Key == "crop:" + setpoint.ParameterKey);
            list.Add(new ParameterStatusDto
            {
                Key = setpoint.ParameterKey,
                Label = setpoint.Label,
                Unit = setpoint.Unit,
                StageKey = FixedTargets.StageKey,
                Active = active,
                InactiveReason = active ? null : "No sensor is installed for this parameter.",
                AppliesNow = active && ParameterSensors.PhaseApplies(ParameterSensors.PhaseOf(setpoint.ParameterKey), isDay),
                Value = value,
                RecordedAt = recorded,
                Severity = !active ? "inactive" : alert is null ? "ok" : ApiTextMaps.Camel(alert.Severity),
                Target = setpoint.Target,
                RangeLow = setpoint.RangeLow,
                RangeHigh = setpoint.RangeHigh,
                WarnLow = setpoint.WarnLow,
                WarnHigh = setpoint.WarnHigh,
                CritLow = setpoint.CritLow,
                CritHigh = setpoint.CritHigh,
                Basis = setpoint.Basis
            });
        }

        return list;
    }

    private async Task<bool> IsDayAsync(LocalClock local, GrowSettings settings, CancellationToken cancellationToken)
    {
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        var window = PhotoperiodWindow.FromHours(settings.PhotoperiodStart, setpoints.GetValueOrDefault("photoperiod_h")?.Target ?? 16);
        var lights = await db.Actuators.AsNoTracking().Where(actuator => actuator.Kind == ActuatorKind.Light).Select(actuator => actuator.Id).ToListAsync(cancellationToken);
        var schedules = await db.Schedules.AsNoTracking().Where(schedule => schedule.Enabled && lights.Contains(schedule.ActuatorId)).ToListAsync(cancellationToken);
        return DayPhaseResolver.IsDay(local, schedules.Select(schedule => ToScheduleSignal(schedule, window)));
    }

    private async Task<List<ActuatorDto>> ActuatorDtosAsync(DateTimeOffset now, LocalClock local, CancellationToken cancellationToken)
    {
        var actuators = await db.Actuators.AsNoTracking().OrderBy(actuator => actuator.RelayIndex).ToListAsync(cancellationToken);
        var settings = await SettingsAsync(cancellationToken);
        var timers = await TimerDtosAsync(now, local, settings, cancellationToken);
        var latches = await db.SafetyLatches.AsNoTracking().Where(latch => latch.State != LatchState.Cleared).ToListAsync(cancellationToken);
        var reservoirInstalled = await ReservoirInstalledAsync(cancellationToken);
        return actuators.Select(actuator => MapActuator(
            actuator,
            timers.FirstOrDefault(timer => timer.ActuatorId == actuator.Id && timer.Kind == "oneShot") ?? timers.FirstOrDefault(timer => timer.ActuatorId == actuator.Id && timer.Kind == "cycle"),
            timers.FirstOrDefault(timer => timer.ActuatorId == actuator.Id && timer.Kind == "override"),
            timers.FirstOrDefault(timer => timer.ActuatorId == actuator.Id && timer.Kind == "cycle"),
            HeldReasonFor(actuator, latches, reservoirInstalled))).ToList();
    }

    private async Task<List<TimerDto>> TimerDtosAsync(DateTimeOffset now, LocalClock local, GrowSettings settings, CancellationToken cancellationToken)
    {
        var names = await db.Actuators.AsNoTracking().ToDictionaryAsync(actuator => actuator.Id, actuator => actuator.Name, cancellationToken);
        var shots = await db.OneShots.AsNoTracking().Where(shot => shot.CancelledAt == null && shot.EndsAt > now).ToListAsync(cancellationToken);
        var overrides = await db.Overrides.AsNoTracking().Where(item => item.ClearedAt == null && (item.ExpiresAt == null || item.ExpiresAt > now)).ToListAsync(cancellationToken);
        var signals = await CycleSignalsAsync(settings, local, cancellationToken);
        var timers = new List<TimerDto>();
        timers.AddRange(shots.Select(shot => MapShot(shot, names.GetValueOrDefault(shot.ActuatorId) ?? "", now)));
        timers.AddRange(overrides.Select(item => MapOverride(item, names.GetValueOrDefault(item.ActuatorId) ?? "", now)));
        foreach (var cycle in await db.Cycles.AsNoTracking().Where(cycle => cycle.Enabled).ToListAsync(cancellationToken))
        {
            var signal = signals.FirstOrDefault(item => item.Id == cycle.Id);
            if (signal is null)
            {
                continue;
            }

            var phase = CycleMath.Evaluate(local, now, signal);
            timers.Add(new TimerDto
            {
                Kind = "cycle",
                Id = cycle.Id,
                ActuatorId = cycle.ActuatorId,
                ActuatorName = names.GetValueOrDefault(cycle.ActuatorId) ?? "",
                DesiredOn = phase.On,
                RemainingSeconds = phase.RemainingSeconds,
                Phase = phase.InWindow ? phase.On ? "on" : "off" : "outside",
                PhaseRemainingSeconds = phase.RemainingSeconds,
                Enabled = true
            });
        }

        return timers;
    }

    private async Task<List<CycleSignal>> CycleSignalsAsync(GrowSettings settings, LocalClock local, CancellationToken cancellationToken)
    {
        _ = local;
        var setpoints = await LiveSetpointsAsync(cancellationToken);
        var window = PhotoperiodWindow.FromHours(settings.PhotoperiodStart, setpoints.GetValueOrDefault("photoperiod_h")?.Target ?? 16);
        var irrigations = Math.Max(1, (int)Math.Round(setpoints.GetValueOrDefault("irrigations_per_day")?.Target ?? 6));
        var cycles = await db.Cycles.AsNoTracking().Where(cycle => cycle.Enabled).ToListAsync(cancellationToken);
        return cycles.Select(cycle => ToCycleSignal(cycle, window, irrigations)).ToList();
    }

    private Task<Dictionary<string, ParameterSetpoint>> LiveSetpointsAsync(CancellationToken cancellationToken)
        => SetpointsAsync(FixedTargets.StageKey, cancellationToken);

    private async Task<Dictionary<string, ParameterSetpoint>> SetpointsAsync(string stageKey, CancellationToken cancellationToken)
    {
        var stages = await db.Stages.AsNoTracking().Include(stage => stage.Setpoints).Where(stage => stage.Key == stageKey || stage.Key == "independent").ToListAsync(cancellationToken);
        var map = new Dictionary<string, ParameterSetpoint>(StringComparer.Ordinal);
        foreach (var setpoint in stages.Where(stage => stage.Key == "independent").SelectMany(stage => stage.Setpoints))
        {
            map[setpoint.ParameterKey] = setpoint;
        }

        foreach (var setpoint in stages.Where(stage => stage.Key == stageKey).SelectMany(stage => stage.Setpoints))
        {
            map[setpoint.ParameterKey] = setpoint;
        }

        return map;
    }

    private static double? ResolveThreshold(ThresholdAnchor anchor, string? key, double? absolute, IReadOnlyDictionary<string, ParameterSetpoint> setpoints)
    {
        if (anchor == ThresholdAnchor.Absolute || string.IsNullOrWhiteSpace(key) || !setpoints.TryGetValue(key, out var setpoint))
        {
            return absolute;
        }

        return anchor switch
        {
            ThresholdAnchor.RangeHigh => setpoint.RangeHigh,
            ThresholdAnchor.RangeLow => setpoint.RangeLow,
            ThresholdAnchor.WarningHigh => setpoint.WarnHigh,
            ThresholdAnchor.WarningLow => setpoint.WarnLow,
            ThresholdAnchor.CriticalHigh => setpoint.CritHigh,
            ThresholdAnchor.CriticalLow => setpoint.CritLow,
            ThresholdAnchor.Target => setpoint.Target,
            _ => absolute
        };
    }

    private async Task RaiseAlertAsync(
        string key,
        AlertSeverity severity,
        AlertCategory category,
        string message,
        double? value,
        double? threshold,
        Guid? deviceId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        string? title = null,
        string? detail = null,
        string? parameterKey = null,
        string? unit = null,
        string? direction = null,
        string? targetText = null)
    {
        var existing = await db.Alerts.FirstOrDefaultAsync(alert => alert.Active && alert.Key == key, cancellationToken);
        if (existing is not null)
        {
            var changed = existing.Severity != severity;
            existing.Severity = severity;
            existing.Message = message;
            existing.Value = value;
            if (threshold is not null)
            {
                existing.Threshold = threshold;
            }

            existing.Title = title ?? existing.Title;
            existing.Detail = detail ?? existing.Detail;
            existing.Direction = direction ?? existing.Direction;
            existing.TargetText = targetText ?? existing.TargetText;
            existing.ParameterKey ??= parameterKey;
            existing.Unit ??= unit;
            if (changed)
            {
                await OpenSeveritySpanAsync(existing, severity, now, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await _live.AlertAsync(MapAlert(existing, now), cancellationToken);
            return;
        }

        var created = new AlertEvent
        {
            Severity = severity,
            Category = category,
            Key = key,
            Message = message,
            Value = value,
            Threshold = threshold,
            DeviceId = deviceId,
            CreatedAt = now,
            Active = true,
            Title = title,
            Detail = detail,
            ParameterKey = parameterKey,
            Unit = unit,
            Direction = direction,
            TargetText = targetText
        };
        db.Alerts.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        await OpenSeveritySpanAsync(created, severity, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await _live.AlertAsync(MapAlert(created, now), cancellationToken);
    }

    private async Task OpenSeveritySpanAsync(AlertEvent alert, AlertSeverity severity, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (severity is not (AlertSeverity.Warning or AlertSeverity.Critical))
        {
            return;
        }

        var open = await db.AlertSeveritySpans.Where(span => span.AlertId == alert.Id && span.EndedAt == null).ToListAsync(cancellationToken);
        if (open.Any(span => span.Severity == severity))
        {
            return;
        }

        foreach (var span in open)
        {
            span.EndedAt = now;
        }

        db.AlertSeveritySpans.Add(new AlertSeveritySpan
        {
            AlertId = alert.Id,
            ParameterKey = alert.ParameterKey,
            Severity = severity,
            StartedAt = now
        });
    }

    private async Task ClearAlertAsync(string key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.Alerts.Where(alert => alert.Active && alert.Key == key).ToListAsync(cancellationToken);
        if (existing.Count == 0)
        {
            return;
        }

        foreach (var alert in existing)
        {
            alert.Active = false;
            alert.ClearedAt = now;
            var open = await db.AlertSeveritySpans.Where(span => span.AlertId == alert.Id && span.EndedAt == null).ToListAsync(cancellationToken);
            foreach (var span in open)
            {
                span.EndedAt = now;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var alert in existing)
        {
            await _live.AlertAsync(MapAlert(alert), cancellationToken);
        }
    }

    private async Task WriteMemoryAsync(string key, AlarmMemory memory, DateTimeOffset now, Dictionary<string, AlarmMemoryRow> cache, CancellationToken cancellationToken)
    {
        if (!cache.TryGetValue(key, out var row))
        {
            row = new AlarmMemoryRow { Key = key };
            db.AlarmMemory.Add(row);
            cache[key] = row;
        }

        row.Severity = (int)memory.Severity;
        row.Direction = (int)memory.Direction;
        row.WarningSince = memory.WarningSince;
        row.CriticalSince = memory.CriticalSince;
        row.UpdatedAt = now;
        await Task.CompletedTask;
        _ = cancellationToken;
    }

    private static (double? Min, double? Max) EffectiveRange(Sensor sensor, SensorFaultPolicy policy)
    {
        var (min, max) = policy.PlausibleFor(sensor.Metric);
        if (sensor.PhysicalMin is double lower)
        {
            min = min is double existing ? Math.Max(existing, lower) : lower;
        }

        if (sensor.PhysicalMax is double upper)
        {
            max = max is double existing ? Math.Min(existing, upper) : upper;
        }

        return (min, max);
    }

    private static ScheduleSignal ToScheduleSignal(Schedule schedule, (TimeOnly Start, TimeOnly End) window)
    {
        var start = schedule.FollowsPhotoperiod ? window.Start : schedule.StartLocal;
        var end = schedule.FollowsPhotoperiod ? window.End : schedule.EndLocal;
        return new ScheduleSignal(schedule.Id, schedule.ActuatorId, schedule.Enabled, schedule.Days, start, end, schedule.DesiredOn);
    }

    private static CycleSignal ToCycleSignal(CycleTimer cycle, (TimeOnly Start, TimeOnly End) window, int irrigations)
    {
        var start = cycle.FollowLightWindow ? window.Start : cycle.WindowStart;
        var end = cycle.FollowLightWindow ? window.End : cycle.WindowEnd;
        var off = cycle.OffSeconds;
        if (cycle.LinkIrrigationCount && start is TimeOnly windowStart && end is TimeOnly windowEnd)
        {
            off = IrrigationCycle.OffSeconds(ScheduleWindow.DurationSeconds(windowStart, windowEnd), irrigations, cycle.OnSeconds);
        }

        return new CycleSignal(cycle.Id, cycle.ActuatorId, cycle.Enabled, cycle.OnSeconds, off, start, end, cycle.Days, cycle.AnchorUtc);
    }

    private static DeviceDto MapDevice(Device device) => new()
    {
        Id = device.Id,
        Name = device.Name,
        Role = ApiTextMaps.RoleToken(device.Role),
        NodeId = device.NodeId,
        Host = device.Host,
        MacAddress = device.MacAddress,
        FirmwareVersion = device.FirmwareVersion,
        Status = ApiTextMaps.Camel(device.Status),
        Online = device.Status == DeviceStatus.Online,
        LastSeenAt = device.LastSeenAt,
        ReportedIp = device.ReportedIp,
        WifiSignalDbm = device.WifiSignalDbm,
        UptimeSeconds = device.UptimeSeconds,
        Capabilities = ReadCapabilities(device.CapabilitiesJson)
    };

    private static List<string> ReadCapabilities(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private ReadingDto MapReading(SensorReading reading)
    {
        var dto = new ReadingDto
        {
            DeviceId = reading.DeviceId,
            Metric = SensorMetricParser.Canonical(reading.Metric),
            Value = reading.Value,
            Unit = reading.Unit,
            RecordedAt = reading.RecordedAt,
            Quality = reading.Quality == ReadingQuality.SensorFault ? "sensorFault" : "valid",
            Derived = reading.Quality == ReadingQuality.Derived || reading.Source == ReadingSource.Derived
        };
        if (reading.Metric == SensorMetric.AirQuality && reading.SensorId is Guid sensorId && reading.Quality != ReadingQuality.SensorFault)
        {
            var advisory = _airQuality.Snapshot(sensorId, time.GetUtcNow());
            dto.SmoothedValue = advisory.SmoothedValue;
            dto.Baseline24h = advisory.Baseline24h;
            dto.PercentOfBaseline = advisory.PercentOfBaseline;
            dto.AdvisoryState = advisory.AdvisoryState;
        }

        return dto;
    }

    private async Task<ActuatorDto> MapLiveActuatorAsync(Actuator actuator, DateTimeOffset now, string? heldReason, CancellationToken cancellationToken)
    {
        var settings = await SettingsAsync(cancellationToken);
        var timers = await TimerDtosAsync(now, GrowClock.Local(now, settings.TimeZoneId), settings, cancellationToken);
        var manual = timers.FirstOrDefault(timer => timer.ActuatorId == actuator.Id && timer.Kind == "override");
        var cycle = timers.FirstOrDefault(timer => timer.ActuatorId == actuator.Id && timer.Kind == "cycle");
        var shot = timers.FirstOrDefault(timer => timer.ActuatorId == actuator.Id && timer.Kind == "oneShot");
        return MapActuator(actuator, shot ?? cycle, manual, cycle, heldReason);
    }

    private static ActuatorDto MapActuator(Actuator actuator, TimerDto? timer, TimerDto? manual = null, TimerDto? cycle = null, string? heldReason = null) => new()
    {
        Id = actuator.Id,
        DeviceId = actuator.DeviceId,
        Kind = ApiTextMaps.Camel(actuator.Kind),
        Name = actuator.Name,
        RelayIndex = actuator.RelayIndex,
        On = actuator.IsOn,
        Source = actuator.LastCommandSource is CommandSource source ? ApiTextMaps.Camel(source) : null,
        Reason = actuator.LastCommandReason,
        TurnedOnAt = actuator.TurnedOnAt,
        MaxRunSeconds = actuator.MaxRunSeconds,
        Timer = timer,
        Mode = manual is null ? "auto" : "manual",
        Override = manual is null ? null : new ActuatorOverrideDto
        {
            On = manual.DesiredOn == true,
            EndsAt = manual.EndsAt,
            RemainingSeconds = manual.RemainingSeconds,
            UntilAuto = manual.UntilAuto
        },
        Cycle = cycle is null ? null : new ActuatorCycleDto
        {
            Phase = cycle.Phase,
            RemainingSeconds = cycle.RemainingSeconds,
            NextChangeAt = cycle.RemainingSeconds is int seconds ? DateTimeOffset.UtcNow.AddSeconds(seconds) : null
        },
        Held = heldReason is not null || actuator.MaxRunLatched,
        HeldReason = heldReason ?? (actuator.MaxRunLatched ? HomePresentation.HeldReason(null, true) : null)
    };

    private static TimerDto MapOverride(ManualOverride item, string name, DateTimeOffset now) => new()
    {
        Kind = "override",
        Id = item.Id,
        ActuatorId = item.ActuatorId,
        ActuatorName = name,
        DesiredOn = item.ForcedOn,
        EndsAt = item.ExpiresAt,
        RemainingSeconds = item.ExpiresAt is DateTimeOffset ends ? TimerMath.RemainingSeconds(ends, now) : null,
        UntilAuto = item.ExpiresAt is null,
        Enabled = true,
        Reason = item.Reason
    };

    private static TimerDto MapShot(OneShotTimer shot, string name, DateTimeOffset now) => new()
    {
        Kind = "oneShot",
        Id = shot.Id,
        ActuatorId = shot.ActuatorId,
        ActuatorName = name,
        DesiredOn = shot.DesiredOn,
        EndsAt = shot.EndsAt,
        RemainingSeconds = TimerMath.RemainingSeconds(shot.EndsAt, now),
        Enabled = true,
        Reason = shot.Reason
    };

    private static ScheduleDto MapSchedule(Schedule schedule) => new()
    {
        Id = schedule.Id,
        Name = schedule.Name,
        ActuatorId = schedule.ActuatorId,
        Enabled = schedule.Enabled,
        Days = ApiTextMaps.FormatDays(schedule.Days),
        Start = schedule.StartLocal.ToString("HH:mm"),
        End = schedule.EndLocal.ToString("HH:mm"),
        DesiredOn = schedule.DesiredOn,
        FollowsPhotoperiod = schedule.FollowsPhotoperiod
    };

    private static CycleDto MapCycle(CycleTimer cycle, IReadOnlyList<CycleSignal> signals, LocalClock local, DateTimeOffset now)
    {
        var signal = signals.FirstOrDefault(item => item.Id == cycle.Id);
        CyclePhase? phase = signal is null ? null : CycleMath.Evaluate(local, now, signal);
        return new CycleDto
        {
            Id = cycle.Id,
            Name = cycle.Name,
            ActuatorId = cycle.ActuatorId,
            Enabled = cycle.Enabled,
            OnSeconds = cycle.OnSeconds,
            OffSeconds = signal?.OffSeconds ?? cycle.OffSeconds,
            WindowStart = (signal?.WindowStart ?? cycle.WindowStart)?.ToString("HH:mm"),
            WindowEnd = (signal?.WindowEnd ?? cycle.WindowEnd)?.ToString("HH:mm"),
            Days = ApiTextMaps.FormatDays(cycle.Days),
            FollowLightWindow = cycle.FollowLightWindow,
            LinkIrrigationCount = cycle.LinkIrrigationCount,
            Phase = phase is null ? null : phase.Value.InWindow ? phase.Value.On ? "on" : "off" : "outside",
            RemainingSeconds = phase?.RemainingSeconds
        };
    }

    private static RuleDto MapRule(AutomationRule rule, double? resolved) => new()
    {
        Id = rule.Id,
        Name = rule.Name,
        Enabled = rule.Enabled,
        TargetActuatorId = rule.TargetActuatorId,
        Phase = ApiTextMaps.Camel(rule.Phase),
        Metric = SensorMetricParser.Canonical(rule.Metric),
        SourceDeviceId = rule.SourceDeviceId,
        Operator = ApiTextMaps.Camel(rule.Operator),
        Anchor = ApiTextMaps.Camel(rule.Anchor),
        ThresholdParameterKey = rule.ThresholdParameterKey,
        AbsoluteThreshold = rule.AbsoluteThreshold,
        ResolvedThreshold = resolved,
        DesiredOn = rule.DesiredOn
    };

    private static InterlockDto MapInterlock(SafetyInterlock interlock) => new()
    {
        Id = interlock.Id,
        Name = interlock.Name,
        Enabled = interlock.Enabled,
        Priority = interlock.Priority,
        Kind = ApiTextMaps.Camel(interlock.Kind),
        DeviceId = interlock.DeviceId,
        TargetActuatorId = interlock.TargetActuatorId,
        TargetActuatorKind = interlock.TargetActuatorKind is ActuatorKind kind ? ApiTextMaps.Camel(kind) : null,
        Metric = interlock.Metric is SensorMetric metric ? SensorMetricParser.Canonical(metric) : null,
        Operator = interlock.Operator is ComparisonOperator op ? ApiTextMaps.Camel(op) : null,
        Anchor = ApiTextMaps.Camel(interlock.Anchor),
        ThresholdParameterKey = interlock.ThresholdParameterKey,
        Threshold = interlock.Threshold,
        MaxRunSeconds = interlock.MaxRunSeconds
    };

    private static AlertDto MapAlert(AlertEvent alert, DateTimeOffset? now = null) => new()
    {
        Id = alert.Id,
        Severity = ApiTextMaps.Camel(alert.Severity),
        Category = ApiTextMaps.Camel(alert.Category),
        Key = alert.Key,
        Message = alert.Message,
        Value = alert.Value,
        Threshold = alert.Threshold,
        DeviceId = alert.DeviceId,
        CreatedAt = alert.CreatedAt,
        AcknowledgedAt = alert.AcknowledgedAt,
        ClearedAt = alert.ClearedAt,
        Active = alert.Active,
        Title = string.IsNullOrWhiteSpace(alert.Title) ? alert.Message : alert.Title,
        Detail = alert.Detail,
        ParameterKey = alert.ParameterKey,
        Unit = alert.Unit,
        Direction = alert.Direction,
        Note = alert.Note,
        AcknowledgedBy = alert.AcknowledgedBy,
        TargetText = AlertCopy.WithoutStage(alert.TargetText),
        DurationSeconds = alert.ClearedAt is DateTimeOffset cleared
            ? (cleared - alert.CreatedAt).TotalSeconds
            : now is DateTimeOffset clock ? (clock - alert.CreatedAt).TotalSeconds : null
    };

    private static (Guid? Id, string? Name, bool? DesiredOn) WinningRule(Actuator actuator, ControlSnapshot snapshot, ActuatorDecision decision)
    {
        var timer = snapshot.V2Timers.FirstOrDefault(item => item.ActuatorId == actuator.Id && item.Owns);
        if (timer?.RuleId is Guid timerId)
        {
            return (timerId, timer.RuleName, timer.DesiredOn);
        }

        if (decision.Source is CommandSource.Automation or CommandSource.FailSafe)
        {
            var match = snapshot.Rules
                .Where(rule => rule.Enabled && rule.TargetActuatorId == actuator.Id && rule.SensorInstalled)
                .OrderBy(rule => rule.DesiredOn)
                .FirstOrDefault();
            if (match is not null)
            {
                return (match.Id, null, match.DesiredOn);
            }
        }

        return (null, null, null);
    }

    private async Task RecordRuleOutcomeAsync(
        (Guid? Id, string? Name, bool? DesiredOn) rule,
        string actuator,
        ActuatorDecision decision,
        string? latchReason,
        bool issued,
        bool success,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (rule.Id is null)
        {
            return;
        }

        try
        {
            await RecordRuleOutcomeCoreAsync(rule, actuator, decision, latchReason, issued, success, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Rule history recording failed. Control continues.");
        }
    }

    private async Task RecordRuleOutcomeCoreAsync(
        (Guid? Id, string? Name, bool? DesiredOn) rule,
        string actuator,
        ActuatorDecision decision,
        string? latchReason,
        bool issued,
        bool success,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var desired = rule.DesiredOn ?? decision.DesiredOn ?? false;
        string result;
        string? reason = null;
        if (issued && !success)
        {
            result = "failed";
            reason = latchReason;
        }
        else if (latchReason is not null || decision.Source is CommandSource.Interlock or CommandSource.ManualOverride or CommandSource.OneShot or CommandSource.SafeOff)
        {
            result = "skipped";
            reason = latchReason ?? decision.Reason;
        }
        else if (decision.Source == CommandSource.Automation
            && decision.Reason.Contains("none are asserting", StringComparison.Ordinal))
        {
            result = "skipped";
            reason = "condition false";
        }
        else
        {
            result = "fired";
        }

        var name = rule.Name;
        if (string.IsNullOrWhiteSpace(name) && rule.Id is Guid id)
        {
            name = await db.Rules.AsNoTracking().Where(item => item.Id == id).Select(item => item.Name).FirstOrDefaultAsync(cancellationToken);
        }

        await _reports.RecordRuleAsync(rule.Id, name, actuator, desired, result, reason, now, cancellationToken);
    }

    private sealed record ControlSnapshot(
        DateTimeOffset Now,
        LocalClock Local,
        bool IsDay,
        List<Device> Devices,
        List<ScheduleSignal> Schedules,
        List<CycleSignal> Cycles,
        List<OneShotSignal> Shots,
        List<ManualOverrideSignal> Overrides,
        List<RuleSignal> Rules,
        List<InterlockSignal> Interlocks,
        IReadOnlyList<V2TimerSignal> V2Timers);

    private sealed record IngestResult(List<SensorReading> Changed);
}

public static class GrowClock
{
    public static LocalClock Local(DateTimeOffset utc, string timeZoneId)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            zone = TimeZoneInfo.Utc;
        }

        var local = TimeZoneInfo.ConvertTime(utc, zone);
        return new LocalClock(DateOnly.FromDateTime(local.DateTime), TimeOnly.FromDateTime(local.DateTime), local.DayOfWeek);
    }

    public static TimeZoneInfo Zone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}
