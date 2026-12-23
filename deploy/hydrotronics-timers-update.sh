#!/usr/bin/env bash
# Updater for the standalone Hydrotronics timers service.
# Installed at /usr/local/bin/hydrotronics-timers-update.
# Preserves appsettings*.json. Does not touch the API tree, tools/, or the API database.
set -euo pipefail

if [[ "${HYDROTRONICS_TIMERS_UPDATE_SKIP_ROOT_CHECK:-}" != 1 && "${EUID}" -ne 0 ]]; then
  exec sudo /usr/local/bin/hydrotronics-timers-update "$@"
fi

usage() {
  cat <<'EOF'
Usage: hydrotronics-timers-update [--tag <tag>] [--check] [--force]
EOF
}

TAG=""
CHECK=0
FORCE=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --tag)
      [[ $# -ge 2 && -n "${2}" && "${2}" != --* ]] || { echo "missing value for --tag" >&2; exit 2; }
      TAG="${2}"; shift 2 ;;
    --check) CHECK=1; shift ;;
    --force) FORCE=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "unknown argument: ${1}" >&2; usage >&2; exit 2 ;;
  esac
done

if [[ -n "${TAG}" && ! "${TAG}" =~ ^[A-Za-z0-9._+-]+$ ]]; then
  echo "invalid tag: ${TAG}" >&2
  exit 2
fi

APP_DIR="${HYDROTRONICS_TIMERS_APP_DIR:-/opt/hydrotronics-timers}"
DB_PATH="${HYDROTRONICS_TIMERS_DB_PATH:-/var/lib/hydrotronics/hydrotronics-timers.db}"
UNIT_PATH="${HYDROTRONICS_TIMERS_UNIT_PATH:-/etc/systemd/system/hydrotronics-timers.service}"
BACKUP_ROOT="${HYDROTRONICS_TIMERS_BACKUP_ROOT:-/home/samual/hydrotronics-timers-backups}"
HEALTH_URL="${HYDROTRONICS_TIMERS_HEALTH_URL:-http://127.0.0.1:8081/health}"
HEALTH_TIMEOUT_SECONDS="${HYDROTRONICS_TIMERS_HEALTH_TIMEOUT_SECONDS:-30}"
SERVICE_USER="${HYDROTRONICS_SERVICE_USER:-hydro}"
RELEASE_REPO="${HYDROTRONICS_RELEASE_REPO:-https://github.com/samualtarpenning/hydrotronics-api}"
TARBALL_NAME="hydrotronics-timers-linux-arm64.tar.gz"

if [[ -n "${TAG}" ]]; then
  RELEASE_BASE="${RELEASE_REPO}/releases/download/${TAG}"
else
  RELEASE_BASE="${RELEASE_REPO}/releases/latest/download"
fi

workdir="$(mktemp -d)"
staging=""
backup_dir=""
settings_hold=""
backup_complete=0
rollback_needed=0

cleanup() {
  local status=$?
  trap - EXIT
  if [[ "${rollback_needed}" -eq 1 ]]; then
    rollback || true
  fi
  if [[ "${backup_complete}" -eq 0 && -n "${backup_dir}" && -d "${backup_dir}" ]]; then
    rm -rf "${backup_dir}"
  fi
  [[ -n "${settings_hold}" && -d "${settings_hold}" ]] && rm -rf "${settings_hold}"
  [[ -n "${staging}" && -d "${staging}" ]] && rm -rf "${staging}"
  [[ -n "${workdir}" && -d "${workdir}" ]] && rm -rf "${workdir}"
  exit "${status}"
}
trap cleanup EXIT

require_cmd() { command -v "$1" >/dev/null 2>&1 || { echo "required command not found: ${1}" >&2; exit 1; }; }

copy_appsettings() {
  local source_dir="$1" dest_dir="$2" settings_file
  while IFS= read -r -d '' settings_file || [[ -n "${settings_file}" ]]; do
    cp -a "${settings_file}" "${dest_dir}/"
  done < <(find "${source_dir}" -maxdepth 1 -type f -name 'appsettings*.json' -print0)
}

rollback() {
  echo "Restoring timers backup ${backup_dir}" >&2
  systemctl stop hydrotronics-timers.service || true
  if [[ -n "${backup_dir}" && -d "${backup_dir}/opt-hydrotronics-timers" ]]; then
    mkdir -p "${APP_DIR}"
    find "${APP_DIR}" -mindepth 1 -maxdepth 1 -exec rm -rf {} + || true
    cp -a "${backup_dir}/opt-hydrotronics-timers/." "${APP_DIR}/" || true
    id -u "${SERVICE_USER}" >/dev/null 2>&1 && chown -R "${SERVICE_USER}:${SERVICE_USER}" "${APP_DIR}" || true
  fi
  if [[ -n "${backup_dir}" && -f "${backup_dir}/hydrotronics-timers.db" ]]; then
    mkdir -p "$(dirname "${DB_PATH}")"
    rm -f "${DB_PATH}-wal" "${DB_PATH}-shm" || true
    cp -a "${backup_dir}/hydrotronics-timers.db" "${DB_PATH}" || true
    [[ -f "${backup_dir}/hydrotronics-timers.db-wal" ]] && cp -a "${backup_dir}/hydrotronics-timers.db-wal" "${DB_PATH}-wal" || true
    [[ -f "${backup_dir}/hydrotronics-timers.db-shm" ]] && cp -a "${backup_dir}/hydrotronics-timers.db-shm" "${DB_PATH}-shm" || true
  fi
  if [[ -n "${backup_dir}" && -f "${backup_dir}/hydrotronics-timers.service" ]]; then
    cp -a "${backup_dir}/hydrotronics-timers.service" "${UNIT_PATH}" || true
    systemctl daemon-reload || true
  fi
  systemctl restart hydrotronics-timers.service || true
}

