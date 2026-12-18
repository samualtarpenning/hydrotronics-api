#!/usr/bin/env bash
# Idempotent install of Hydrotronics and host-metrics on the Raspberry Pi.
# Run from the extracted bundle: sudo bash install.sh
set -euo pipefail

if [[ "${EUID}" -ne 0 ]]; then
  echo "Run this script as root: sudo bash install.sh" >&2
  exit 1
fi

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP_SRC="${ROOT}/app"
METRICS_SRC="${ROOT}/tools/host-metrics"
API_UNIT_SRC="${ROOT}/deploy/hydrotronics.service"
METRICS_UNIT_SRC="${METRICS_SRC}/host-metrics.service"

for required in "${APP_SRC}/Hydrotronics.Api" "${METRICS_SRC}/app.py" "${METRICS_SRC}/requirements.txt" "${API_UNIT_SRC}" "${METRICS_UNIT_SRC}"; do
  if [[ ! -e "${required}" ]]; then
    echo "Bundle is missing ${required}" >&2
    exit 1
  fi
done

if ! id -u hydro >/dev/null 2>&1; then
  useradd --system --create-home --shell /usr/sbin/nologin hydro
fi
usermod -aG video hydro

install -d -o hydro -g hydro -m 0755 /opt/hydrotronics
install -d -o hydro -g hydro -m 0755 /opt/hydrotronics/tools/host-metrics
install -d -o hydro -g hydro -m 0755 /var/lib/hydrotronics

# Replace the published app. Leave the metrics virtualenv in place across reinstalls.
find /opt/hydrotronics -mindepth 1 -maxdepth 1 ! -name tools -exec rm -rf {} +
cp -a "${APP_SRC}/." /opt/hydrotronics/
find /opt/hydrotronics/tools/host-metrics -mindepth 1 -maxdepth 1 ! -name .venv -exec rm -rf {} +
cp -a "${METRICS_SRC}/." /opt/hydrotronics/tools/host-metrics/
chmod 0755 /opt/hydrotronics/Hydrotronics.Api

VENV="/opt/hydrotronics/tools/host-metrics/.venv"
if [[ ! -x "${VENV}/bin/python" ]]; then
  if ! python3 -m venv "${VENV}"; then
    apt-get update
    apt-get install -y python3-venv
    python3 -m venv "${VENV}"
  fi
fi
"${VENV}/bin/pip" install --upgrade pip
"${VENV}/bin/pip" install -r /opt/hydrotronics/tools/host-metrics/requirements.txt

chown -R hydro:hydro /opt/hydrotronics /var/lib/hydrotronics

EXISTING_KEY=""
if [[ -f /etc/systemd/system/hydrotronics.service ]]; then
  EXISTING_KEY="$(sed -n 's/^Environment=Auth__ApiKey=//p' /etc/systemd/system/hydrotronics.service | tail -n 1)"
fi

install -m 0644 "${METRICS_UNIT_SRC}" /etc/systemd/system/host-metrics.service
install -m 0644 "${API_UNIT_SRC}" /etc/systemd/system/hydrotronics.service
if [[ -n "${EXISTING_KEY}" && "${EXISTING_KEY}" != "replace-me" ]]; then
  python3 - "${EXISTING_KEY}" <<'PY'
import pathlib, sys
key = sys.argv[1]
path = pathlib.Path("/etc/systemd/system/hydrotronics.service")
lines = []
for line in path.read_text().splitlines():
    if line.startswith("Environment=Auth__ApiKey="):
        lines.append("Environment=Auth__ApiKey=" + key)
    else:
        lines.append(line)
path.write_text("\n".join(lines) + "\n")
PY
fi

if systemctl list-unit-files hydroponics.service --no-legend 2>/dev/null | grep -q '^hydroponics.service'; then
  systemctl disable --now hydroponics || true
fi

systemctl daemon-reload
systemctl enable --now host-metrics hydrotronics
systemctl restart host-metrics hydrotronics

deadline=$((SECONDS + 40))
while (( SECONDS < deadline )); do
  if systemctl is-active --quiet host-metrics && systemctl is-active --quiet hydrotronics; then
    break
  fi
  sleep 1
done

echo "host-metrics: $(systemctl is-active host-metrics || true)"
echo "hydrotronics: $(systemctl is-active hydrotronics || true)"
if ! systemctl is-active --quiet host-metrics || ! systemctl is-active --quiet hydrotronics; then
  systemctl --no-pager --full status host-metrics hydrotronics || true
  exit 1
fi

API_KEY="$(sed -n 's/^Environment=Auth__ApiKey=//p' /etc/systemd/system/hydrotronics.service | tail -n 1)"
if [[ "${API_KEY}" == "replace-me" ]]; then
  echo "Auth__ApiKey is still replace-me. Set it in /etc/systemd/system/hydrotronics.service before the Avalonia app connects."
fi

echo "---- host-metrics ----"
curl -fsS --retry 8 --retry-delay 1 --retry-connrefused http://127.0.0.1:5055/api/host-metrics | python3 -c '
import json, sys
doc = json.load(sys.stdin)
details = doc.get("details") or {}
print("model:", details.get("model"))
print("os:", details.get("osVersion"))
print("collectedUtc:", doc.get("collectedUtc"))
print("ipAddresses:", doc.get("ipAddresses"))
print("wifiSsid:", doc.get("wifiSsid"))
print("services:", details.get("services"))
print("overallHealth:", doc.get("overallHealth"))
'

echo "---- system status ----"
curl -fsS --retry 8 --retry-delay 1 --retry-connrefused -H "X-Api-Key: ${API_KEY}" http://127.0.0.1:8080/api/system/status | python3 -c '
import json, sys
doc = json.load(sys.stdin)
print("overallHealth:", doc.get("overallHealth"))
print("piModel:", doc.get("piModel"))
print("hostMetricsCollectedUtc:", doc.get("hostMetricsCollectedUtc"))
print("hostMetricsStale:", doc.get("hostMetricsStale"))
print("databaseSizeMb:", doc.get("databaseSizeMb"))
print("ipAddresses:", doc.get("ipAddresses"))
print("wifiSsid:", doc.get("wifiSsid"))
for service in doc.get("services") or []:
    print("service:", service.get("name"), service.get("status"))
'
