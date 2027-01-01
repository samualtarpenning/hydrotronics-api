# Architecture

`net11.0` is set once, in `Directory.Build.props`. Projects are Domain, Application, Infrastructure, Api, TimersService, and the xUnit tests. Domain has no dependencies. Application is pure decision code. Infrastructure is EF Core SQLite, the ESP client, the simulator, and the grow loop. The API is the HTTP and SignalR edge.

The clock for schedules is `America/Chicago`. Day and night follow the lighting schedule, not the wall clock. With no light schedule the phase is treated as day. The default crop is day-neutral / everbearing strawberry, and the default stage is vegetative.

Stage numbers are not copied into C#. `src/Hydrotronics.Infrastructure/Seed/stage-profiles.json` is an embedded resource and is imported when the database has no stages. Changing the active stage changes climate behavior because rules and alarms resolve their thresholds from the live stage at decision time.

## Control precedence

Highest first:

1. The relay board is offline. Every channel on that board is forced off.
2. Enabled interlocks. A metric interlock does nothing until its sensor exists. If the sensor exists but the reading is missing or faulted, the interlock fails safe off. Max-run is not in this generic trip list; it is the latch below.
3. Manual override and one-shot timer. The later `createdAt` wins. The same timestamp prefers the one-shot. `endsAt == now` is already expired.
4. Max-run latch. If the channel has been on longer than `actuator.maxRunSeconds` and any max-run interlock (the smaller of the two), it is forced off and latched. The latch releases only when the underlying demand is no longer on, so a schedule cannot chatter against the cap.
5. In-process v2 timer rules, when any enabled v2 rule owns that actuator. Interval rules pulse. If v2 owns the actuator and no rule applies at this second, the output is off.
6. Daily schedule and cycle timer. An enabled schedule owns the actuator: off outside its window. Inside the window, a cycle on the same actuator is allowed to pulse; without a cycle the schedule means on. Windowed cycles phase from today's window start. A window with equal start and end is empty. Overnight windows (start after end) are supported.
7. Automation rules, and only if the sensor is installed. If any rule that applies to this phase has an unhealthy source, the actuator fails safe off. A rule that wants off beats a rule that wants on. If rules exist for the actuator but none currently match, the result is off: automation owns it. Fail-safe does not cancel a schedule or a one-shot on a different layer.
8. Otherwise the channel holds.

A tripped or clearing safety latch forces the single pump off above schedules, overrides, and one-shots. Acknowledging the latch does not turn the pump on. The row clears only after that acknowledgement and a clear input reading, and it is still there after a restart. Startup reloads the stage, setpoints, schedules, alarms, overrides, one-shots, calibrations, latches, desired state, and the latest readings from SQLite. It expires timers that already ended, aborts an in-progress dose, and recomputes desired state at the current time. With no trusted clock, lights hold and the fan, exhaust, and pump stay off. A missing node cache is all outputs off; nothing turns on only because the server was down.

Photoperiod and irrigation stay on their schedules and cycles, so a humidity rule cannot take over the lights. Exhaust has no schedule, so the humidity and day-temperature rules own it. There is no night-temperature exhaust rule: the tent cannot be driven down to the night target by a fan.

An on command that an interlock would block is rejected with 409 and is not stored. Off is always accepted. One-shot revert means "run the next layer again", not "force off". The duration sent to the board is the one-shot remainder, the cycle on-phase remainder, or the max-run remainder. Schedules otherwise latch. Outputs are asserted once at process start so a board that booted all-off, or that expired a local timer while the server was down, catches up.

The vegetative profile's photoperiod target is 16 h from 06:00, and the irrigation target is 6 events in that window. The seeded pump cycle is 180 s on (the Cornell pulse), with the off time recomputed from the irrigation count and the light window. The 15 on / 45 off pair is only an example of the cycle API.

## Alarms

Warning and critical use the stage file's persistence and hysteresis. A high alarm clears only when the value is at or below the bound minus hysteresis. A null bound does not trip that side. Sensor faults (out of the physical or plausible range, rate of change, stale, stuck) suppress the crop alarm for that metric. The per-minute rate limit is judged over at least one minute, so a 5-second poll that steps 0.2 °F (0.111 °C, naively 1.33 °C/min) stays valid. A jump larger than one minute of the limit, or a rise that exceeds the limit across a minute, is still a fault. Humidity has no rate limit. Its physical maximum stays 80 %. The DHT11 stuck threshold is at least 1 because the file's 0.05 is finer than the sensor. A sensor that has never reported is not stale until it has been available longer than the stale limit, so boot does not alarm. Quality `sensorFault` is left out of hourly aggregates. Derived VPD is included.

VPD is `0.6108 * exp(17.27 * T / (T + 237.3)) * (1 - RH / 100)` and is computed when a valid temperature and humidity land within about two minutes. 22 °C and 60 % RH is about 1.058 kPa. Parameters with no sensor are stored and shown as inactive. The 24 hour average is displayed when samples exist and is not alarmed. Temperatures stay in °C. MQ135 air quality is stored as `airQuality` in ADC counts. It is not CO2 and not the VOC index, so those alarms stay inactive when only the MQ135 is installed. A counts sample that does not move is not a stuck fault. Dosing, CO2, tipburn, DLI end-of-day, PWM ramps, and redundant-sensor disagreement are stored or noted and not executed. Calibration records and a due list are stored; an overdue record raises a maintenance alert. There is no calibration wizard and no sensor driver beyond the existing DHT11 path. The server can poll a board that only serves `GET /getdata`.

## Background work

One loop polls, marks heartbeats older than 45 s offline, evaluates faults and alarms, runs control, persists live readings to SQLite once an hour, and aggregates. Polls and `POST /api/devices/{id}/readings` update the in-memory live store immediately. `GET /api/dashboard` and `GET /api/readings/current` read that store. `ReadingsReceived` is sent only when a value or error state changes. A device that has never been seen stays `unknown` until the timeout, and unknown is not "offline" on the status screen. Aggregation rebuilds about 48 hours of hourly buckets every 5 minutes and drops raw samples older than 14 days. MQ135 `airQuality` is included in those hourly buckets, so `GET /api/history?metric=airQuality&bucket=hour` keeps counts after the 48-hour live window. The five service names on the status screen are `polling`, `aggregation`, `scheduler`, `automation`, and `timers`.

Host metrics are a second loop. See [raspberry-pi.md](raspberry-pi.md). `HostMetrics:Source` is `Flask` by default, with `Native` (this machine's `/proc`) and `Push` (`POST /api/system/host-metrics`) as alternatives.

## Not in this cut

mDNS discovery is a stub. There is no dosing state machine, no CO2 injection, no tipburn night program, no DLI table, and no PWM sunrise ramp (the ramp minutes are kept in the imported `control_defaults` document). June-bearer photoperiod notes are stored and not applied automatically. A cycle that is open across a daylight-saving change can shift by an hour because the phase is computed in local time from the window start. The simulator restores relay memory from the database and the server reasserts device-side durations once at startup. Flask is not required for the API to boot. ESP8266 sketches are unchanged: a latch clears in the database when the stored input reads clear, without a node confirmation.
