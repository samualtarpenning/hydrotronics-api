# Reports API

Desktop Reports reads these routes. Send `X-Api-Key` on every call. JSON is camelCase. Timestamps are UTC with a `Z` suffix. Recording starts when this version is deployed; earlier rows are absent unless noted.

List routes share `from` and `to` (ISO-8601 UTC). The default window is the last 7 days. A span longer than 366 days is 400. `page` is 1-based and defaults to 1. `pageSize` defaults to 100 and cannot exceed 500. The body is `{ items, total, page, pageSize }`, newest first. An unknown filter value returns an empty `items` list.

## Capabilities

`GET /api/capabilities`

```json
{
  "reportSources": ["actuatorCommands", "ruleHistory", "rssiHistory", "mq135History", "relayWattage"],
  "sources": [
    { "id": "actuatorCommands", "earliest": "2027-01-01T00:00:00.000Z" },
    { "id": "mq135History", "earliest": null }
  ]
}
```

`earliest` is the first stored row for that source, or null when none exists yet. `mq135History` uses existing air-quality readings and hourly aggregates, which may predate this deploy.

## Actuator commands

`GET /api/actuators/commands?from&to&actuator=lights|pump|fan|exhaust&page&pageSize`

Every relay command issued to an ESP8266 is stored, including failures. Safety interlocks and other automatic actions use `source` `system`. Optional extras: `deviceId`, `success`, `error`, `detail`.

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

`result` is `fired`, `skipped`, or `failed`. A run blocked by a safety interlock or a manual override is `skipped` with a `reason`. This route stays on the main API when `TimersService:BaseUrl` points at the standalone timers process.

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

Samples come from heartbeats and status polls, at most one raw row per device per minute. Raw rows are kept 30 days. Hourly rows are kept 1 year. Hourly `rssiDbm` is the average; `minDbm` and `maxDbm` are optional extras.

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
