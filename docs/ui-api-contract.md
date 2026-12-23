# UI API contract

For the Avalonia app. The product is Hydrotronics. HTTP routes, JSON fields, the SignalR hub path and event names, `X-Api-Key`, `X-Device-Key`, and the node ids are unchanged. This matches the design handoff (v3, 15 Dec 2026) and the running API on branch `cursor/hydroponics-backend-051b`. Examples below were taken from `GET` and `POST` responses of a simulated server on 16 Dec 2026. Arrays that repeat are shortened in the text; the field names and values that remain are from those responses. Configuration uses the `Hydrotronics` section. An existing `Hydroponics` section is still read for any value the new section does not set. The default SQLite file is `data/hydrotronics.db`; a missing new file is adopted from `data/hydroponics.db` or `/var/lib/hydroponics/hydroponics.db` by moving it.

Send `X-Api-Key: dev-frontend-key` on every `/api` call in development. JSON is camelCase. Timestamps are UTC `yyyy-MM-ddTHH:mm:ss.fffZ`. Temperatures are degrees Celsius in every numeric field. The UI converts to °F. There is no `/api/v1` prefix and the route names below are stable.

`installed` is its own boolean. It is not a status. It is true when an enabled sensor row for that metric has `installed: true`, or, for VPD, when both canopy temperature and humidity are installed that way. The seeded Atlas EZO pH row (`ezo-ph-01` on `climate-01`) is installed. EC, CO2, solution temperature, reservoir level, dissolved oxygen, and DLI have no sensor row, so they stay not installed. Changing the pH row later changes the tile. No ESP driver is included.

`status` and inventory `state` are separate from that flag:

| Value | Meaning |
| --- | --- |
| `notInstalled` | `installed` is false |
| `noData` | Installed, the device is not offline, and there is no reading yet |
| `offline` | Installed and the device status is offline |
| `fault` | Installed and the latest sample is a sensor fault |
| `ok` | Inside the warning band, including a value equal to a bound |
| `low` / `high` | Outside warning, inside critical. `direction` is `low` or `high` |
| `critical` | Outside a critical bound. `direction` is `low` or `high` |

Inventory `state` uses `notInstalled`, `noData`, `offline`, `fault`, and `ok`. It does not use `low`, `high`, or `critical`.

## SignalR `/hubs/live`

Each payload is the same JSON object as the REST DTO named here. Later events `LatchesUpdated`, `RestartRecorded`, and `TimeUpdated` are additions; they do not replace the six original names. The server sends a keep-alive every 15 seconds, waits 60 seconds before dropping a quiet client, and allows 30 seconds for the handshake. Set the client server timeout to at least 60 seconds so a brief LAN or GC pause does not reconnect with `Server timeout (30000.00ms)`. `ReadingsReceived` is emitted only when a polled or pushed reading changes value or error state. On first load, reconnect, and `ReadingsReceived`, the kiosk calls both `GET /api/dashboard` and `GET /api/readings/current`. Both routes return the latest in-memory live reading, including samples that have not yet been written to SQLite.

| Event | Payload |
| --- | --- |
| `ReadingsReceived` | `Reading[]` |
| `ActuatorStateChanged` | `Actuator` |
| `DeviceStatusChanged` | `Device` |
| `AlertRaised` | `Alert` |
| `TimersUpdated` | `Timer[]`. After a v2 rule write the server also sends a second argument `{ rulesVersion, changedRuleIds }` |
| `SystemStatusUpdated` | The `GET /api/system/status` body |
| `LatchesUpdated` | `Latch[]` |
| `RestartRecorded` | One restart-log row |
| `TimeUpdated` | The `GET /api/system/time` body |
| `CameraStillCaptured` | One camera still (`CameraStillDto`) |

`Reading`: `deviceId` guid or null, `metric` string, `value` number or null, `unit` string, `recordedAt` timestamp or null, `quality` `valid` or `sensorFault`, `derived` bool. Air-quality readings may also include `smoothedValue`, `baseline24h`, `percentOfBaseline`, and `advisoryState`.

`Device`: `id` guid, `name` string, `role` `sensor` or `relay` or `combined`, `nodeId` string or null, `host` string, `macAddress` string or null, `status` `unknown` or `online` or `offline`, `online` bool, `lastSeenAt` timestamp or null, `firmwareVersion` string or null, `reportedIp` string or null, `wifiSignalDbm` number or null, `uptimeSeconds` number or null, `capabilities` string array.

