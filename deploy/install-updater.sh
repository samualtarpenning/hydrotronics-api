#!/usr/bin/env bash
# Installs the root helpers the API is allowed to sudo, plus the boot/hourly NTP timer.
# Usage:
#   sudo bash deploy/install-updater.sh
#   sudo bash deploy/install-updater.sh deploy/hydrotronics-update.sh
#   sudo bash deploy/install-updater.sh deploy/hydrotronics-update.sh deploy/hydrotronics-time.sh
set -euo pipefail

usage() {
  cat <<'EOF'
Usage: sudo bash deploy/install-updater.sh [hydrotronics-update.sh] [hydrotronics-time.sh]

With no paths, downloads the scripts from the master branch.
Installs:
  /usr/local/bin/hydrotronics-update
  /usr/local/bin/hydrotronics-time
  /etc/systemd/system/hydrotronics-time-sync.service
  /etc/systemd/system/hydrotronics-time-sync.timer
Passwordless sudo is granted to samual for the updater, and to samual and hydro
for the time helper only. hydro is the systemd user of hydrotronics.service.
EOF
}

if [[ "${EUID}" -ne 0 ]]; then
  echo "Run this script as root: sudo bash deploy/install-updater.sh" >&2
  exit 1
fi

if [[ $# -gt 2 ]]; then
  echo "too many arguments" >&2
  usage >&2
  exit 2
fi

if [[ $# -ge 1 && ( "${1}" == "-h" || "${1}" == "--help" ) ]]; then
  usage
  exit 0
fi

downloads=()
cleanup() {
  local status=$?
  trap - EXIT
  local path
  if ((${#downloads[@]})); then
    for path in "${downloads[@]}"; do
      rm -f "${path}"
    done
  fi
  exit "${status}"
}
trap cleanup EXIT

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

FETCHED=""
download() {
  local url="$1"
  local dest
  dest="$(mktemp)"
  downloads+=("${dest}")
  curl -fsSL --retry 5 --retry-delay 2 --retry-connrefused -o "${dest}" "${url}"
  if [[ ! -s "${dest}" ]]; then
    echo "downloaded file is empty: ${url}" >&2
    exit 1
  fi
  FETCHED="${dest}"
}

install_program() {
  local src="$1"
  local dest="$2"
  if [[ ! -f "${src}" ]]; then
    echo "script not found: ${src}" >&2
    exit 1
  fi
  bash -n "${src}"
  install -o root -g root -m 0755 "${src}" "${dest}"
  bash -n "${dest}"
  chown root:root "${dest}"
  chmod 0755 "${dest}"
  echo "Installed ${dest}"
}

install_sudoers() {
  local path="$1"
  shift
  local tmp
  tmp="$(mktemp)"
  downloads+=("${tmp}")
  printf '%s\n' "$@" > "${tmp}"
  visudo -cf "${tmp}"
  install -o root -g root -m 0440 "${tmp}" "${path}"
  if ! visudo -cf "${path}"; then
    rm -f "${path}"
    echo "sudoers validation failed; removed ${path}" >&2
    exit 1
  fi
  echo "Installed ${path}"
}

install_unit() {
  local src="$1"
  local name
  name="$(basename "${src}")"
  if [[ ! -f "${src}" ]]; then
    echo "unit not found: ${src}" >&2
    exit 1
  fi
  install -o root -g root -m 0644 "${src}" "/etc/systemd/system/${name}"
  echo "Installed /etc/systemd/system/${name}"
}

install -d -o root -g root -m 0755 /usr/local/bin

repo="https://raw.githubusercontent.com/samualtarpenning/hydrotronics-api/master/deploy"
updater_src=""
time_src=""
if [[ $# -ge 1 ]]; then
  updater_src="$1"
else
  download "${repo}/hydrotronics-update.sh"
  updater_src="${FETCHED}"
fi

if [[ $# -ge 2 ]]; then
  time_src="$2"
elif [[ $# -eq 1 ]]; then
  time_src="$(cd "$(dirname "$1")" && pwd)/hydrotronics-time.sh"
  if [[ ! -f "${time_src}" ]]; then
    time_src="${script_dir}/hydrotronics-time.sh"
  fi
else
  download "${repo}/hydrotronics-time.sh"
  time_src="${FETCHED}"
fi

install_program "${updater_src}" /usr/local/bin/hydrotronics-update
install_program "${time_src}" /usr/local/bin/hydrotronics-time

install_sudoers /etc/sudoers.d/hydrotronics-update \
  'samual ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-update'
install_sudoers /etc/sudoers.d/hydrotronics-time \
  'samual ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-time' \
  'hydro ALL=(root) NOPASSWD: /usr/local/bin/hydrotronics-time'

service_src="${script_dir}/hydrotronics-time-sync.service"
timer_src="${script_dir}/hydrotronics-time-sync.timer"
if [[ ! -f "${service_src}" || ! -f "${timer_src}" ]]; then
  download "${repo}/hydrotronics-time-sync.service"
  service_src="${FETCHED}"
  download "${repo}/hydrotronics-time-sync.timer"
  timer_src="${FETCHED}"
fi
install_unit "${service_src}"
install_unit "${timer_src}"

if command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
  if systemctl is-enabled chrony.service >/dev/null 2>&1 || systemctl is-enabled chronyd.service >/dev/null 2>&1; then
    echo "chrony is enabled; leaving systemd-timesyncd alone"
  elif systemctl cat systemd-timesyncd.service >/dev/null 2>&1; then
    systemctl enable systemd-timesyncd.service || echo "could not enable systemd-timesyncd" >&2
    systemctl start systemd-timesyncd.service || true
  fi
  systemctl daemon-reload
  systemctl enable --now hydrotronics-time-sync.timer
  echo "Enabled hydrotronics-time-sync.timer"
else
  echo "systemd is not running; installed the timer unit but did not start it"
fi
