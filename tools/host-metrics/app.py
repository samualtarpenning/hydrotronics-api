"""Host metrics for the Hydrotronics status screen.

Runs on the Raspberry Pi 4 (64-bit, Bookworm or Debian 13 trixie) and is the only
process that reads /proc, vcgencmd, and systemd. The .NET API polls
GET /api/host-metrics. The Avalonia UI never calls this process.

Pi 4 has no PMIC supply-voltage reading and no case-fan tachometer. fanRpm and
supplyVolts are always null. Do not call `vcgencmd pmic_read_adc`.
"""

import glob
import os
import platform
import socket
import subprocess
import threading
import time
from datetime import datetime, timezone

import psutil
from flask import Flask, jsonify

app = Flask(__name__)
_cache = {"t": 0.0, "data": None}
_lock = threading.Lock()
TTL = 10
SERVICES = ["hydrotronics", "host-metrics"]
LEGACY_UNITS = {"hydrotronics": "hydroponics"}
VCGENCMD = "/usr/bin/vcgencmd"

psutil.cpu_percent(interval=None)


def _sh(*cmd: str) -> str:
    try:
        completed = subprocess.run(cmd, capture_output=True, text=True, timeout=3)
        return completed.stdout.strip()
    except (OSError, subprocess.SubprocessError):
        return ""


def _service_state(name: str) -> str:
    state = _sh("systemctl", "is-active", name)
    if state != "active":
        legacy = LEGACY_UNITS.get(name)
        if legacy:
            legacy_state = _sh("systemctl", "is-active", legacy)
            if legacy_state == "active":
                return legacy_state
    return state or "unknown"


def _read(path: str) -> str | None:
    try:
        with open(path, encoding="utf-8", errors="replace") as handle:
            return handle.read()
    except OSError:
        return None


def _private_lan(address: str) -> bool:
    parts = address.split(".")
    if len(parts) != 4:
        return False
    try:
        octets = [int(part) for part in parts]
    except ValueError:
        return False
    if any(octet < 0 or octet > 255 for octet in octets):
        return False
    first, second = octets[0], octets[1]
    return first == 10 or (first == 192 and second == 168) or (first == 172 and 16 <= second <= 31)


def _link_local(address: str) -> bool:
    parts = address.split(".")
    return len(parts) == 4 and parts[0] == "169" and parts[1] == "254"


def _sort_ips(addresses: list[str]) -> list[str]:
    def rank(address: str) -> int:
        if _private_lan(address):
            return 0
        if _link_local(address):
            return 2
        return 1

    return sorted(addresses, key=lambda address: (rank(address), address))


def _nmcli_active_ssid(text: str) -> str | None:
    for line in text.splitlines():
        if not line.startswith("yes:"):
            continue
        raw = line[4:]
        chars: list[str] = []
        index = 0
        while index < len(raw):
            if raw[index] == "\\" and index + 1 < len(raw):
                chars.append(raw[index + 1])
                index += 2
                continue
            chars.append(raw[index])
            index += 1
        ssid = "".join(chars).strip()
        return ssid or None
    return None


def _wifi_ssid() -> str | None:
    ssid = _sh("iwgetid", "-r")
    if ssid:
        return ssid
    return _nmcli_active_ssid(_sh("nmcli", "-t", "-f", "active,ssid", "dev", "wifi"))


def _wifi_dbm(iface: str = "wlan0") -> int | None:
    text = _read("/proc/net/wireless")
    if not text:
        return None
    for line in text.splitlines()[2:]:
        if ":" not in line:
            continue
        name, rest = line.split(":", 1)
        if name.strip() != iface:
            continue
        parts = rest.split()
        if len(parts) < 3:
            return None
        try:
            level = float(parts[2].rstrip("."))
        except ValueError:
            return None
        if level > 0:
            level -= 256
        return int(level)
    return None


def _cpu_temp_c() -> float | None:
    text = _read("/sys/class/thermal/thermal_zone0/temp")
    if not text:
        return None
    try:
        return round(int(text.strip()) / 1000, 1)
    except ValueError:
        return None


def _throttled() -> int | None:
    if not os.path.isfile(VCGENCMD):
        return None
    text = _sh(VCGENCMD, "get_throttled")
    if "=" not in text:
        return None
    try:
        return int(text.split("=", 1)[1], 16)
    except ValueError:
        return None


def _disk(path: str) -> tuple[float | None, float | None, bool | None]:
    try:
        usage = psutil.disk_usage(path)
        read_only = bool(os.statvfs(path).f_flag & os.ST_RDONLY)
        return round(usage.free / 1e9, 2), usage.percent, read_only
    except OSError:
        return None, None, None