`Alert`: `id` number, `severity` `info` | `warning` | `critical` | `sensorFault` | `maintenance`, `category` `crop` | `sensorFault` | `device` | `actuator` | `interlock` | `maintenance`, `key` string, `message` string, `value` number or null, `threshold` number or null, `deviceId` guid or null, `createdAt` timestamp, `acknowledgedAt` timestamp or null, `clearedAt` timestamp or null, `active` bool, `title` string or null, `detail` string or null, `parameterKey` string or null, `unit` string or null, `direction` `low` or `high` or null, `note` string or null, `acknowledgedBy` string or null, `targetText` string or null, `stage` string or null, `durationSeconds` number or null.

`title` and `detail` are the screen text. The Home `banner` uses those same two fields. They were filled in place; there is no second title or detail field. A crop alarm uses the short name and the side, for example `Humidity high` or `Air temperature low`, instead of the setpoint label. `detail` names the bound that was crossed and how long it had been crossed when the alarm latched, for example `Above warning 80 % for 40 min` or `Above critical 30 °C for 5 min`. `threshold` is that bound (80 or 30 in those examples), not the live reading. `targetText` is only the target range, such as `50–70 %` or `20–24 °C`. It does not append `· Vegetative` or any other stage. `stage` stays its own field and is the stored active stage. `message` is the title, a period, and the detail. A temperature bound in text is `°C` because temperature is stored in Celsius. A humidity bound stored as `%` or `%RH` is shown as `%`. A stale pH probe uses title `pH probe not responding` and detail `No valid reading within the stale limit.`

```json
{
  "severity": "warning",
  "category": "crop",
  "key": "crop:rh_day_pct",
  "title": "Humidity high",
  "detail": "Above warning 80 % for 40 min",
  "message": "Humidity high. Above warning 80 % for 40 min",
  "value": 85,
  "threshold": 80,
  "unit": "%RH",
  "direction": "high",
  "parameterKey": "rh_day_pct",
  "targetText": "50–70 %",
  "stage": "vegetative"
}
```

A warning that later becomes critical is stored as two severity spans on that alert: the warning span ends when the severity changes, and the critical span starts at that moment. The daily strip uses those intervals. Alerts saved before that span table existed are one interval from `createdAt` to `clearedAt` at the severity stored on the row. There is no public span route.

`ActuatorStateChanged` sends the same `Actuator` object as `GET /api/actuators`, including `timer` and `cycle`. `timer` is the running one-shot when one exists, otherwise the cycle timer. `cycle` is present when that actuator has an enabled cycle.

```json
{
  "id": "66666666-6666-4666-8666-666666666666",
  "kind": "pump",
  "name": "Irrigation pump",
  "on": true,
  "mode": "auto",
  "held": false,
  "heldReason": null,
  "override": null,
  "timer": {
    "kind": "oneShot",
    "actuatorId": "66666666-6666-4666-8666-666666666666",
    "actuatorName": "Irrigation pump",
    "desiredOn": true,
    "remainingSeconds": 90,
    "phase": null,
    "enabled": true,
    "untilAuto": false,
    "reason": "gap"
  },
  "cycle": { "phase": "off", "remainingSeconds": 193, "nextChangeAt": "2026-12-17T00:26:40.463Z" }
}
```

`Timer`: `kind` `oneShot` | `override` | `cycle`, `id` guid, `actuatorId` guid, `actuatorName` string, `desiredOn` bool or null, `endsAt` timestamp or null, `remainingSeconds` number or null, `phase` string or null, `phaseRemainingSeconds` number or null, `enabled` bool, `untilAuto` bool, `reason` string or null.

A manual override does not suppress `AlertRaised`. A safety latch still forces the pump off, and acknowledging a latch does not send a pump-on command.

## Home

`GET /api/dashboard`

`targetStage` is `fruiting`. Tiles, history bands, and crop alarms use that profile. `activeStage` is the stored setting and is not the tile source. Day and night rows still follow the light schedule: `dayPhase` is `day` or `night`, `parameterKey` is the row in force, and `lightsOnTarget`, `lightsOnRangeLow`, and `lightsOnRangeHigh` are always the fruiting lights-on values. Units on the tiles are `C`, `%`, `kPa`, `pH`, `mS/cm`, `ppm`, `mg/L`, and `mol` for DLI.

`dailyStatusRule` is the string `agreed`. Each metric `days` array has 14 objects, oldest first, today last, using local dates in `America/Chicago` (`date` is `yyyy-MM-dd`). For each metric and each of those days: `noData` when that day has no valid reading; otherwise `critical` when a critical alarm for that metric was active at any time that day; otherwise `warning` when a warning was active at any time that day; otherwise `within`. Active means the alarm interval overlaps the local day (`started < dayEnd` and `ended` is null or `ended > dayStart`), not only the day the alarm was created. A warning that escalates to critical counts as critical on the day the critical severity was reached. Dashboard `metrics` includes `dli` after dissolved oxygen, with the same shape as the other uninstalled metrics, including `days`. Its unit is `mol` and its fruiting targets come from `dli_mol`.

