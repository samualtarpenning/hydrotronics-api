# Timers API (`/api/v2`)

The main API hosts `/api/v2/timers/*` and `/api/v2/settings/*` in-process on port 8080 when `TimersService:BaseUrl` is empty. That is the supported default. Send `X-Api-Key` on every call. JSON is camelCase.

`daysOfWeek` accepts full names (`Monday`), 3-letter abbreviations in any case (`mon`, `Mon`), and ISO numbers (`1` = Monday … `7` = Sunday). Responses always use full English names. `deviceKind` accepts `light` and `lights`. If `actuatorId` is omitted or is not a known actuator id (for example `"act-lights"`), the server stores the real actuator for that kind and returns that id.

## Create a rule

```http
POST /api/v2/timers/rules
X-Api-Key: dev-frontend-key
Content-Type: application/json

{
  "actuatorId": "act-lights",
  "deviceKind": "light",
  "name": "Photoperiod",
  "enabled": true,
  "priority": 1,
  "mode": "Window",
  "daysOfWeek": ["mon", "Tue", 3],
  "startTime": "06:00:00",
  "endTime": "22:00:00",
  "desiredOn": true
}
```

```json
{
  "id": "0f8c2a1e-6b44-4d2a-9c1f-2b7e0a91d123",
  "actuatorId": "55555555-5555-4555-8555-555555555555",
  "deviceKind": "lights",
  "name": "Photoperiod",
  "enabled": true,
  "priority": 1,
  "mode": "Window",
  "daysOfWeek": ["Monday", "Tuesday", "Wednesday"],
  "startTime": "06:00:00",
  "endTime": "22:00:00",
  "desiredOn": true,
  "onSeconds": null,
  "offSeconds": null,
  "windowStart": null,
  "windowEnd": null,
  "followPhotoperiod": false,
  "createdAtUtc": "2026-12-23T02:00:00.000Z",
  "updatedAtUtc": "2026-12-23T02:00:00.000Z"
}
```

Overlapping enabled rules on the same device return 409 Problem Details with `conflictingRuleIds`.

## Batch create

```http
POST /api/v2/timers/rules/batch
X-Api-Key: dev-frontend-key
Content-Type: application/json

{
  "replaceExisting": "devices",
  "dryRun": false,
  "rules": [
    {
      "deviceKind": "pump",
      "name": "Pulse",
      "mode": "Interval",
      "onSeconds": 2,
      "offSeconds": 3,
      "windowStart": "06:00:00",
      "windowEnd": "22:00:00"
    }
  ]
}
```

`replaceExisting` is `none` (default), `all`, `devices`, or `devicesAndDays`. At most 100 rules. The write is one transaction: every rule is validated first, including overlaps against the post-replace state.

```json
{
  "created": [
    {
      "id": "7c1d9e20-4a55-4b18-8f0e-91aa22bb33cc",
      "actuatorId": "66666666-6666-4666-8666-666666666666",
      "deviceKind": "pump",
      "name": "Pulse",
      "enabled": true,
      "priority": 0,
      "mode": "Interval",
      "daysOfWeek": ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"],
      "startTime": null,
      "endTime": null,
      "desiredOn": null,
      "onSeconds": 2,
      "offSeconds": 3,
      "windowStart": "06:00:00",
      "windowEnd": "22:00:00",
      "followPhotoperiod": false,
      "createdAtUtc": "2026-12-23T02:00:00.000Z",
      "updatedAtUtc": "2026-12-23T02:00:00.000Z"
    }
  ],
  "updated": [],
  "deleted": ["aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"],
  "dryRun": false
}
```

Invalid fields return 400 `ValidationProblemDetails` with keys such as `rules[1].onSeconds`. Overlaps return 409 with the conflicting indexes in `errors`.

## Preview

```http
GET /api/v2/timers/preview?date=2026-12-23&deviceKind=fan
X-Api-Key: dev-frontend-key
```

`devices[].intervals` is unchanged. `devices[].segments` covers the full `0..86400` day. Gaps use `"source": "default"` and `"on": false`. For today's date, active manual overrides from the actuator override store are layered on top with `"source": "override"`.

```json
{
  "date": "2026-12-23",
  "timeZone": "America/Chicago",
  "devices": [
    {
      "deviceKind": "fan",
      "actuatorId": "77777777-7777-4777-8777-777777777777",
      "intervals": [
        {
          "startTime": "06:00:00",
          "endTime": "07:00:00",
          "ruleId": "0f8c2a1e-6b44-4d2a-9c1f-2b7e0a91d123",
          "ruleName": "Fan morning",
          "mode": "Window",
          "desiredOn": true
        }
      ],
      "segments": [
        { "startSecond": 0, "endSecond": 21600, "on": false, "source": "default", "ruleId": null, "ruleName": null },
        { "startSecond": 21600, "endSecond": 25200, "on": true, "source": "rule", "ruleId": "0f8c2a1e-6b44-4d2a-9c1f-2b7e0a91d123", "ruleName": "Fan morning" },
        { "startSecond": 25200, "endSecond": 86400, "on": false, "source": "default", "ruleId": null, "ruleName": null }
      ]
    }
  ]
}
```

## Control and live updates

When rules are hosted in-process, the grow loop evaluates v2 rules on the same path that sends ESP relay commands and broadcasts `ActuatorStateChanged`. Precedence is safety interlocks, then manual override, then v2 timer rules, then legacy schedules and automation, then default off. Interval rules pulse on and off. A relay command is sent only when the desired state changes.

Creating, updating, deleting, enabling, disabling, or batch-applying a v2 rule broadcasts the existing `TimersUpdated` event. The first payload argument is still the timer list. A second argument carries `rulesVersion` and `changedRuleIds`.