require_cmd curl
require_cmd sha256sum
curl -fsSL --retry 5 --retry-delay 2 --retry-connrefused -o "${workdir}/${TARBALL_NAME}" "${RELEASE_BASE}/${TARBALL_NAME}"
curl -fsSL --retry 5 --retry-delay 2 --retry-connrefused -o "${workdir}/${TARBALL_NAME}.sha256" "${RELEASE_BASE}/${TARBALL_NAME}.sha256"
curl -fsSL --retry 3 --retry-delay 2 --retry-connrefused -o "${workdir}/release-info.json" "${RELEASE_BASE}/release-info.json" || rm -f "${workdir}/release-info.json"

expected_hash="$(awk 'NR==1 { print $1; exit }' "${workdir}/${TARBALL_NAME}.sha256")"
actual_hash="$(sha256sum "${workdir}/${TARBALL_NAME}" | awk '{ print $1 }')"
if [[ "${expected_hash,,}" != "${actual_hash,,}" ]]; then
  echo "SHA-256 verification failed; not changing the installation." >&2
  exit 1
fi

installed_sha=""
[[ -f "${APP_DIR}/.release-sha256" ]] && installed_sha="$(tr -d '[:space:]' < "${APP_DIR}/.release-sha256")"
installed_version="none"
[[ -f "${APP_DIR}/.release-version" ]] && installed_version="$(tr -d '[:space:]' < "${APP_DIR}/.release-version")"
available_version="unknown"
if [[ -f "${workdir}/release-info.json" ]] && command -v python3 >/dev/null 2>&1; then
  available_version="$(python3 - "${workdir}/release-info.json" <<'PY'
import json,sys
print(json.load(open(sys.argv[1], encoding="utf-8")).get("version","").strip() or "unknown")
PY
)"
fi

if [[ "${CHECK}" -eq 1 ]]; then
  echo "installed-version: ${installed_version}"
  echo "available-version: ${available_version}"
  echo "available-sha256: ${actual_hash,,}"
  if [[ -n "${installed_sha}" && "${installed_sha,,}" == "${actual_hash,,}" ]]; then
    echo "Already up to date"
  else
    echo "Update available"
  fi
  exit 0
fi

if [[ -n "${installed_sha}" && "${installed_sha,,}" == "${actual_hash,,}" && "${FORCE}" -ne 1 ]]; then
  echo "Already up to date"
  exit 0
fi

require_cmd tar
require_cmd rsync
require_cmd systemctl
[[ -d "${APP_DIR}" ]] || { echo "${APP_DIR} does not exist." >&2; exit 1; }

staging="$(mktemp -d)"
tar -tzf "${workdir}/${TARBALL_NAME}" | grep -E -q '(^/|(^|/)\.\.(/|$))' && { echo "unsafe archive paths" >&2; exit 1; }
tar -xzf "${workdir}/${TARBALL_NAME}" -C "${staging}"
[[ -f "${staging}/Hydrotronics.TimersService" || -f "${staging}/Hydrotronics.TimersService.dll" ]] || { echo "archive missing Hydrotronics.TimersService" >&2; exit 1; }

stamp="$(date -u +%Y%m%dT%H%M%S%NZ)"
backup_dir="${BACKUP_ROOT}/before-update-${stamp}"
mkdir -p "${BACKUP_ROOT}" "${backup_dir}/opt-hydrotronics-timers"
chmod 0700 "${BACKUP_ROOT}" "${backup_dir}"
cp -a "${APP_DIR}/." "${backup_dir}/opt-hydrotronics-timers/"
[[ -f "${UNIT_PATH}" ]] && cp -a "${UNIT_PATH}" "${backup_dir}/hydrotronics-timers.service"
[[ -f "${DB_PATH}" ]] && cp -a "${DB_PATH}" "${backup_dir}/hydrotronics-timers.db"
backup_complete=1

systemctl stop hydrotronics-timers.service || true
rollback_needed=1
settings_hold="$(mktemp -d)"
copy_appsettings "${APP_DIR}" "${settings_hold}"
rsync -aI --delete \
  --exclude '/.release-sha256' --exclude '/.release-info.json' --exclude '/.release-version' \
  "${staging}/" "${APP_DIR}/"
copy_appsettings "${settings_hold}" "${APP_DIR}"
chown -R "${SERVICE_USER}:${SERVICE_USER}" "${APP_DIR}" || true
printf '%s\n' "${actual_hash,,}" > "${APP_DIR}/.release-sha256"
printf '%s\n' "${available_version}" > "${APP_DIR}/.release-version"
[[ -f "${workdir}/release-info.json" ]] && cp -a "${workdir}/release-info.json" "${APP_DIR}/.release-info.json"
systemctl start hydrotronics-timers.service

deadline=$((SECONDS + HEALTH_TIMEOUT_SECONDS))
healthy=0
while (( SECONDS < deadline )); do
  code="$(curl -s -o /dev/null -w '%{http_code}' --connect-timeout 2 --max-time 2 "${HEALTH_URL}" || true)"
  if [[ "${code}" == "200" ]]; then
    healthy=1
    break
  fi
  sleep 1
done
if [[ "${healthy}" -ne 1 ]]; then
  echo "${HEALTH_URL} did not return 200; rolling back." >&2
  rollback_needed=0
  rollback
  exit 1
fi

rollback_needed=0
echo "Updated ${APP_DIR} to ${available_version}"
exit 0