`startup.state` is `starting`, `held`, or `normal`. `starting` means an installed canopy sensor has never reported. The title is `Starting up`, which is the text to show on its own. The detail stays `The first temperature and humidity samples have not arrived.` `held` means a latch or the pump max-run latch is holding the pump. The title is `Pump held off`. `heldReason` and `detail` are `Pump held off: leak`, `Pump held off: max run time`, or, for the low-low cutoff, `Pump held off: reservoir low` only when a reservoir-level sensor is installed and enabled. With no reservoir sensor the low-low text is `Pump held off: low-low cutoff`. The startup object does not list devices. `actuators` on this response is only Lights, Irrigation pump, Circulation fan, and Exhaust fan.

`overallStatus` is `ok`, `warning`, or `critical`. `banner` is null or `{ severity, title, detail, moreCount, alertId }` with severity `critical`, `warning`, `fault`, or `maintenance`. The same body also includes `mode` (the server mode, `Simulated` in development), `serverVersion` (the same clean `vMAJOR.MINOR.PATCH` string as system status), `activeStageName`, `stageShortName`, `latches`, `devices`, `readings`, `parameters`, `activeAlerts`, and `time`.

This sample was taken while the light schedule was in the night phase, before any reading had arrived. The live `days` array has 14 entries; two of them are shown.

```json
{
  "generatedAt": "2026-12-16T05:56:53.726Z",
  "activeStage": "vegetative",
  "dayPhase": "night",
  "targetStage": "fruiting",
  "dailyStatusRule": "agreed",
  "overallStatus": "ok",
  "overallStatusText": "All readings in range",
  "banner": null,
  "startup": {
    "state": "starting",
    "title": "Starting up",
    "detail": "The first temperature and humidity samples have not arrived.",
    "heldReason": null
  },
  "metrics": [
    {
      "metric": "temperature",
      "installed": true,
      "value": null,
      "unit": "C",
      "displayUnit": "C",
      "status": "noData",
      "direction": null,
      "target": 11,
      "rangeLow": 10,
      "rangeHigh": 12,
      "parameterKey": "air_temp_night_c",
      "lightsOnParameterKey": "air_temp_day_c",
      "lightsOnTarget": 21,
      "lightsOnRangeLow": 20,
      "lightsOnRangeHigh": 24,
      "days": [
        { "date": "2026-12-02", "status": "noData" },
        { "date": "2026-12-15", "status": "noData" }
      ]
    },
    {
      "metric": "ph",
      "installed": true,
      "value": null,
      "unit": "pH",
      "displayUnit": "pH",
      "status": "noData",
      "parameterKey": "ph",
      "target": 5.8,
      "rangeLow": 5.5,
      "rangeHigh": 6
    },
    {
      "metric": "ec",
      "installed": false,
      "value": null,
      "unit": "mS/cm",
      "status": "notInstalled",
      "parameterKey": "ec_ms_cm"
    },
    {
      "metric": "dli",
      "installed": false,
      "value": null,
      "unit": "mol",
      "displayUnit": "mol",
      "status": "notInstalled",
      "direction": null,
      "target": 20,
      "rangeLow": 15,
      "rangeHigh": 25,
      "warnLow": 12,
      "warnHigh": 28,
      "critLow": 8,
      "critHigh": 30,
      "bandPosition": null,
      "parameterKey": "dli_mol",
      "lightsOnParameterKey": "dli_mol",
      "lightsOnTarget": 20,
      "lightsOnRangeLow": 15,
      "lightsOnRangeHigh": 25,
      "recordedAt": null,
      "days": [
        { "date": "2026-12-03", "status": "noData" },
        { "date": "2026-12-16", "status": "noData" }
      ]
    }
  ]
}
```

The live `days` array on `dli` has 14 entries, the same length as every other metric. A tripped low-low latch, with reservoir level not installed, changes `startup` to:

```json
{ "state": "held", "title": "Pump held off", "detail": "Pump held off: low-low cutoff", "heldReason": "Pump held off: low-low cutoff" }
```

When a reservoir-level sensor is installed and enabled, that same latch says `Pump held off: reservoir low`.

Actuators on the same response use the Controls shape below.

## Installed sensors

`GET /api/metrics` returns one object per tile, then `dli`.

