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

Overrides for tests:
  HYDROTRONICS_UPDATER_DEST, HYDROTRONICS_SUDOERS_PATH
  HYDROTRONICS_TIME_DEST, HYDROTRONICS_TIME_SUDOERS_PATH
  HYDROTRONICS_SYSTEMD_UNIT_DIR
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

dest="${HYDROTRONICS_UPDATER_DEST:-/usr/local/bin/hydrotronics-update}"
sudoers_path="${HYDROTRONICS_SUDOERS_PATH:-/etc/sudoers.d/hydrotronics-update}"
time_dest="${HYDROTRONICS_TIME_DEST:-/usr/local/bin/hydrotronics-time}"
time_sudoers_path="${HYDROTRONICS_TIME_SUDOERS_PATH:-/etc/sudoers.d/hydrotronics-time}"
unit_dir="${HYDROTRONICS_SYSTEMD_UNIT_DIR:-/etc/systemd/system}"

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

# ${BASH_SOURCE[0]:-} is empty when the script is piped (`curl | bash`). dirname of
# an empty path is ".", so script_dir becomes the working directory instead of
# aborting under `set -u`.
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]:-}")" && pwd)"

FETCHED=""
download() {
  local url="$1"
  local dest_file
  dest_file="$(mktemp)"
  downloads+=("${dest_file}")
  curl -fsSL --retry 5 --retry-delay 2 --retry-connrefused -o "${dest_file}" "${url}"
  if [[ ! -s "${dest_file}" ]]; then
    echo "downloaded file is empty: ${url}" >&2
    exit 1
  fi
  FETCHED="${dest_file}"
}

install_program() {
  local src="$1"
  local target="$2"
  if [[ ! -f "${src}" ]]; then
    echo "script not found: ${src}" >&2
    exit 1
  fi
  bash -n "${src}"
  install -d -o root -g root -m 0755 "$(dirname "${target}")"
  install -o root -g root -m 0755 "${src}" "${target}"
  bash -n "${target}"
  chown root:root "${target}"
  chmod 0755 "${target}"
  echo "Installed ${target}"
}

# Ubuntu keeps visudo at /usr/sbin/visudo. A non-login PATH can omit /usr/sbin.
ensure_visudo() {
  if [[ -x /usr/sbin/visudo ]]; then
    PATH="/usr/sbin:${PATH}"
  fi
  if ! command -v visudo >/dev/null 2>&1; then
    echo "visudo not found (looked for /usr/sbin/visudo)" >&2
    exit 1
  fi
}

install_sudoers() {
  local path="$1"
  shift
  local tmp
  tmp="$(mktemp)"
  downloads+=("${tmp}")
  ensure_visudo
  install -d -o root -g root -m 0755 "$(dirname "${path}")"
  # '%s\n' terminates every rule, including the last. sudo-rs visudo rejects a file with no final newline.
  printf '%s\n' "$@" > "${tmp}"
  # A sudoers drop-in is root:root mode 0440. mktemp is 0600, and a
  # user-owned 0644 candidate makes Ubuntu 26.04's visudo exit 1.
  chown root:root "${tmp}"
  chmod 0440 "${tmp}"
  if ! visudo -cf "${tmp}"; then
    echo "sudoers validation failed for ${path}" >&2
    exit 1
  fi
  install -o root -g root -m 0440 "${tmp}" "${path}"
  if ! visudo -cf "${path}"; then
    rm -f "${path}"
    echo "sudoers validation failed; removed ${path}" >&2
    exit 1
  fi
  echo "Installed ${path}"
}

# Destination name is explicit. A standalone run (or `curl | bash`) downloads the
# units through mktemp, so basename(src) is tmp.XXXXXXXXXX. systemctl then fails
# with "Unit hydrotronics-time-sync.timer does not exist".
install_unit() {
  local src="$1"
  local name="$2"
  if [[ ! -f "${src}" ]]; then
    echo "unit not found: ${src}" >&2
    exit 1
  fi
  if [[ -z "${name}" || "${name}" == */* || "${name}" == "." || "${name}" == ".." ]]; then
    echo "refusing unit destination name: ${name:-<empty>}" >&2
    exit 1
  fi
  install -d -o root -g root -m 0755 "${unit_dir}"
  install -o root -g root -m 0644 "${src}" "${unit_dir}/${name}"
  echo "Installed ${unit_dir}/${name}"
}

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

install_program "${updater_src}" "${dest}"
install_program "${time_src}" "${time_dest}"

install_sudoers "${sudoers_path}" "samual ALL=(root) NOPASSWD: ${dest}"
install_sudoers "${time_sudoers_path}" \
  "samual ALL=(root) NOPASSWD: ${time_dest}" \
  "hydro ALL=(root) NOPASSWD: ${time_dest}"

service_src="${script_dir}/hydrotronics-time-sync.service"
timer_src="${script_dir}/hydrotronics-time-sync.timer"
if [[ ! -f "${service_src}" || ! -f "${timer_src}" ]]; then
  download "${repo}/hydrotronics-time-sync.service"
  service_src="${FETCHED}"
  download "${repo}/hydrotronics-time-sync.timer"
  timer_src="${FETCHED}"
fi
install_unit "${service_src}" "hydrotronics-time-sync.service"
install_unit "${timer_src}" "hydrotronics-time-sync.timer"

if [[ "${unit_dir}" != "/etc/systemd/system" ]]; then
  echo "systemd unit directory is overridden; installed the timer unit but did not start it"
elif command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
  systemd_state="$(systemctl is-system-running 2>/dev/null || true)"
  if [[ -z "${systemd_state}" || "${systemd_state}" == "offline" ]]; then
    echo "systemd is not running; installed the timer unit but did not start it"
  else
    if systemctl is-enabled chrony.service >/dev/null 2>&1 || systemctl is-enabled chronyd.service >/dev/null 2>&1; then
      echo "chrony is enabled; leaving systemd-timesyncd alone"
    elif systemctl cat systemd-timesyncd.service >/dev/null 2>&1; then
      systemctl enable systemd-timesyncd.service || echo "could not enable systemd-timesyncd" >&2
      systemctl start systemd-timesyncd.service || true
    fi
    systemctl daemon-reload
    systemctl enable --now hydrotronics-time-sync.timer
    echo "Enabled hydrotronics-time-sync.timer"
  fi
else
  echo "systemd is not running; installed the timer unit but did not start it"
fi
