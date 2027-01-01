# HTTP API

JSON is camelCase. Timestamps are UTC ISO-8601. Enums are camelCase strings in the response body.

The browser UI is not part of this service. Send `X-Api-Key` on `/api/*` except the two device push routes, which use `X-Device-Key`. `/health` and `/swagger` are anonymous. Swagger UI Authorize accepts both headers and applies `X-Device-Key` to `POST /api/devices/{id}/heartbeat` and `POST /api/devices/{id}/readings`. SignalR at `/hubs/live` accepts the API key in the `X-Api-Key` header or in the `access_token` or `apiKey` query string.

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/health` | Process and database health |
| GET | `/api/capabilities` | Report sources the desktop Reports tab can query. See [REPORTS-API.md](REPORTS-API.md) |
| GET | `/api/dashboard` | Stage, day/night, latest readings, parameters, actuators, active alerts, plus the Home fields below |
| GET | `/api/metrics` | Sensor inventory. `installed` comes from sensor rows and is separate from `state` (`notInstalled`, `noData`, `offline`, `fault`, `ok`). Includes `dli`, which stays not installed |
| GET | `/api/readings/current` | Latest live sample per sensor, plus derived VPD. Metric names are camelCase (`dissolvedOxygen`). Values come from the in-memory live store as soon as a poll or push arrives, including before the hourly SQLite write |
| GET | `/api/history?metric&from&to&bucket=hour\|raw\|day&deviceId&range=24h\|7d\|30d&day=rolling\|calendar` | Hourly min/max/avg, daily buckets, or raw points. `range` selects the window and ignores `from`/`to`. For `24h`, `day=calendar` is the local civil day in `America/Chicago`; every other range stays rolling. The default day mode is rolling. Omitting `range` keeps the old `from`/`to` behavior and leaves `range` and `day` null. Unknown metric, range, or day is 400. A known metric with no samples is 200 and an empty point list. The body adds `summary`, `bands`, and `actuatorRuns` |
| GET | `/api/history/export.csv` | The same query as history, as `text/csv` with columns `time,value,min,max,average,sampleCount` |
| GET, POST | `/api/devices` | List, register. The create response is the only time `deviceKey` is returned |
| GET, PUT | `/api/devices/{id}` | Read or update name, host, firmware, config |
| GET | `/api/devices/{id}/health` | Last seen, RSSI, uptime, firmware |
| POST | `/api/devices/{id}/heartbeat` | Device key. Updates presence. Optional `relays` array: `{ channel, on, remainingSec, reason, mismatch }`. A reported `on` that differs from stored state updates SQLite and broadcasts `ActuatorStateChanged`. `mismatch: true` raises an actuator alert |
| POST | `/api/devices/{id}/readings` | Device key. Push samples into the live store. `air_quality` is metric `airQuality` with unit `counts`. `value: null` or a non-empty `error` (including `warming up` and `dht read failed`) records the failure and inserts no number. SQLite receives the live snapshot once per hour |
| GET | `/api/devices/rssi-history` | Paged RSSI samples from heartbeats and polls. See [REPORTS-API.md](REPORTS-API.md) |
| GET | `/api/devices/discovery` | Stub status |
| POST | `/api/devices/discover` | Records a manual scan request |
| GET | `/api/actuators` | Relay state, active timer, `mode` (`auto` or `manual`), `override`, `cycle`, `held`, and `heldReason` |
| GET | `/api/actuators/commands` | Paged relay command log for Reports. See [REPORTS-API.md](REPORTS-API.md) |
| GET | `/api/actuators/{id}/history?from&to` | On intervals for one actuator. `from` defaults to 24 hours ago |
| POST | `/api/actuators/{id}/commands` | One-shot `{ on, durationSeconds, reason }`. Duration is 1 second to 24 hours. An on command is 409 while a safety latch is holding the pump |
| POST, DELETE | `/api/actuators/{id}/override` | Manual override. Omit `durationSeconds` for 30 minutes, send `3600` for 1 hour, or `untilAuto: true` for no end time. A positive duration still has to be from 1 second to 24 hours. `DELETE` returns the output to Auto. An override does not hide alarms, and a safety latch still blocks a pump-on override |
| GET | `/api/timers` | Active one-shots, overrides, and cycle phase with remaining seconds |
| POST | `/api/actuators/{id}/timer/extend` | `{ additionalSeconds }` added to the existing end |
| DELETE | `/api/actuators/{id}/timer` | Cancel the one-shot and re-dispatch |
| * | `/api/schedules`, `/api/cycles`, `/api/automation-rules`, `/api/interlocks` | Create, list, update, delete |
| GET | `/api/profile` | The fixed target set: the fruiting profile, including day and night rows. This is what Home and Trends use |
| PUT | `/api/profile/setpoints` | Save bounds on the fruiting profile. Same body as a stage save |
| POST | `/api/profile/restore-defaults` | Restore the fruiting profile from the embedded file |
| GET | `/api/stages`, `/api/stages/{key}`, `/api/stages/active` | Every stored stage remains readable. A stage includes `shortName`. Each setpoint includes `basisBadge` (`Source`, `Adapted`, `Derived`, `EJ`), `applies` (`day`, `night`, `always`), `alarmWhenWarning`, `alarmWhenCritical`, `lowSideAlarmActiveWhen`, `sources`, and `isCustomized` |
| PUT | `/api/stages/{key}/setpoints` | Replace the listed bounds on that stored stage. Null clears that bound. Low must not exceed high, and critical low through critical high must stay in order. Sets `isCustomized` |
| POST | `/api/stages/{key}/restore-defaults` | Copy numeric bounds back from the embedded file and clear `isCustomized` |
| PUT | `/api/stages/active` | `{ stageKey, cultivarType }` |
| GET | `/api/stages/history` | Paged grow-stage history for Reports. See [REPORTS-API.md](REPORTS-API.md) |
| POST | `/api/stages` | Close the open stage and open `{ stage, startedAt, note }`. See [REPORTS-API.md](REPORTS-API.md) |
| GET | `/api/alerts?activeOnly=true&status=active\|history&category&severity&sort=createdAt\|severity&page&pageSize` | Alert log. The body stays a JSON array. `X-Total-Count`, `X-Page`, and `X-Page-Size` carry the page. Default is page 1, 200 rows, newest first. Rows include `title`, `detail`, `note`, `parameterKey`, `unit`, `direction`, `targetText`, `stage`, and `durationSeconds`. `maintenance` is a severity and a category |
| POST | `/api/alerts/acknowledge-all` | Acknowledge every active unacknowledged alert. Returns `{ acknowledged }` |
| POST | `/api/alerts/{id}/acknowledge` | Mark one alert acknowledged |
| PUT | `/api/alerts/{id}/note` | `{ note, by }` |
| GET | `/api/safety/latches` | Latch rows. Empty until a latch is recorded. A latch is not seeded |
| POST | `/api/safety/latches/{nodeId}/{cutoffId}/ack` | `{ commandId, by, note }`. See latch rules below |
| GET | `/api/calibrations` | Calibration records, newest first |
| GET | `/api/calibrations/due` | Records whose `nextDueUtc` is within 7 days, including overdue. An overdue latest record raises a maintenance alert |
| GET, POST | `/api/sensors/{nodeId}/{sensorId}/calibrations` | Records for one stable sensor id, such as `climate-01` / `dht11-01` or `climate-01` / `ezo-ph-01`. `kind`, `performedBy`, and `result` are required |
| GET | `/api/calibration-wizard` | Atlas EZO pH catalog: Prepare, Mid 7.00, Low 4.00, optional High 10.00, Finish. `temperatureCompensated` is false. Capture only logs a record |
| POST | `/api/calibration-wizard/session` | Start a session, or return the one already in progress. Pauses dosing without touching the restart lock |
| GET | `/api/calibration-wizard/session` | The in-progress session, including the current step and pH stability. 404 when none is in progress |
| POST | `/api/calibration-wizard/session/advance` | Move to the next step. Mid, low, and high log a calibration point first |
| POST | `/api/calibration-wizard/session/skip` | Skip the optional high point. 409 on any other step |
| POST | `/api/calibration-wizard/session/cancel` | Cancel the session and release the dosing pause |
| POST | `/api/calibration-wizard/session/finish` | Finish from the last step and release the dosing pause |
| GET, PUT | `/api/settings/relay-wattage` | Per-relay wattage in SQLite. See [REPORTS-API.md](REPORTS-API.md) |
| GET | `/api/system/status` | The touchscreen snapshot. Includes `serverVersion` and `time`. Devices include `nodeId` |
| GET | `/api/system/time` | Server UTC, timezone, offset, and NTP/manual source |
| PUT | `/api/system/time` | Set timezone, switch to NTP, or set a manual UTC time. Broadcasts `TimeUpdated` and `SystemStatusUpdated` |
| POST | `/api/system/host-metrics` | Push-mode ingest of the Flask document. 409 unless `HostMetrics:Source` is `Push` |
| GET | `/api/ui/snapshot` | Full UI reload document: stage, setpoints, schedules, cycles, alarms and acknowledgements, timers, readings, latches, calibrations, dosing lock, actuators, and desired state. `snapshotSeq` increases when the server restarts or recorded state changes. `ETag` is that sequence |
| POST | `/api/ui/restart-event` | Record a UI restart. Reasons: `normal_exit`, `crash`, `killed`, `os_restart`, `unknown`. This does not change control state |
| GET | `/api/system/restarts` | Restart log, newest first |
| GET | `/api/nodes/{nodeId}/desired-state` | Desired outputs, latches, revision, and offline policy. `ETag` is the revision. `If-None-Match` returns 304 |
| GET | `/api/dosing` | Dose counters, the restart lockout, and `calibrationPaused` / `calibrationPauseReason` / `calibrationPausedUtc`. No dose is delivered by this API |
| GET, POST | `/api/dosing/records` | Manual dosing log for Reports. See [REPORTS-API.md](REPORTS-API.md) |
| GET, POST | `/api/harvests` | Harvest log for Reports. See [REPORTS-API.md](REPORTS-API.md) |
| PUT, DELETE | `/api/harvests/{id}` | Update or delete one harvest |
| GET | `/api/camera/config` | Camera flags and stream URLs. Never returns username or password |
| GET | `/api/camera/stream` | Authenticated reverse proxy of `Camera:UpstreamStreamUrl`. 503 JSON when the camera is unconfigured or offline |
| GET | `/api/camera/stills?from&to&slot&limit` | Still metadata, oldest first. `imageUrl` is `/api/camera/stills/{id}/image` |
| GET | `/api/camera/stills/{id}/image` | JPEG from disk. `ETag` and `Cache-Control: private, max-age=86400` |
| POST | `/api/camera/snapshot` | Capture a manual still and return `CameraStillDto` |
| GET | `/api/camera/timelapse/export?from&to&fps=8` | MP4 of matching stills. 501 JSON when `ffmpeg` is not installed |

`GET /api/dashboard` keeps the original fields and adds:

- `serverVersion`, the same clean `vMAJOR.MINOR.PATCH` string as `GET /api/system/status`
- `stageShortName` (`Vegetative`, `Propagation`, `Flowering`, `Fruiting`)
- `overallStatus` `ok`, `warning`, or `critical`, and `overallStatusText` (`All readings in range`, `Needs attention`, `Critical`)
- `targetStage` is `fruiting`. Live targets, history bands, and crop alarms use that profile. `activeStage` remains the stored setting and is not what the tiles display. Day and night rows still follow the light schedule: `parameterKey` and the target band are the row for the current phase, and `lightsOnTarget` / `lightsOnRangeLow` / `lightsOnRangeHigh` are always the fruiting lights-on values
- `dailyStatusRule` is `agreed`. Each metric has `days`: 14 local dates in `America/Chicago`, oldest first and today last. `status` is `noData` when that day has no valid reading, otherwise `critical` when a critical alarm for that metric overlaps the day, otherwise `warning` when a warning overlaps the day, otherwise `within`. Overlap uses the alarm's active interval, including a later escalation to critical, not only the day the alert was created
- `metrics[]` in Home order: temperature, humidity, vpd, ph, ec, co2, solutionTemperature, reservoirLevel, dissolvedOxygen, dli. Each has `installed`, `value`, `unit`, `displayUnit`, `status` (`ok`, `low`, `high`, `critical`, `fault`, `offline`, `noData`, `notInstalled`), `direction` (`low` or `high`), target and warning bands, and `bandPosition` from 0 to 1 across the target range. A value equal to a bound is still `ok`. `installed` is separate from fault, offline, and no data. Temperature is stored and sent as °C; the UI converts. VPD is installed when both canopy sensors are. The seeded Atlas EZO pH row is installed, so with no samples the pH tile is `installed: true` and `status: noData`. EC, CO2, solution temperature, reservoir level, dissolved oxygen, and DLI stay not installed until a sensor row says otherwise. DLI is on the dashboard with `days` of length 14 and unit `mol`
- `banner` for the worst active alert (`critical`, then `warning`, `fault`, `maintenance`), with `moreCount`. `title` and `detail` are the screen text on the alert, such as `Humidity high` and `Above warning 80 % for 40 min`. `threshold` is the bound that was crossed. `targetText` is the range only and does not append a stage
- `startup.state` `held`, `starting`, or `normal`. `held` is derived from a tripped or clearing latch, or from the pump max-run latch. `heldReason` is `Pump held off: leak`, `Pump held off: max run time`, or `Pump held off: low-low cutoff` when reservoir level is not installed. It is `Pump held off: reservoir low` only when that sensor is installed. `starting` uses the title `Starting up` when an installed canopy sensor has never reported. Actuators stay Lights, Irrigation pump, Circulation fan, and Exhaust fan
- `latches[]`
- actuator `mode` (`auto` or `manual`), `override` (`on`, `endsAt`, `remainingSeconds`, `untilAuto`), `cycle`, `held`, and `heldReason`. `untilAuto` stores a null `expiresAt`. A restart does not clear it, and it does not expire while the clock is untrusted. A timed override whose end passed during downtime is closed as `expired_during_downtime`

`GET /api/history` `summary` is `{ now, min, max, average, timeInTargetHours, totalHours, todayMin, todayMax, hoursOutOfRange }`. `now` is the latest valid raw reading. `min`, `max`, and `average` stay the window aggregates. `todayMin` and `todayMax` are that local calendar day. `totalHours` is the window length. `bands[]` splits temperature, humidity, and VPD into day and night from the fruiting photoperiod, which is the night shading. Other metrics get one `always` band when fruiting has a range. `actuatorRuns[]` is the pump-on lane. Values stay in °C.

Latch rules, with no firmware confirmation in this cut: a latch row survives process restart. `POST .../ack` never turns the pump on and never sends a relay command. The latch clears only when `commandId` is present, the device is not offline, the input is known, and the input reads clear. The same `commandId` and the same `by`/`note` replay the stored result with `replayed: true`. The same `commandId` with a different body is `409` `key_reuse` and does not replace the stored result. A missing `commandId` is `400` `missing_idempotency_key`. An unknown node or cutoff is `404`. An input that is still active is `409` `input_tripped`. An offline device or an unknown input is `409` `input_state_unknown`. While a latch is tripped or clearing, a pump on command or an on override is `409`, and the control loop holds that one pump off. There is one pump. Lights, fan, and exhaust are not held by the leak or low-low latch.

Devices expose stable `nodeId` values beside the GUID. The seeded boards are `climate-01` and `actuator-01`. The canopy sensors are `dht11-01` and `dht11-rh-01`. The Atlas EZO pH sensor is `ezo-ph-01` on `climate-01`, installed, with no driver and no samples until a reading is posted. Setting that row's `installed` flag to false takes the pH tile back to `notInstalled`.

`GET /api/readings/current` and dashboard `readings` include one object per installed sensor that has a sample. Both routes read the latest in-memory live reading, so a poll or `POST /api/devices/{id}/readings` is visible immediately even though SQLite is written only once per hour. MQ135 air quality is `metric` `airQuality` and `unit` `counts`. Air-quality objects also carry advisory fields `smoothedValue` (5-minute rolling median), `baseline24h` (24-hour rolling median, null until 6 hours of data), `percentOfBaseline`, and `advisoryState` (`Calibrating`, `Normal`, or `Elevated`). Raw ADC counts stay in `value`. MQ135 remains advisory-only and does not raise crop alarms. It is not the `co2` home tile and not `vocIndex`. `GET /api/history?metric=airQuality` returns those counts (`air_quality` and `airquality` select the same series). Warm-up and failed DHT samples are not points. Temperature in these APIs stays °C; `GET /getdata` Fahrenheit is converted before it is stored. Home `metrics[]` does not gain a tile. The contract for that route is `docs/esp8266.md`.

`GET /api/system/status` includes `serverVersion`. That string is the assembly informational version with `+` build metadata removed, and a `v` prefix when the remainder is semantic versioning (`4.1.2+commitsha` is `v4.1.2`). The development informational version `1.0.0` is reported as `v1.0.0`. `Hydrotronics:ServerVersion` still binds for compatibility and is not the value on this response. `hostUptimeSeconds` is the Pi uptime the System screen should show. `serverUptimeSeconds` is this process's uptime. The value is a version string, not a product name. `time` on that response, on `GET /api/dashboard`, and from `GET /api/system/time` is the server clock: `serverUtc`, `timeZoneId`, `utcOffsetSeconds`, `ntpEnabled`, `ntpSynced`, and `timeSource` (`ntp` or `manual`). Stored samples stay UTC. `timeZoneId` is the display zone and is saved on `Settings`.

`PUT /api/system/time` accepts any of `useNtp`, `utcTime`, and `timeZoneId`. An empty body is 400. An unknown `timeZoneId` is 400. `utcTime` must fall between `2020-01-01T00:00:00Z` and `2100-01-01T00:00:00Z`. Turning NTP off, or sending `utcTime` without `useNtp`, selects manual time and requires `utcTime` when the clock is not already manual. `useNtp: true` turns NTP back on and clears a manual offset. On the Pi this calls `/usr/local/bin/hydrotronics-time` through sudo. Without that helper the manual instant is stored as an offset so the same routes still work.

`PUT /api/profile/setpoints` and `PUT /api/stages/{key}/setpoints` rewrite `alarmWhenWarning` and `alarmWhenCritical` for each saved row. Restore-defaults still copies the embedded alarm lines. Calibration `dueState` is `ok`, `dueSoon`, or `overdue`.

The field-by-field screen contract, including SignalR payloads, is `docs/ui-api-contract.md`.

On startup the server reloads SQLite, records a restart, and recomputes desired state. A clean process stop is `clean_shutdown`. A stop without that marker is `crash` when the last heartbeat is under two minutes old, and `power_loss` when it is older. The first boot is `service_restart`. Overrides and one-shots whose absolute end is already past are closed with `expired_during_downtime` and are not run. Schedules are evaluated at the current time, so a missed irrigation pulse is not replayed. A dose still `started` becomes `aborted` and the rest is not delivered. Dosing stays locked after a restart. A safety latch is not cleared by any of this, and acknowledging it does not turn the pump on.

`timeTrusted` is true only when the host clock is synced, or when `Hydrotronics:TimeTrust` is `trusted` (`Hydroponics:TimeTrust` is the fallback). While it is false, expiry and schedule edges are held, lights keep their last state, and the fan, exhaust, pump, and any continuous output stay off. The desired-state `offlinePolicy` is `cached_schedule` with `missingCache: all_off`. A missing or corrupt cache keeps every output off, including circulation and aeration.

SignalR events: `ReadingsReceived`, `ActuatorStateChanged`, `DeviceStatusChanged`, `AlertRaised`, `TimersUpdated`, `SystemStatusUpdated`, `LatchesUpdated`, `RestartRecorded`, `TimeUpdated`, `CameraStillCaptured`, `UpdateProgress`, `UpdateJobCompleted`, `UpdatesAvailable`. `TimeUpdated` is the `SystemTime` object. It is sent to the caller when `/hubs/live` connects, to everyone after a successful `PUT /api/system/time`, and again when NTP recovers or the host clock steps. The same connect also sends `SystemStatusUpdated` to that caller, including `serverVersion`, so the first dashboard load and the live status match without waiting for the next status sample. A failure to send either event does not block the other or the connection. The server also rechecks NTP on startup, hourly, and every two minutes while NTP is enabled but not synced. `ActuatorStateChanged` is the REST actuator object, including `mode`, `override`, `held`, `timer`, and `cycle`. `SystemStatusUpdated` is raised about every 10 seconds. `ReadingsReceived` is sent only when a polled or pushed reading changes value or error state. Identical repeats are not broadcast. The kiosk reloads `GET /api/dashboard` and `GET /api/readings/current` on first load, reconnect, and `ReadingsReceived`; both routes return the in-memory live reading. A failed send does not stop the poll loop. The poll loop still runs on `LoopIntervalSeconds`. Raw samples are written to SQLite once per `ReadingPersistIntervalMinutes` (default 60). Timer payloads include `endsAt` so the UI can count down between pushes. Startup is derived on each dashboard read, so there is no `StartupStateChanged` event.

The hub keep-alive is 15 seconds, the server client timeout is 60 seconds, and the handshake timeout is 30 seconds. The Avalonia connection should set its server timeout to at least 60 seconds. The old 30-second default is what produced `Server timeout (30000.00ms)` on the Pi.

Errors use Problem Details. 401 is a bad or missing key, including an unknown device id on the push routes. 404 is a missing row. 409 is a conflict such as commanding on while an interlock is blocking, or extending a timer that is not running. 400 is a validation error.

Simulated mode seeds two devices when the database is empty:

- sensor `11111111-1111-4111-8111-111111111111`, key `sim-sensor-key`
- relay `22222222-2222-4222-8222-222222222222`, key `sim-relay-key`

The development frontend key is `dev-frontend-key`.

## Granular timers and settings (`/api/v2`)

`Hydrotronics.Api` exposes the same `/api/v2/timers/...` and `/api/v2/settings/...` routes as the standalone timers service. When `TimersService:BaseUrl` is set, those routes are forwarded to that process. When it is empty, the API hosts the timers database in-process so local development and tests stay on one URL. Both surfaces require `X-Api-Key`. JSON is camelCase. Window and Interval `mode` values are `Window` and `Interval`. Clock fields use `HH:mm:ss`.

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/api/v2/timers/rules?deviceKind=&actuatorId=` | List granular rules for `lights`, `pump`, `fan`, and `exhaust` |
| GET | `/api/v2/timers/rules/{id}` | One rule |
| POST | `/api/v2/timers/rules` | Create a rule. 409 when an enabled rule overlaps another enabled rule on the same device. The body includes `conflictingRuleIds` |
| POST | `/api/v2/timers/rules/batch` | Atomic create of up to 100 rules. `replaceExisting` is `none`, `all`, `devices`, or `devicesAndDays`. `dryRun` skips the write |
| PUT | `/api/v2/timers/rules/{id}` | Replace a rule |
| PATCH | `/api/v2/timers/rules/{id}/enabled` | `{ "enabled": true\|false }` |
| DELETE | `/api/v2/timers/rules/{id}` | Delete a rule |
| GET | `/api/v2/timers/preview?date=YYYY-MM-DD&deviceKind=` | 24-hour winning `intervals` plus full-day `segments` (`startSecond`, `endSecond`, `on`, `source`) |
| GET | `/api/v2/timers/evaluate?atUtc=` | Desired state per device at one UTC instant. Higher `priority` wins |
| GET | `/api/v2/timers/rules/history` | Rule fire, skip, and fail history for Reports. See [REPORTS-API.md](REPORTS-API.md) |
| GET | `/api/v2/settings` | Unified snapshot: `camera`, `airQuality`, `timers`, `network`, `general`, `updates` |
| PUT | `/api/v2/settings/{section}` | Partial section update with validation and `updatedAtUtc`. `updates` is a full replace; see [updates.md](updates.md) |
| GET | `/api/v2/updates` | Updates inventory |
| POST | `/api/v2/updates/check` | Refresh GitHub metadata |
| POST | `/api/v2/updates/install` | Start an install job |
| GET | `/api/v2/updates/jobs/{id}` | Job snapshot |
| GET | `/api/v2/updates/jobs?limit=` | Recent jobs |

A Window rule uses `startTime`, `endTime`, and `desiredOn`. Overnight windows such as `20:00:00`–`06:00:00` stay active after midnight on the following civil day. An Interval rule uses `onSeconds` and `offSeconds` of at least 1, optional `windowStart`/`windowEnd`, and `followPhotoperiod`. `daysOfWeek` accepts full names, 3-letter abbreviations, and ISO numbers, or is omitted for every day. An empty array is 400. Responses keep full English day names. Request and response examples are in [timers-api.md](timers-api.md). When `TimersService:BaseUrl` is empty, v2 rules drive the relays: safety interlocks, then manual override, then v2 rules, then legacy schedules and automation.

Settings defaults: camera `captureTimes` `["08:00","18:00"]`, `retentionDays` 14; air quality `smoothingWindowMinutes` 5, `baselineHours` 24, `enterAbovePct` 10, `exitAbovePct` 7, `holdSeconds` 180; timers `timezone` `America/Chicago`, `defaultPumpMaxRunSeconds` 900; network `localSsid` `hydrotronics`, `updateChannel` `github-releases`; general `siteName` `Hydrotronics`. Do not put credentials in `localStreamUrl`.