`metric` string, `installed` bool, `sensorId` string or null, `nodeId` string or null, `unit` string, `lastValidAt` timestamp or null, `state` as in the table above.

```json
[
  { "metric": "temperature", "installed": true, "sensorId": "dht11-01", "nodeId": "climate-01", "unit": "C", "lastValidAt": null, "state": "noData" },
  { "metric": "humidity", "installed": true, "sensorId": "dht11-rh-01", "nodeId": "climate-01", "unit": "%", "lastValidAt": null, "state": "noData" },
  { "metric": "vpd", "installed": true, "sensorId": null, "nodeId": null, "unit": "kPa", "lastValidAt": null, "state": "noData" },
  { "metric": "ph", "installed": true, "sensorId": "ezo-ph-01", "nodeId": "climate-01", "unit": "pH", "lastValidAt": null, "state": "noData" },
  { "metric": "ec", "installed": false, "sensorId": null, "nodeId": null, "unit": "mS/cm", "lastValidAt": null, "state": "notInstalled" },
  { "metric": "co2", "installed": false, "sensorId": null, "nodeId": null, "unit": "ppm", "lastValidAt": null, "state": "notInstalled" },
  { "metric": "solutionTemperature", "installed": false, "sensorId": null, "nodeId": null, "unit": "C", "lastValidAt": null, "state": "notInstalled" },
  { "metric": "reservoirLevel", "installed": false, "sensorId": null, "nodeId": null, "unit": "%", "lastValidAt": null, "state": "notInstalled" },
  { "metric": "dissolvedOxygen", "installed": false, "sensorId": null, "nodeId": null, "unit": "mg/L", "lastValidAt": null, "state": "notInstalled" },
  { "metric": "dli", "installed": false, "sensorId": null, "nodeId": null, "unit": "mol", "lastValidAt": null, "state": "notInstalled" }
]
```

`GET /api/readings/current` is the latest sample per installed sensor. With no samples it is `[]`. Each item is a `Reading`. A valid MQ135 sample adds `metric` `airQuality` and `unit` `counts` here and on dashboard `readings`. That object is not the `co2` tile and not a VOC reading. Warm-up samples are omitted. Home `metrics` does not gain a tile.

## Trends

`GET /api/history?metric=temperature&range=24h`

`metric` string, `bucket` `hour` | `raw` | `day`, `sensorInstalled` bool, `from` and `to` timestamps, `range` `24h` | `7d` | `30d` or null, `day` `rolling` | `calendar` or null. `summary.now` is the latest valid raw reading at or before the request time, not the last bucket average. `summary.min`, `summary.max`, and `summary.average` stay the window aggregates. `summary.todayMin` and `summary.todayMax` are the min and max of valid raw readings on the local calendar day of that request time, and are null when that day has no reading. `summary.totalHours` is the window length in hours (`to` minus `from`), so a `24h` range is 24 and the UI can show `timeInTargetHours` of `totalHours` without assuming the total. `timeInTargetHours` and `hoursOutOfRange` are unchanged. Temperatures in these numbers stay °C. `bands[]` is the target band and the night shading: `fromUtc`, `toUtc`, `phase` `day` | `night` | `always`, `rangeLow`, `rangeHigh`, `warnLow`, `warnHigh`. Bands come from the fruiting profile. `points[]` is `time`, `value`, `min`, `max`, `average`, `sampleCount`. `actuatorRuns[]` is the pump-on lane: `actuatorId` guid, `actuatorKind` string, `onFromUtc`, `toUtc`.

`GET /api/history/export.csv` uses the same query and returns `text/csv`.

```json
{
  "metric": "temperature",
  "bucket": "hour",
  "sensorInstalled": true,
  "range": "24h",
  "day": "rolling",
  "summary": { "now": null, "min": null, "max": null, "average": null, "timeInTargetHours": 0, "totalHours": 24, "todayMin": null, "todayMax": null, "hoursOutOfRange": 0 },
  "bands": [
    { "fromUtc": "2026-12-15T05:56:53.553Z", "toUtc": "2026-12-15T12:00:00.000Z", "phase": "night", "rangeLow": 10, "rangeHigh": 12, "warnLow": 8, "warnHigh": 15 },
    { "fromUtc": "2026-12-15T12:00:00.000Z", "toUtc": "2026-12-16T04:00:00.000Z", "phase": "day", "rangeLow": 20, "rangeHigh": 24, "warnLow": 17, "warnHigh": 27 }
  ],
  "actuatorRuns": [],
  "points": []
}
```

`GET /api/actuators/{id}/history?from&to` returns the same run objects for one actuator.

## Controls

`GET /api/actuators` and the dashboard `actuators[]` share this object.

