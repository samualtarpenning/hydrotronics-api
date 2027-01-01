# Reports API

Desktop Reports reads these routes. Send `X-Api-Key` on every call. JSON is camelCase. Timestamps are UTC with a `Z` suffix. Recording starts when this version is deployed; earlier rows are absent unless noted.

List routes share `from` and `to` (ISO-8601 UTC). The default window is the last 7 days. A span longer than 366 days is 400. `page` is 1-based and defaults to 1. `pageSize` defaults to 100 and cannot exceed 500. The body is `{ items, total, page, pageSize }`, newest first. An unknown filter value returns an empty `items` list.

## Capabilities

`GET /api/capabilities`

```json
{
  "reportSources": ["actuatorCommands", "ruleHistory", "rssiHistory", "stages", "dosing", "harvests", "mq135History", "relayWattage"],
  "sources": [
    { "id": "actuatorCommands", "earliest": "2027-01-01T00:00:00.000Z", "latest": "2027-01-01T00:05:00.000Z", "count24h": 12 },
    { "id": "mq135History", "earliest": null, "latest": null, "count24h": 0 }
  ]
}
```

`earliest` and `latest` are the first and last stored timestamps for that source, or null when none exists yet. `count24h` is how many rows landed in the last 24 hours. `mq135History` uses existing air-quality readings and hourly aggregates, which may predate this deploy. On startup the server backfills hourly MQ135 rows from raw `airQuality` samples still inside the 48-hour window, then logs `Report sources recording`.

## Actuator commands

`GET /api/actuators/commands?from&to&actuator=lights|pump|fan|exhaust&page&pageSize`

Every relay command issued to an ESP8266 is stored once, including the final failure after HTTP retries. Manual REST commands and overrides use `manual`. V2 timers, legacy schedules, and cycle timers use `timer`. Automation rules use `rule`. Safety interlocks, fail-safe, untrusted-clock safe-off, startup reassert, and a device-reported state that differs from the last recorded state use `system`. SignalR does not command relays; the kiosk and desktop use the REST routes. Optional extras: `deviceId`, `success`, `error`, `detail`.

```json
{
  "items": [
    {
      "id": 12,
      "ts": "2027-01-01T00:00:00.000Z",
      "actuator": "pump",
      "state": "on",
      "source": "manual",
      "ruleId": null,
      "user": null,
      "deviceId": "22222222-2222-4222-8222-222222222222",
      "success": true,
      "error": null,
      "detail": "One-shot timer."
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

Data starts at deploy, from the existing command path.

## Rule history

`GET /api/v2/timers/rules/history?from&to&ruleId&page&pageSize`

`result` is `fired`, `skipped`, or `failed`. A run blocked by a safety interlock or a manual override is `skipped` with a `reason`. An automation rule whose condition is false is `skipped` with `condition false`. A row is written only when that decision changes, not on every control tick. This route stays on the main API when `TimersService:BaseUrl` points at the standalone timers process.

```json
{
  "items": [
    {
      "id": 4,
      "ts": "2027-01-01T00:00:00.000Z",
      "ruleId": "0f8c2a1e-6b44-4d2a-9c1f-2b7e0a91d123",
      "ruleName": "Photoperiod",
      "action": "on",
      "result": "fired",
      "reason": null
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

Data starts at deploy.

## RSSI history

`GET /api/devices/rssi-history?from&to&deviceId&resolution=raw|hourly&page&pageSize`

Samples come from heartbeats and status polls, at most one raw row per device per minute. The ESP8266 field is `rssi` on `GET /api/status` and on `POST /api/devices/{id}/heartbeat`, which uses the same status object. Both checked-in sketches send `WiFi.RSSI()`. A board that only serves `GET /getdata` does not send RSSI; that firmware would need an `rssi` field on `/getdata`. The server does not invent a value. Raw rows are kept 30 days. Hourly rows are kept 1 year. Hourly `rssiDbm` is the average; `minDbm` and `maxDbm` are optional extras.

```json
{
  "items": [
    {
      "ts": "2027-01-01T00:00:00.000Z",
      "deviceId": "11111111-1111-4111-8111-111111111111",
      "deviceName": "Tent Sensor",
      "rssiDbm": -58
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

Data starts at deploy.

## MQ135 history older than 48 hours

Air quality is metric `airQuality` (MQ135 ADC counts). Live samples stay in memory for 48 hours. The aggregation loop writes hourly min/max/average rows for `airQuality` the same way it does for temperature, humidity, and pH. Those hourly rows are not dropped at 48 hours.

Use `GET /api/history?metric=airQuality&bucket=hour` (or `bucket=day`). Each point uses the existing fields `time`, `min`, `max`, `average`, and `sampleCount`. Raw points remain on `GET /api/history?metric=airQuality&bucket=raw` for the raw retention window (14 days by default).

Hourly MQ135 data starts when the first valid counts sample is aggregated after deploy. Samples already stored before deploy are included on the next aggregation pass if they still fall inside the 48-hour rebuild window; older raw rows are rolled up only if an hourly row was already written.

## Relay wattage

`GET /api/settings/relay-wattage` and `PUT /api/settings/relay-wattage`

Each field is watts, nullable, and must be between 0 and 5000 when set. Values are stored in SQLite.

```json
{ "lights": 40, "pump": 18, "fan": 6, "exhaust": null }
```

Data starts when a value is first saved.

## Stage history

The stored grow stages are `propagation`, `vegetative`, `flowering`, and `fruiting`. History also accepts `dormant`, which has no profile. `PUT /api/stages/active` still changes the live profile and now closes the open history row. `POST /api/stages` does the same from Reports: it closes the open stage at `startedAt` and opens the new one. When the new key is a stored growth stage, that key also becomes the active stage. On first boot after this deploy the current active stage is seeded as an open row.

`GET /api/stages/history?from&to&page&pageSize`

`POST /api/stages` body `{ stage, startedAt, note }`

```json
{
  "items": [
    {
      "id": 2,
      "stage": "flowering",
      "startedAt": "2027-01-01T00:00:00.000Z",
      "endedAt": null,
      "note": "buds"
    }
  ],
  "total": 2,
  "page": 1,
  "pageSize": 100
}
```

The seeded open row starts at deploy. Earlier stage changes were not recorded.

## Dosing records

`GET /api/dosing` is unchanged. Reports uses `GET` and `POST /api/dosing/records`. There is no auto-dosing state machine in this cut, and no code path delivers a dose, so POST stores `source` `manual`. If an auto-dosing path is added later, it must call the same recorder with `source` `auto`. `amountMl` must be greater than 0. Optional `phBefore` and `phAfter` must be 0–14.

```json
{
  "items": [
    {
      "id": 1,
      "ts": "2027-01-01T00:00:00.000Z",
      "kind": "phDown",
      "amountMl": 2.5,
      "source": "manual",
      "note": "manual"
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

Data starts at deploy.

## Harvests

`GET /api/harvests?from&to&page&pageSize`, `POST /api/harvests`, `PUT /api/harvests/{id}`, `DELETE /api/harvests/{id}`

`date` is a calendar date `YYYY-MM-DD`. `weightGrams` is required and must be at least 0. `count` is optional and must be at least 0. `grade` is `A`, `B`, or `cull`.

```json
{
  "items": [
    {
      "id": 1,
      "date": "2027-01-01",
      "weightGrams": 120.5,
      "count": 8,
      "grade": "A",
      "note": "first"
    }
  ],
  "total": 1,
  "page": 1,
  "pageSize": 100
}
```

Data starts when the first harvest is saved.

