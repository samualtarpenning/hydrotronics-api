# Raspberry Pi deployment

The controller runs on a **Raspberry Pi 4** with **64-bit Raspberry Pi OS (Bookworm)**. The same board hosts three processes:

- the Avalonia touch UI
- this ASP.NET Core API, listening on the LAN
- the Flask host-metrics app, listening only on `127.0.0.1:5055`

Publish the API for **linux-arm64**. Pi 5-only readings are null on this board: `fanRpm` and `supplyVolts`. The metrics app does not call `vcgencmd pmic_read_adc`.

The Pi 4 has no battery-backed clock. This service treats time as trusted only when systemd timesync says the clock is synchronized (`Hydrotronics:TimeTrust` defaults to `auto`; `Hydroponics:TimeTrust` is still read when the new value is absent). After a power cut with no internet, time stays untrusted: lights hold their last state, and the fan, exhaust, and pump stay off until NTP syncs. There is no DS3231 on this board.

`sudo bash deploy/install-updater.sh` installs `/usr/local/bin/hydrotronics-time` and allows `samual` and the `hydro` service user to run only that program with sudo. It enables `systemd-timesyncd` when chrony has not replaced it, so the Pi keeps the last timestamp in `/var/lib/systemd/timesync/clock` and syncs on boot. `hydrotronics-time-sync.timer` runs `ensure-sync` 30 seconds after boot and then hourly. The API also retries every two minutes while NTP is on but not synced, and pushes `TimeUpdated` when the clock recovers. A manual clock (`NTP=no`) is left alone. `GET` and `PUT /api/system/time` are the UI's clock.

## Publish

Do not switch on invariant globalization. Schedules use the `America/Chicago` time zone, and that needs the operating system's time-zone data.

```bash
dotnet publish src/Hydrotronics.Api -c Release -r linux-arm64 --self-contained true -o ./artifacts/pi
```

Copy `artifacts/pi` to `/opt/hydrotronics` on the Pi. Copy `tools/host-metrics` to `/opt/hydrotronics/tools/host-metrics`. The service account stays `hydro`.

```bash
sudo useradd --system --create-home --shell /usr/sbin/nologin hydro
sudo usermod -aG video hydro
sudo mkdir -p /var/lib/hydrotronics
sudo chown hydro:hydro /var/lib/hydrotronics
```

`vcgencmd` opens `/dev/vcio`, which is owned by the `video` group. The metrics unit sets `SupplementaryGroups=video` and calls `/usr/bin/vcgencmd` by absolute path.

## Host metrics

```bash
cd /opt/hydrotronics/tools/host-metrics
python3 -m venv .venv
.venv/bin/pip install -r requirements.txt
sudo cp host-metrics.service /etc/systemd/system/host-metrics.service
sudo systemctl daemon-reload
sudo systemctl enable --now host-metrics
curl -s http://127.0.0.1:5055/api/host-metrics
```

On a Pi 4 the JSON has `"fanRpm": null` and `"supplyVolts": null`. `details.model` is a Pi 4 string such as `Raspberry Pi 4 Model B Rev 1.5`, and `details.osVersion` is the OS pretty name (Bookworm or Debian 13 trixie). `ipAddresses` lists private LAN IPv4 addresses first, because the System screen shows `ipAddresses[0]`. Wi-Fi SSID comes from `iwgetid -r`. If that is empty, the app reads the active SSID from `nmcli -t -f active,ssid dev wifi`. Disk figures follow `HYDRO_DISK_PATH` (default `/`, the SD card). A missing sysfs file or a missing `vcgencmd` leaves that field null instead of failing the request.

The API's unit is `After=host-metrics.service` and `Wants=host-metrics.service`. It does **not** `Requires=` the metrics service. If Flask is down, the API still starts. `GET /api/system/status` then sets `hostMetricsStale` and adds the warning `Host metrics unavailable`, and the touch UI keeps reading that one .NET endpoint.

## API service