`id` and `deviceId` guid, `kind` `light` | `pump` | `fan` | `exhaust`, `name` string, `relayIndex` number, `on` bool, `source` string or null, `reason` string or null, `turnedOnAt` timestamp or null, `maxRunSeconds` number or null, `mode` `auto` | `manual`, `held` bool, `heldReason` string or null. `override` is null or `{ on: bool, endsAt: timestamp or null, remainingSeconds: number or null, untilAuto: bool }`. `cycle` is null or `{ phase: string, remainingSeconds: number, nextChangeAt: timestamp or null }`. `timer` is a `Timer` or null.

`POST /api/actuators/{id}/override`

| Body | Result |
| --- | --- |
| `{ "on": true }` or with `durationSeconds` omitted | 30 minutes. `untilAuto` false, `remainingSeconds` about 1800 |
| `{ "on": true, "durationSeconds": 3600 }` | 1 hour |
| `{ "on": true, "untilAuto": true }` | No end. `endsAt` and `remainingSeconds` are null. A `durationSeconds` sent with `untilAuto` is ignored |
| `durationSeconds` of 0 or greater than 86400, without `untilAuto` | 400 |

`DELETE /api/actuators/{id}/override` returns 204 and the mode goes back to `auto`.

Until Auto is stored as `expiresAt: null`. A restart reloads that row and does not expire it. A timed override whose end passed while the process was down is closed with `expired_during_downtime` and is not run. An override never hides alarms. A pump-on override while a latch is holding the pump is 409.

```json
{
  "kind": "override",
  "id": "31b51204-4962-4d3d-a1f2-a95e2777deb7",
  "actuatorId": "88888888-8888-4888-8888-888888888888",
  "actuatorName": "Exhaust fan",
  "desiredOn": true,
  "endsAt": null,
  "remainingSeconds": null,
  "untilAuto": true,
  "enabled": true
}
```

After that call, `GET /api/actuators` shows the exhaust fan as:

```json
{ "kind": "exhaust", "mode": "manual", "on": true, "override": { "on": true, "endsAt": null, "remainingSeconds": null, "untilAuto": true }, "held": false, "heldReason": null }
```

`POST /api/actuators/{id}/commands` is unchanged: `{ on, durationSeconds, reason }` with duration from 1 second to 24 hours. `GET /api/timers` returns the active `Timer` list, including overrides and their `remainingSeconds`.

`GET /api/schedules` and `GET /api/cycles` are the schedule editor. Schedule fields: `id`, `name`, `actuatorId`, `enabled`, `days` (strings), `start`, `end`, `desiredOn`, `followsPhotoperiod`. Cycle fields: `id`, `name`, `actuatorId`, `enabled`, `onSeconds`, `offSeconds`, `windowStart`, `windowEnd`, `days`, `followLightWindow`, `linkIrrigationCount`, `phase`, `remainingSeconds`.

## Alarms

`GET /api/alerts?activeOnly=true&status=active|history&category&severity&sort=createdAt|severity&page&pageSize`

The body is an `Alert[]`. Headers `X-Total-Count`, `X-Page`, and `X-Page-Size` carry the page. `POST /api/alerts/{id}/acknowledge` returns the alert. `POST /api/alerts/acknowledge-all` returns `{ "acknowledged": 0 }`. `PUT /api/alerts/{id}/note` body is `{ note, by }`.

`GET /api/safety/latches` is a `Latch[]`: `id`, `deviceId`, `nodeId`, `cutoffId`, `state` `tripped` | `clearing` | `cleared`, `inputActive` bool, `inputKnown` bool, `lastRefusalReason` string or null, `latchedUtc`, `ackBy`, `ackUtc`, `ackNote`, `clearedUtc`. The seeded database returns `[]`.

`POST /api/safety/latches/{nodeId}/{cutoffId}/ack` body `{ commandId, by, note }`. A clear input returns `{ commandId, nodeId, cutoffId, state: "cleared", replayed: false }`. An active input returns 409 `{ error: "input_tripped" }`. The ack does not turn the pump on.

## Profile

`GET /api/profile` is the fixed fruiting target set. Day and night rows are both present. `GET /api/stages`, `GET /api/stages/{key}`, and `PUT /api/stages/active` still read and store the other stages.

Setpoint fields: `key` string, `label` string, `unit` string (`degC` in the profile file; tile values use `C`), `sensorBinding` string, `active` bool, `target` number or null, `rangeLow`, `rangeHigh`, `warnLow`, `warnHigh`, `critLow`, `critHigh` number or null, `hysteresis` number or null, `persistenceSeconds` and `criticalPersistenceSeconds` number or null, `basis` string, `basisBadge` `Source` | `Adapted` | `Derived` | `EJ`, `applies` `day` | `night` | `always`, `alarmWhenWarning` string or null, `alarmWhenCritical` string or null, `lowSideAlarmActiveWhen` string or null, `isCustomized` bool, `notes` string or null, `sources` string array.

