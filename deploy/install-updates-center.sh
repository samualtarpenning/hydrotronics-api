#!/usr/bin/env bash
# Installs the Updates center helper, polkit rule, timers updater, and job directories.
# Usage: sudo bash deploy/install-updates-center.sh
set -euo pipefail

if [[ "${EUID}" -ne 0 ]]; then
  echo "Run as root: sudo bash deploy/install-updates-center.sh" >&2
  exit 1
fi

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]:-}")" && pwd)"
unit_dir="${HYDROTRONICS_SYSTEMD_UNIT_DIR:-/etc/systemd/system}"
lib_dir="${HYDROTRONICS_UPDATER_LIB:-/usr/local/lib/hydrotronics}"
polkit_dir="${HYDROTRONICS_POLKIT_DIR:-/etc/polkit-1/rules.d}"
sudoers_path="${HYDROTRONICS_UPDATER_SUDOERS:-/etc/sudoers.d/hydrotronics-updater}"
timers_dest="${HYDROTRONICS_TIMERS_UPDATER_DEST:-/usr/local/bin/hydrotronics-timers-update}"
jobs_root="${HYDROTRONICS_UPDATES_ROOT:-/var/lib/hydrotronics/updates}"
ssh_dir="${HYDROTRONICS_SSH_DIR:-/var/lib/hydrotronics/.ssh}"

install -d -o root -g root -m 0755 "${lib_dir}"
install -o root -g root -m 0755 "${script_dir}/hydrotronics-updater-job" "${lib_dir}/hydrotronics-updater-job"
install -o root -g root -m 0755 "${script_dir}/hydrotronics-timers-update.sh" "${timers_dest}"
install -d -o root -g root -m 0755 "${unit_dir}"
install -o root -g root -m 0644 "${script_dir}/hydrotronics-updater@.service" "${unit_dir}/hydrotronics-updater@.service"
install -d -o root -g root -m 0755 "${polkit_dir}"
install -o root -g root -m 0644 "${script_dir}/49-hydrotronics-updater.rules" "${polkit_dir}/49-hydrotronics-updater.rules"

tmp="$(mktemp)"
printf '%s\n' "hydro ALL=(root) NOPASSWD: /usr/bin/systemctl start --no-block hydrotronics-updater@upd-*" > "${tmp}"
chmod 0440 "${tmp}"
if command -v visudo >/dev/null 2>&1 || [[ -x /usr/sbin/visudo ]]; then
  PATH="/usr/sbin:${PATH}"
  visudo -cf "${tmp}"
fi
install -o root -g root -m 0440 "${tmp}" "${sudoers_path}"
rm -f "${tmp}"

install -d -o hydro -g hydro -m 0750 "${jobs_root}" "${jobs_root}/jobs" "${jobs_root}/cache"
install -d -o hydro -g hydro -m 0700 "${ssh_dir}"

if [[ "${unit_dir}" == "/etc/systemd/system" ]] && command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
  systemctl daemon-reload
fi

echo "Installed Updates center helper files."
echo "Create the kiosk SSH key as hydro if it does not exist:"
echo "  sudo -u hydro ssh-keygen -t ed25519 -f ${ssh_dir}/kiosk_ed25519 -N '' -C hydro-kiosk"
echo "Then pin the kiosk host key in ${ssh_dir}/known_hosts and install deploy/kiosk-ssh-command.sh on 10.42.0.10."
