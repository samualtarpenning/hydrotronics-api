# Hydrotronics API

Server for the strawberry tower. It runs on the garden Raspberry Pi, owns the SQLite database, and talks to three ESP8266 boards over MQTT. The touchscreen Pi only calls this HTTP API. There is no UI in this repo.

The kiosk is already aimed at `http://192.168.4.2:5080`. This process listens on port **5080**.

## Run

Requires the .NET 11 SDK.

```bash
dotnet run --project hydrotronics-api
```

`dotnet run` uses `Properties/launchSettings.json` and listens on `http://0.0.0.0:5080`. A published build does the same when `ASPNETCORE_URLS` is unset.

Publish for the Pi:

```bash
dotnet publish hydrotronics-api/hydrotronics-api.csproj \
  -c Release \
  -r linux-arm64 \
  --self-contained true \
  -o ./artifacts/linux-arm64
```

The database file is created at `data/hydrotronics-garden.db` next to the content root (override with `Garden:DatabasePath` or `Garden__DatabasePath`).

## HTTP

`GET /garden` returns the same shape as the kiosk `GardenSnapshot`: four pockets (Crown, Upper, Mid, Base), reservoir, and the three ESP nodes.

| Kiosk call | Request | |
| --- | --- | --- |
| read `Current` | `GET /garden` | snapshot |
| `WaterLevel(levelId)` | `POST /garden/levels/{levelId}/water` | pump on for that pocket |
| `StopPump()` | `POST /garden/pump/stop` | pump off |
| `SetLight(levelId, on)` | `POST /garden/levels/{levelId}/light` | body `{ "on": true }` |

Command responses are the updated snapshot. Pocket ids are `crown`, `upper`, `mid`, and `base`.

```bash
curl -s http://127.0.0.1:5080/garden
curl -s -X POST http://127.0.0.1:5080/garden/levels/base/water
curl -s -X POST http://127.0.0.1:5080/garden/pump/stop
curl -s -X POST http://127.0.0.1:5080/garden/levels/mid/light \
  -H 'Content-Type: application/json' \
  -d '{"on":false}'
```

Until a board has reported, the server simulates the tower: moisture dries, watering raises it, and the reservoir drops while the pump is on. Nodes look live (`online: true`) with the same status text as the kiosk mock. After the first message from a board, that node stays online only while reports arrive, and goes Down after 30 seconds of silence. Simulated moisture stops for a node once that board has been seen, so a real reading is not overwritten.

## MQTT

The client connects to a broker on this same Pi (`localhost:1883` by default). Tests and the HTTP API do not need the broker. If Mosquitto is down, commands are still stored in SQLite and published when the connection returns.

Topics under `hydrotronics/`:

| Direction | Topic | Payload |
| --- | --- | --- |
| server → pump board | `hydrotronics/reservoir/pump/set` | `{"on":true,"levelId":"base"}` or `{"on":false,"levelId":null}` |
| server → lights board | `hydrotronics/lights/{pocket}/set` | `{"on":true}` |
| tower board → server | `hydrotronics/tower/moisture` | `{"crown":78,"upper":63,"mid":48,"base":27}` |
| tower board → server | `hydrotronics/tower/{pocket}/moisture` | a number |
| reservoir board → server | `hydrotronics/reservoir/level` | `{"levelPercent":64}` or a number |
| any board → server | `hydrotronics/{tower\|reservoir\|lights}/heartbeat` | any payload; marks that node online |

Command topics are retained. The boards should publish a heartbeat or a reading every few seconds.

## Mosquitto on the Pi

```bash
sudo apt update
sudo apt install -y mosquitto mosquitto-clients
sudo systemctl enable --now mosquitto
```

The API uses `localhost`. The ESP8266 boards are on the garden LAN, so the broker also needs to listen on the Pi's LAN address. Create `/etc/mosquitto/conf.d/hydrotronics.conf`:

```
listener 1883
allow_anonymous true
```

```bash
sudo systemctl restart mosquitto
mosquitto_sub -h localhost -t 'hydrotronics/#' -v
```

Keep port 1883 on the garden network. Do not forward it to the internet.

## Tests

```bash
dotnet test
```

The tests use a temporary SQLite file and do not open a broker.