`PUT /api/profile/setpoints` body is `{ setpoints: [ { key, target, rangeLow, rangeHigh, warnLow, warnHigh, critLow, critHigh, hysteresis, persistenceSeconds, criticalPersistenceSeconds } ] }`. Null clears a bound. Each saved row also rewrites `alarmWhenWarning` and `alarmWhenCritical` from the bounds just saved, so the alarm-rule lines stay current. The text is `value < {low} or value > {high}`, or only the side that has a bound, using the same numbers as the profile file (`value < 17 or value > 29`). Rows that were not in the request are left alone. There is no per-row reset. `POST /api/profile/restore-defaults` copies the embedded fruiting numbers and the original alarm lines back. The same two calls exist under `/api/stages/{key}` for a stored stage.

```json
{
  "key": "fruiting",
  "name": "Fruiting (fruit set through harvest)",
  "shortName": "Fruiting",
  "setpoints": [
    {
      "key": "air_temp_day_c",
      "label": "Air temperature, lights on",
      "unit": "degC",
      "active": true,
      "target": 21,
      "rangeLow": 20,
      "rangeHigh": 24,
      "basis": "source",
      "basisBadge": "Source",
      "applies": "day",
      "alarmWhenWarning": "value < 17 or value > 27",
      "isCustomized": false
    },
    {
      "key": "air_temp_night_c",
      "label": "Air temperature, lights off",
      "unit": "degC",
      "active": true,
      "target": 11,
      "rangeLow": 10,
      "rangeHigh": 12,
      "basis": "source",
      "basisBadge": "Source",
      "applies": "night"
    }
  ]
}
```

## Calibration

`GET /api/calibration-wizard` is the Atlas EZO pH catalog: five steps, in order Prepare, Mid 7.00, Low 4.00, optional High 10.00, Finish. Each step has `order`, `kind`, `name`, `standard` (number or null), `required`, and `clearsPrior`. There is no temperature compensation because solution temperature is not installed. Capturing a point only logs a calibration record. This server does not send a probe command, because there is no ESP pH driver and the Atlas probe is not commanded from here. No calibration dates are seeded.

```json
{
  "metric": "ph",
  "temperatureCompensated": false,
  "note": "Atlas EZO order. The 7.00 mid point clears any prior calibration. pH is not temperature-compensated because no solution temperature sensor is installed. Capturing a point only logs a calibration record; this server does not send a probe command.",
  "steps": [
    { "order": 1, "kind": "prepare", "name": "Prepare", "standard": null, "required": true, "clearsPrior": false },
    { "order": 2, "kind": "mid", "name": "Mid 7.00", "standard": 7, "required": true, "clearsPrior": true },
    { "order": 3, "kind": "low", "name": "Low 4.00", "standard": 4, "required": true, "clearsPrior": false },
    { "order": 4, "kind": "high", "name": "High 10.00", "standard": 10, "required": false, "clearsPrior": false },
    { "order": 5, "kind": "finish", "name": "Finish", "standard": null, "required": true, "clearsPrior": false }
  ]
}
```

A wizard session is stored until it is finished or cancelled. Starting one pauses dosing. Finishing or cancelling releases that pause and does not change the restart lock (`locked`, `lockReason`) or any safety latch.

| Method | Path | Result |
| --- | --- | --- |
| POST | `/api/calibration-wizard/session` | Body `{ "performedBy": "sam" }` or an empty body. Returns the in-progress session. A second start returns the same session and does not reset the step |
| GET | `/api/calibration-wizard/session` | The in-progress session. 404 when none is in progress |
| POST | `/api/calibration-wizard/session/advance` | Prepare moves to mid and logs nothing. Mid, low, and high log a calibration record, then advance. On Finish, 409 `The finish step is completed with POST /api/calibration-wizard/session/finish.` |
| POST | `/api/calibration-wizard/session/skip` | Only on the high step. Sets `highSkipped` and moves to finish. Any other step is 409 `Only the optional high point can be skipped.` |
| POST | `/api/calibration-wizard/session/cancel` | Status `cancelled`. Releases the dosing pause |
| POST | `/api/calibration-wizard/session/finish` | Only on the finish step. Status `finished`. Releases the dosing pause. Any earlier step is 409 `Finish is only available on the last step.` |

