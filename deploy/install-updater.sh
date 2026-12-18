#!/usr/bin/env bash
# One-time installer for /usr/local/bin/hydrotronics-update.
# Usage:
#   sudo bash deploy/install-updater.sh
#   sudo bash deploy/install-updater.sh deploy/hydrotronics-update.sh
set -euo pipefail

usage() {
  cat <<'EOF'
Usage: sudo bash deploy/install-updater.sh [path-to-hydrotronics-update.sh]

With no path, downloads deploy/hydrotronics-update.sh from the master branch.
Installs it at /usr/local/bin/hydrotronics-update and allows samual to run it
with sudo without a password.
EOF
}

if [[ "${EUID}" -ne 0 ]]; then
  echo "Run this script as root: sudo bash deploy/install-updater.sh" >&2
  exit 1
fi

if [[ $# -gt 1 ]]; then
  echo "too many arguments" >&2
  usage >&2
  exit 2
fi

if [[ $# -eq 1 && ( "${1}" == "-h" || "${1}" == "--help" ) ]]; then
  usage
  exit 0
fi

dest="${HYDROTRONICS_UPDATER_DEST:-/usr/local/bin/hydrotronics-update}"
sudoers_path="${HYDROTRONICS_SUDOERS_PATH:-/etc/sudoers.d/hydrotronics-update}"
tmp=""
sudoers_tmp=""

cleanup() {
  local status=$?
  trap - EXIT
  if [[ -n "${tmp}" ]]; then
    rm -f "${tmp}"
  fi
  if [[ -n "${sudoers_tmp}" ]]; then
    rm -f "${sudoers_tmp}"
  fi
  exit "${status}"
}
trap cleanup EXIT

install -d -o root -g root -m 0755 "$(dirname "${dest}")"

if [[ $# -eq 1 ]]; then
  if [[ ! -f "${1}" ]]; then
    echo "updater script not found: ${1}" >&2
    exit 1
  fi
  bash -n "${1}"
  install -o root -g root -m 0755 "${1}" "${dest}"
else
  tmp="$(mktemp)"
  curl -fsSL --retry 5 --retry-delay 2 --retry-connrefused \
    -o "${tmp}" \
    "https://raw.githubusercontent.com/samualtarpenning/hydrotronics-api/master/deploy/hydrotronics-update.sh"
  if [[ ! -s "${tmp}" ]]; then
    echo "downloaded updater script is empty" >&2
    exit 1
  fi
  bash -n "${tmp}"
  install -o root -g root -m 0755 "${tmp}" "${dest}"
fi

bash -n "${dest}"
chown root:root "${dest}"
chmod 0755 "${dest}"

sudoers_tmp="$(mktemp)"
printf '%s\n' "samual ALL=(root) NOPASSWD: ${dest}" > "${sudoers_tmp}"
visudo -cf "${sudoers_tmp}"
install -o root -g root -m 0440 "${sudoers_tmp}" "${sudoers_path}"
if ! visudo -cf "${sudoers_path}"; then
  rm -f "${sudoers_path}"
  echo "sudoers validation failed; removed ${sudoers_path}" >&2
  exit 1
fi

echo "Installed ${dest}"
echo "Installed ${sudoers_path}"