`deploy/hydrotronics.service` is the unit. Set `Auth__ApiKey` before enabling it, and set `Hydrotronics__Mode=Hardware` so the process polls the ESP8266 boards instead of the simulator. `Hydroponics__Mode` still applies when the new variable is unset. The SQLite file is `/var/lib/hydrotronics/hydrotronics.db`. On startup, if that file is missing and `/var/lib/hydroponics/hydroponics.db` exists, the process moves the old database and its `-wal` and `-shm` files to the new path. If the move fails, it opens the old file. A database that is already at the new path is left in place. Relative paths are resolved from the content root; the unit uses an absolute path so the working directory cannot move the database.

```bash
sudo cp deploy/hydrotronics.service /etc/systemd/system/hydrotronics.service
sudo cp deploy/systemd/hydrotronics-timers.service /etc/systemd/system/hydrotronics-timers.service
sudo systemctl daemon-reload
sudo systemctl enable --now hydrotronics-timers hydrotronics
```

The timers unit listens on `127.0.0.1:8081` and stores `/var/lib/hydrotronics/hydrotronics-timers.db`. Set `Auth__ApiKey` on that unit to the same frontend key as the API. The API unit sets `TimersService__BaseUrl=http://127.0.0.1:8081` so kiosk and desktop clients keep using port 8080.

If this Pi already has the old unit, stop it after the new one is enabled: `sudo systemctl disable --now hydroponics`.

`host-metrics.service` keeps that unit name. Its working directory and executable path are under `/opt/hydrotronics`. It reports the API unit as `hydrotronics`, and treats a still-active `hydroponics` unit as active during the switch.

The process listens on `0.0.0.0:8080`. Keep that port on the LAN. A typical `nftables` or `ufw` rule allows port 8080 only from the greenhouse subnet and leaves port 5055 closed to everything except localhost. There is no HTTPS redirect: this is a LAN appliance, and the Avalonia app is not a browser.

```bash
sudo ufw allow from 192.168.1.0/24 to any port 8080 proto tcp
```

Replace `192.168.1.0/24` with the real subnet. Do not publish 8080 or 5055 on the router.

## What the status screen is showing

`GET /api/system/status` is the only host snapshot the UI reads. .NET polls Flask every 10 seconds with a 2 second timeout and one short retry, and it caches the last good document. `hostMetricsStale` is true when that fetch has not succeeded for 30 seconds or the latest attempt failed.

Flask's `overallHealth` and `healthReasons` are the host half. .NET then adds its own reasons: a device offline, no sensor reading for more than 5 minutes, a degraded background service, weak Wi-Fi on an ESP node (below -75 dBm), and `Host metrics unavailable`. `filesystemReadOnly` forces critical. `underVoltageSinceBoot` is at least a warning. The worst rank wins.

`databaseSizeMb` is the size of the SQLite file on disk. Disk free space is the Flask figure for the SD card, not a second measurement inside .NET. `piModel` is copied from Flask `details.model`, and `hostMetricsCollectedUtc` is copied from `collectedUtc`. Flask `details.services` for `hydrotronics` and `host-metrics` are merged into `services[]` as `running`, `degraded`, or `stopped`.

## Updates

Pushes to `master` publish a non-prerelease GitHub Release tagged `vMAJOR.MINOR.PATCH`. The rules, including Conventional Commits and `workflow_dispatch` bumps, are in [deploy/README.md](../deploy/README.md).

On the Pi, with no `--tag`, `hydrotronics-update` downloads GitHub's latest release (`/releases/latest/download/`). Pin or roll back with an explicit tag:

```bash
sudo hydrotronics-update --check
sudo hydrotronics-update --tag v1.0.0
```

`--check` prints `installed-version` and `available-version`. A successful update records `/opt/hydrotronics/.release-version`. Re-run `sudo bash deploy/install-updater.sh` once after this change so the Pi picks up that script. Until then, an already installed updater still follows the literal `latest` tag, which the release workflow keeps moving.