def _model() -> str | None:
    text = _read("/proc/device-tree/model")
    if not text:
        return None
    cleaned = text.rstrip("\x00").strip()
    return cleaned or None


def _os_version() -> str | None:
    try:
        return platform.freedesktop_os_release().get("PRETTY_NAME")
    except OSError:
        return None


def _uptime() -> float | None:
    text = _read("/proc/uptime")
    if not text:
        return None
    try:
        return float(text.split()[0])
    except (ValueError, IndexError):
        return None


def _clock_synced() -> bool | None:
    marker = "/run/systemd/timesync/synchronized"
    if os.path.exists(marker):
        return True
    text = _sh("timedatectl", "show", "-p", "NTPSynchronized", "--value").lower()
    if text in {"yes", "true"}:
        return True
    if text in {"no", "false"}:
        return False
    return None


def collect() -> dict:
    disk_path = os.environ.get("HYDRO_DISK_PATH") or "/"
    free_gb, used_pct, read_only = _disk(disk_path)
    flags = _throttled()

    def bit(mask: int) -> bool | None:
        if flags is None:
            return None
        return bool(flags & mask)

    cpu = _cpu_temp_c()
    under_now = bit(0x1)
    under_boot = bit(0x10000)
    throttled = None if flags is None else bool(flags & 0x4 or flags & 0x8)
    wifi = _wifi_dbm()
    clock = _clock_synced()
    try:
        memory = psutil.virtual_memory()
        memory_pct = memory.percent
        memory_mb = memory.total // 2**20
    except OSError:
        memory_pct = None
        memory_mb = None
    try:
        load = round(os.getloadavg()[0], 2)
    except OSError:
        load = None
    try:
        addresses = [
            address.address
            for name, items in psutil.net_if_addrs().items()
            if name != "lo"
            for address in items
            if address.family == socket.AF_INET
        ]
    except OSError:
        addresses = []

    services = {name: _service_state(name) for name in SERVICES}
    document = {
        "collectedUtc": datetime.now(timezone.utc).isoformat(timespec="seconds").replace("+00:00", "Z"),
        "hostUptimeSeconds": _uptime(),
        "cpuTempC": cpu,
        "cpuThrottled": throttled,
        "underVoltage": under_now,
        "underVoltageSinceBoot": under_boot,
        "diskFreeGb": free_gb,
        "diskUsedPercent": used_pct,
        "filesystemReadOnly": read_only,
        "ipAddresses": _sort_ips(addresses),
        "wifiSsid": _wifi_ssid(),
        "wifiSignalDbm": wifi,
        "clockSynced": clock,
        "details": {
            "cpuLoadPercent": psutil.cpu_percent(interval=None),
            "load1m": load,
            "memoryUsedPercent": memory_pct,
            "memoryTotalMb": memory_mb,
            "model": _model(),
            "osVersion": _os_version(),
            "services": services,
            "fanRpm": None,
            "supplyVolts": None,
            "throttledFlags": None if flags is None else hex(flags),
        },
    }
    reasons: list[str] = []
    critical = False
    if cpu is not None and cpu >= 80:
        reasons.append("CPU temperature critical")
        critical = True
    elif cpu is not None and cpu >= 70:
        reasons.append("CPU temperature high")
    if under_now:
        reasons.append("Undervoltage detected")
        critical = True
    elif under_boot:
        reasons.append("Undervoltage occurred since boot")
    if throttled:
        reasons.append("CPU throttled")
    if read_only:
        reasons.append("Filesystem is read-only")
        critical = True
    if free_gb is not None and free_gb < 0.5:
        reasons.append("Disk almost full")
        critical = True
    elif free_gb is not None and free_gb < 2:
        reasons.append("Low disk space")
    if wifi is not None and wifi < -75:
        reasons.append("Weak Wi-Fi signal")
    if clock is False:
        reasons.append("Clock not synced (NTP)")
    for name, state in services.items():
        if state != "active":
            reasons.append(f"Service {name} is {state}")
    document["overallHealth"] = "critical" if critical else ("warning" if reasons else "ok")
    document["healthReasons"] = reasons
    return document


@app.get("/api/host-metrics")
def host_metrics():
    with _lock:
        if _cache["data"] is None or time.monotonic() - _cache["t"] > TTL:
            _cache["t"] = time.monotonic()
            _cache["data"] = collect()
        return jsonify(_cache["data"])


if __name__ == "__main__":
    app.run(host="127.0.0.1", port=5055)