Session fields: `id` guid, `metric` `ph`, `nodeId`, `sensorId`, `status` `inProgress` | `finished` | `cancelled`, `step` 1–5, `stepCount` 5, `stepKind`, `stepName`, `standard` number or null, `canCapture` bool, `canSkip` bool, `highSkipped` bool, `performedBy` string or null, `startedUtc`, `updatedUtc`, `finishedUtc` or null, `dosingPaused` bool, `stability`.

`stability` is computed from valid pH samples in the last 60 seconds. It is stable, and `readyToCapture` is true, when at least 3 samples differ by at most 0.02 pH. Drift is the max minus the min in that window, rounded to 4 decimal places. Fewer than 3 samples uses the label `Waiting for readings`. A stable window uses `Stable · ready to capture`. Any larger drift uses `Drifting · {drift} pH`. Ready to capture is advice only; advance still logs the point when the reading is drifting. The rule string is returned on `stability.rule`. A new session starts on Prepare, step 1, with `canCapture` false and the waiting label. This sample is that session after it has advanced to the mid point and three recent pH samples are within 0.02.

```json
{
  "metric": "ph",
  "nodeId": "climate-01",
  "sensorId": "ezo-ph-01",
  "status": "inProgress",
  "step": 2,
  "stepCount": 5,
  "stepKind": "mid",
  "stepName": "Mid 7.00",
  "standard": 7,
  "canCapture": true,
  "canSkip": false,
  "highSkipped": false,
  "performedBy": "sam",
  "dosingPaused": true,
  "stability": {
    "stable": true,
    "readyToCapture": true,
    "label": "Stable · ready to capture",
    "drift": 0.01,
    "driftUnit": "pH",
    "windowSeconds": 60,
    "sampleCount": 3,
    "minimumSamples": 3,
    "maxDrift": 0.02,
    "rule": "Stable when at least 3 valid pH samples in the last 60 seconds differ by at most 0.02 pH. Drift is the max minus the min in that window."
  }
}
```

A wizard capture is a normal calibration row with `kind` `mid`, `low`, or `high`, `result` `logged`, `pointsJson` such as `{"standard":7}`, and notes that the server logged the point and did not send a probe command. `POST /api/sensors/climate-01/ezo-ph-01/calibrations` is unchanged and also only inserts a record. Body: `kind` string, `performedBy` string, `result` string, `pointsJson` string or null, `nextDueUtc` timestamp or null, `notes` string or null, `performedUtc` timestamp or null. The response adds `id`, `sensorId`, `nodeId`, `metric`, and `dueState` `ok` | `dueSoon` | `overdue`. `dueSoon` means `nextDueUtc` is still in the future and within 7 days. `overdue` means that time has passed. `ok` means there is no due time, or it is more than 7 days away. The value is `dueSoon`, not `due`.

```json
{
  "sensorId": "ezo-ph-01",
  "nodeId": "climate-01",
  "metric": "ph",
  "kind": "mid",
  "performedBy": "sam",
  "pointsJson": "{\"standard\":7.00}",
  "result": "applied",
  "notes": "clears prior",
  "dueState": "ok"
}
```

`GET /api/calibrations` and `GET /api/sensors/{nodeId}/{sensorId}/calibrations` return that object as an array, newest first. `GET /api/calibrations/due` is the same array limited to records due within 7 days. An overdue pH or DHT record raises a `maintenance` alert.

## System

`GET /api/system/time` returns `serverUtc`, `timeZoneId` (default `America/Chicago`), `utcOffsetSeconds`, `ntpEnabled`, `ntpSynced`, and `timeSource` (`ntp` or `manual`). `GET /api/dashboard` and `GET /api/system/status` include the same object as `time`. Readings and history stay UTC. `PUT /api/system/time` takes any of `useNtp`, `utcTime`, and `timeZoneId`. The body must include one of them. An unknown zone is 400. `utcTime` outside `2020-01-01T00:00:00Z` through `2100-01-01T00:00:00Z` is 400. `useNtp: false` while NTP is on requires `utcTime`. `utcTime` without `useNtp` selects manual time. `useNtp: true` enables NTP and clears a manual offset. A successful put broadcasts `TimeUpdated` and `SystemStatusUpdated`.

A client that connects or reconnects to `/hubs/live` receives `TimeUpdated` and `SystemStatusUpdated` immediately, each in its own send, so the UI clock and `serverVersion` do not wait for a poll. A failure of one send does not drop the other or the connection. The server checks NTP at startup, every hour, and every two minutes while NTP is enabled but not synchronized. When sync returns, or the host clock steps, it broadcasts `TimeUpdated` again. `clockSynced` follows `time.ntpSynced` when that bit is known, and otherwise stays the host-metrics value.

