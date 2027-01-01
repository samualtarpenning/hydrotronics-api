# Hydrotronics

LAN backend for a two-node strawberry hydroponics tent: a DHT11 sensor ESP8266 and a four-relay ESP8266, with stage profiles, timers, and a status snapshot for the Avalonia screen on the same Raspberry Pi 4.

Target framework is `net11.0`, set only in `Directory.Build.props`. The API runs without hardware when `Hydrotronics:Mode` is `Simulated`. An existing `Hydroponics` configuration section is still read when the matching `Hydrotronics` value is absent. The default database is `data/hydrotronics.db`. If that file is missing and `data/hydroponics.db` is present, startup moves the old file, including its `-wal` and `-shm` sidecars.

```bash
dotnet test Hydrotronics.slnx
dotnet run --project src/Hydrotronics.Api --urls http://127.0.0.1:5080
dotnet run --project src/Hydrotronics.TimersService --urls http://127.0.0.1:8081
```

The timers service owns `/api/v2/timers` and `/api/v2/settings` and its SQLite file (`TimersService:DatabasePath`, default `/var/lib/hydrotronics/hydrotronics-timers.db`). Leave `TimersService:BaseUrl` empty on the main API to host those routes in-process. Set it to `http://127.0.0.1:8081` when the standalone service is running. The systemd unit is `deploy/systemd/hydrotronics-timers.service`.

Swagger is at `http://127.0.0.1:5080/swagger`. Use Authorize to send `X-Api-Key` (`dev-frontend-key`) on frontend routes, and `X-Device-Key` (`sim-sensor-key` on the seeded sensor) on `POST /api/devices/{id}/heartbeat` and `POST /api/devices/{id}/readings`.

| Document | What it covers |
| --- | --- |
| [docs/README.md](docs/README.md) | Projects, control precedence, alarms |
| [docs/api.md](docs/api.md) | Routes, keys, SignalR events |
| [docs/REPORTS-API.md](docs/REPORTS-API.md) | Reports tab sources, paging, and MQ135 hourly history |
| [docs/timers-api.md](docs/timers-api.md) | v2 timer rules, batch, preview, and relay control |
| [docs/esp8266.md](docs/esp8266.md) | The two board contracts and sketches |
| [docs/raspberry-pi.md](docs/raspberry-pi.md) | Pi 4, Bookworm, linux-arm64, Flask, systemd |
| [deploy/README.md](deploy/README.md) | Semantic versions and the Pi updater |
| [docs/updates.md](docs/updates.md) | Updates center Phase 1, Pi setup, kiosk `--source` flag |

Host CPU, disk, voltage, and clock come from `tools/host-metrics` on the Pi. On a Pi 4, `fanRpm` and `supplyVolts` are null.