`GET /api/system/status`

`serverVersion` is the assembly informational version with `+` build metadata removed and a `v` prefix when that remainder is semantic versioning (`v1.0.0` from the development informational version `1.0.0`, `v4.1.2` from `4.1.2+commitsha`). `GET /api/dashboard` returns the same string. `hostUptimeSeconds` is the Pi uptime the System screen should show. It comes from the host-metrics document (`/proc/uptime` when this process collects host metrics, or the Flask push). It is null until that document has arrived. `serverUptimeSeconds` is how long this server process has been running, measured from `serverStartedUtc`. The rest of the confirmed system document is unchanged: `overallHealth` `ok` | `warning` | `critical`, `healthReasons` string array, `serverStartedUtc`, `hostname`, host metric numbers or null (`cpuTempC` is Celsius; Pi 5 `fanRpm` and `supplyVolts` stay null on a Pi 4), `hostMetricsStale` bool, `clockSynced` bool or null, `lastSensorReadingUtc`, `activeAlertCount`, `devices[]` with `id`, `nodeId`, `name`, `role`, `online`, and `services[]` with `name`, `status`, `lastRunUtc`, `lastError`. `piModel` is Flask `details.model`. `hostMetricsCollectedUtc` is Flask `collectedUtc`, and `hostMetricsStale` is true when that document is older than 30 seconds or the latest fetch failed. `databaseSizeMb` is the SQLite file size. `ipAddresses[0]` is a private LAN IPv4 address when the Pi has one. `services[]` keeps the background loops (`polling`, `aggregation`, `scheduler`, `automation`, `timers`) and then the host units from Flask `details.services`: `hydrotronics` and `host-metrics`. A systemd `active` unit is `running`, `failed` or a transitional state is `degraded`, and any other state is `stopped`.

`SystemStatusUpdated` sends this same object.

```json
{
  "overallHealth": "warning",
  "healthReasons": ["Host metrics unavailable"],
  "serverVersion": "v1.0.0",
  "serverStartedUtc": "2026-12-16T05:55:58.455Z",
  "serverUptimeSeconds": 54.8,
  "hostUptimeSeconds": null,
  "hostname": "cursor",
  "hostMetricsStale": true,
  "cpuTempC": null,
  "fanRpm": null,
  "supplyVolts": null,
  "activeAlertCount": 0,
  "devices": [
    { "id": "11111111-1111-4111-8111-111111111111", "nodeId": "climate-01", "name": "Tent Sensor", "role": "sensor", "online": false, "firmwareVersion": "sim-1.0.0" }
  ]
}
```

`GET /api/ui/snapshot` is the reload document. It adds `snapshotSeq` (number, also the `ETag`), `timeTrusted` bool, `targetStage` `fruiting`, the fruiting `setpoints`, schedules, cycles, alerts, timers, readings, latches, calibrations, actuators, desired states, and dosing. `POST /api/ui/restart-event` body `{ reason, bootId, previousBootId, downtimeSeconds }` records a UI restart and does not change outputs. `reason` is `normal_exit`, `crash`, `killed`, `os_restart`, or `unknown`.

`GET /api/dosing` adds `calibrationPaused` bool, `calibrationPauseReason` `calibration` or null, and `calibrationPausedUtc` timestamp or null. Those three are the wizard pause. They are separate from `locked` and `lockReason`, so ending a calibration does not clear the restart lock, and a restart does not clear a calibration pause that was still in progress.

`GET /api/system/restarts` is the restart log, newest first. `GET /api/nodes/{nodeId}/desired-state` is the node target. Its `ETag` is the revision. `offlinePolicy.missingCache` is `all_off`. `GET /api/dosing` is the dose lock, which stays locked after a restart.

```json
{
  "nodeId": "actuator-01",
  "revision": 1,
  "timeTrusted": true,
  "outputs": [
    { "actuatorId": "55555555-5555-4555-8555-555555555555", "actuator": "light", "state": "off", "source": "schedule", "endsInS": null, "maxOnSeconds": null }
  ],
  "offlinePolicy": { "mode": "cached_schedule", "serverWaitS": 60, "missingCache": "all_off", "dosingWhileOffline": "off", "noTrustedTime": "continuous_off" }
}
```

```json
{ "locked": true, "lockReason": "restart_until_probes_valid", "startedCount": 0, "completedCount": 0, "abortedCount": 0, "lockedUtc": "2026-12-16T05:55:58.115Z", "calibrationPaused": false, "calibrationPauseReason": null, "calibrationPausedUtc": null }
```
