#!/usr/bin/env bash
# One-command updater for the Hydrotronics API on the Raspberry Pi.
# Installed at /usr/local/bin/hydrotronics-update.
#
# Downloads a verified linux-arm64 release and rsyncs it into /opt/hydrotronics.
# Existing appsettings*.json files and /opt/hydrotronics/tools (including
# tools/host-metrics) are preserved. The systemd unit is left in place.
set -euo pipefail

# sudoers uses env_reset, so these overrides do not apply to the root re-exec
# on the Pi. Tests set HYDROTRONICS_UPDATE_SKIP_ROOT_CHECK=1 and the path
# variables below before invoking the script directly.
if [[ "${HYDROTRONICS_UPDATE_SKIP_ROOT_CHECK:-}" != 1 && "${EUID}" -ne 0 ]]; then
  exec sudo /usr/local/bin/hydrotronics-update "$@"
fi

usage() {
  cat <<'EOF'
Usage: hydrotronics-update [--tag <tag>] [--check] [--force]

  --tag <tag>   Install this GitHub release tag (for example v1.0.0).
                Omit to install GitHub's latest non-prerelease release.
  --check       Print installed and available version, SHA-256, and commit, then exit
  --force       Reinstall even when that tarball SHA-256 is already installed
EOF
}

TAG=""
CHECK=0
FORCE=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --tag)
      if [[ $# -lt 2 || -z "${2}" || "${2}" == --* ]]; then
        echo "missing value for --tag" >&2
        exit 2
      fi
      TAG="${2}"
      shift 2
      ;;
    --check)
      CHECK=1
      shift
      ;;
    --force)
      FORCE=1
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "unknown argument: ${1}" >&2
      usage >&2
      exit 2
      ;;
  esac
done

if [[ -n "${TAG}" && ! "${TAG}" =~ ^[A-Za-z0-9._+-]+$ ]]; then
  echo "invalid tag: ${TAG}" >&2
  exit 2
fi

APP_DIR="${HYDROTRONICS_APP_DIR:-/opt/hydrotronics}"
DB_PATH="${HYDROTRONICS_DB_PATH:-/var/lib/hydrotronics/hydrotronics.db}"
UNIT_PATH="${HYDROTRONICS_UNIT_PATH:-/etc/systemd/system/hydrotronics.service}"
BACKUP_ROOT="${HYDROTRONICS_BACKUP_ROOT:-/home/samual/hydrotronics-backups}"
BACKUP_HOME="${HYDROTRONICS_BACKUP_HOME:-/home/samual}"
HEALTH_URL="${HYDROTRONICS_HEALTH_URL:-http://127.0.0.1:8080/health}"
HEALTH_TIMEOUT_SECONDS="${HYDROTRONICS_HEALTH_TIMEOUT_SECONDS:-30}"
SERVICE_USER="${HYDROTRONICS_SERVICE_USER:-hydro}"
RELEASE_REPO="${HYDROTRONICS_RELEASE_REPO:-https://github.com/samualtarpenning/hydrotronics-api}"
TARBALL_NAME="hydrotronics-api-linux-arm64.tar.gz"
if [[ ! "${HEALTH_TIMEOUT_SECONDS}" =~ ^[0-9]+$ ]]; then
  echo "invalid health timeout: ${HEALTH_TIMEOUT_SECONDS}" >&2
  exit 2
fi
if [[ -n "${TAG}" ]]; then
  # Explicit tag, including the literal "latest" tag used by older updaters.
  RELEASE_BASE="${RELEASE_REPO}/releases/download/${TAG}"
  DISPLAY_TAG="${TAG}"
else
  # GitHub's latest non-prerelease release (the vX.Y.Z release marked latest).
  RELEASE_BASE="${RELEASE_REPO}/releases/latest/download"
  DISPLAY_TAG="latest"
fi

workdir="$(mktemp -d)"
staging=""
backup_dir=""
settings_hold=""
listing=""
backup_complete=0
rollback_needed=0
available_sha=""

require_cmd() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "required command not found: ${1}" >&2
    exit 1
  fi
}

read_json_string() {
  local file="$1"
  local field="$2"
  if [[ ! -f "${file}" ]] || ! command -v python3 >/dev/null 2>&1; then
    return 0
  fi
  python3 - "${file}" "${field}" <<'PY'
import json, sys
path, field = sys.argv[1], sys.argv[2]
try:
    with open(path, encoding="utf-8") as handle:
        document = json.load(handle)
except (OSError, json.JSONDecodeError):
    raise SystemExit(0)
value = document.get(field, "")
if not isinstance(value, str):
    value = ""
sys.stdout.write(value.strip())
PY
}

read_commit() {
  local value
  value="$(read_json_string "$1" commit)"
  if [[ -z "${value}" ]]; then
    value="unknown"
  fi
  printf '%s' "${value}"
}

read_installed_version() {
  local value=""
  if [[ -f "${APP_DIR}/.release-version" ]]; then
    value="$(tr -d '[:space:]' < "${APP_DIR}/.release-version")"
  fi
  if [[ -z "${value}" ]]; then
    value="$(read_json_string "${APP_DIR}/.release-info.json" version)"
  fi
  if [[ -z "${value}" ]]; then
    value="none"
  fi
  printf '%s' "${value}"
}

copy_appsettings() {
  local source_dir="$1"
  local dest_dir="$2"
  local settings_file
  while IFS= read -r -d '' settings_file || [[ -n "${settings_file}" ]]; do
    cp -a "${settings_file}" "${dest_dir}/"
  done < <(find "${source_dir}" -maxdepth 1 -type f -name 'appsettings*.json' -print0)
}

backup_database() {
  if [[ ! -f "${DB_PATH}" ]]; then
    echo "No database at ${DB_PATH}; skipping database backup."
    return 0
  fi
  if python3 - "${backup_dir}/hydrotronics.db" "${DB_PATH}" <<'PY'
import sqlite3, sys
dest_path, src_path = sys.argv[1], sys.argv[2]
source = sqlite3.connect(f"file:{src_path}?mode=ro", uri=True, timeout=30)
try:
    dest = sqlite3.connect(dest_path)
    try:
        source.backup(dest)
    finally:
        dest.close()
finally:
    source.close()
PY
  then
    echo "Backed up ${DB_PATH}"
    return 0
  fi
  echo "sqlite backup API failed; copying database files." >&2
  cp -a "${DB_PATH}" "${backup_dir}/hydrotronics.db"
  if [[ -f "${DB_PATH}-wal" ]]; then
    cp -a "${DB_PATH}-wal" "${backup_dir}/hydrotronics.db-wal"
  fi
  if [[ -f "${DB_PATH}-shm" ]]; then
    cp -a "${DB_PATH}-shm" "${backup_dir}/hydrotronics.db-shm"
  fi
}

prune_backups() {
  local -a dirs=()
  local dir
  local index
  while IFS= read -r dir; do
    [[ -n "${dir}" ]] || continue
    dirs+=("${dir}")
  done < <(find "${BACKUP_ROOT}" -mindepth 1 -maxdepth 1 -type d -name 'before-update-*' | sort -r)
  for ((index = 5; index < ${#dirs[@]}; index++)); do
    rm -rf "${dirs[$index]}"
  done
}

rollback() {
  echo "Restoring backup ${backup_dir}" >&2
  systemctl stop hydrotronics.service || true
  if [[ -n "${backup_dir}" && -d "${backup_dir}/opt-hydrotronics" ]]; then
    mkdir -p "${APP_DIR}"
    find "${APP_DIR}" -mindepth 1 -maxdepth 1 -exec rm -rf {} + || true
    cp -a "${backup_dir}/opt-hydrotronics/." "${APP_DIR}/" || true
    if id -u "${SERVICE_USER}" >/dev/null 2>&1; then
      chown -R "${SERVICE_USER}:${SERVICE_USER}" "${APP_DIR}" || true
    fi
  fi
  if [[ -n "${backup_dir}" && -f "${backup_dir}/hydrotronics.db" ]]; then
    mkdir -p "$(dirname "${DB_PATH}")"
    rm -f "${DB_PATH}-wal" "${DB_PATH}-shm" || true
    cp -a "${backup_dir}/hydrotronics.db" "${DB_PATH}" || true
    if [[ -f "${backup_dir}/hydrotronics.db-wal" ]]; then
      cp -a "${backup_dir}/hydrotronics.db-wal" "${DB_PATH}-wal" || true
    fi
    if [[ -f "${backup_dir}/hydrotronics.db-shm" ]]; then
      cp -a "${backup_dir}/hydrotronics.db-shm" "${DB_PATH}-shm" || true
    fi
    if id -u "${SERVICE_USER}" >/dev/null 2>&1; then
      chown "${SERVICE_USER}:${SERVICE_USER}" "${DB_PATH}" || true
      if [[ -f "${DB_PATH}-wal" ]]; then
        chown "${SERVICE_USER}:${SERVICE_USER}" "${DB_PATH}-wal" || true
      fi
      if [[ -f "${DB_PATH}-shm" ]]; then
        chown "${SERVICE_USER}:${SERVICE_USER}" "${DB_PATH}-shm" || true
      fi
    fi
  fi
  if [[ -n "${backup_dir}" && -f "${backup_dir}/hydrotronics.service" ]]; then
    cp -a "${backup_dir}/hydrotronics.service" "${UNIT_PATH}" || true
    systemctl daemon-reload || true
  fi
  systemctl restart hydrotronics.service || true
}

fail_and_restore() {
  echo "Update failed; restoring the previous installation." >&2
  rollback_needed=0
  rollback
  exit 1
}

cleanup() {
  local status=$?
  trap - EXIT
  if [[ "${rollback_needed}" -eq 1 ]]; then
    rollback_needed=0
    rollback || true
  fi
  if [[ "${backup_complete}" -eq 0 && -n "${backup_dir}" && -d "${backup_dir}" ]]; then
    rm -rf "${backup_dir}"
  fi
  if [[ -n "${settings_hold}" && -d "${settings_hold}" ]]; then
    rm -rf "${settings_hold}"
  fi
  if [[ -n "${staging}" && -d "${staging}" ]]; then
    rm -rf "${staging}"
  fi
  if [[ -n "${workdir}" && -d "${workdir}" ]]; then
    rm -rf "${workdir}"
  fi
  if [[ -n "${listing}" ]]; then
    rm -f "${listing}"
  fi
  exit "${status}"
}
trap cleanup EXIT

require_cmd curl
require_cmd sha256sum

curl -fsSL --retry 5 --retry-delay 2 --retry-connrefused \
  -o "${workdir}/${TARBALL_NAME}" \
  "${RELEASE_BASE}/${TARBALL_NAME}"
curl -fsSL --retry 5 --retry-delay 2 --retry-connrefused \
  -o "${workdir}/${TARBALL_NAME}.sha256" \
  "${RELEASE_BASE}/${TARBALL_NAME}.sha256"
if ! curl -fsSL --retry 3 --retry-delay 2 --retry-connrefused \
  -o "${workdir}/release-info.json" \
  "${RELEASE_BASE}/release-info.json"; then
  rm -f "${workdir}/release-info.json"
fi

expected_hash="$(awk 'NR==1 { print $1; exit }' "${workdir}/${TARBALL_NAME}.sha256")"
expected_name="$(awk 'NR==1 { print $2; exit }' "${workdir}/${TARBALL_NAME}.sha256")"
expected_hash="${expected_hash//$'\r'/}"
expected_name="${expected_name//$'\r'/}"
actual_hash="$(sha256sum "${workdir}/${TARBALL_NAME}" | awk '{ print $1 }')"
if [[ "${expected_name}" != "${TARBALL_NAME}" && "${expected_name}" != "*${TARBALL_NAME}" ]]; then
  echo "checksum file does not name ${TARBALL_NAME}" >&2
  exit 1
fi
if [[ ! "${actual_hash}" =~ ^[0-9a-fA-F]{64}$ || "${expected_hash,,}" != "${actual_hash,,}" ]]; then
  echo "SHA-256 verification failed; not changing the installation." >&2
  exit 1
fi
if ! (cd "${workdir}" && sha256sum -c --status "${TARBALL_NAME}.sha256"); then
  echo "SHA-256 verification failed; not changing the installation." >&2
  exit 1
fi
available_sha="${actual_hash,,}"

installed_sha=""
if [[ -f "${APP_DIR}/.release-sha256" ]]; then
  installed_sha="$(tr -d '[:space:]' < "${APP_DIR}/.release-sha256")"
  installed_sha="${installed_sha,,}"
fi
installed_commit="$(read_commit "${APP_DIR}/.release-info.json")"
available_commit="$(read_commit "${workdir}/release-info.json")"
installed_version="$(read_installed_version)"
available_version="$(read_json_string "${workdir}/release-info.json" version)"
if [[ -z "${available_version}" ]]; then
  available_version="unknown"
fi

if [[ "${CHECK}" -eq 1 ]]; then
  echo "tag: ${DISPLAY_TAG}"
  echo "installed-version: ${installed_version}"
  echo "available-version: ${available_version}"
  if [[ -n "${installed_sha}" ]]; then
    echo "installed-sha256: ${installed_sha}"
  else
    echo "installed-sha256: none"
  fi
  echo "available-sha256: ${available_sha}"
  echo "installed-commit: ${installed_commit}"
  echo "available-commit: ${available_commit}"
  if [[ -n "${installed_sha}" && "${installed_sha}" == "${available_sha}" ]]; then
    echo "Already up to date"
  else
    echo "Update available"
  fi
  exit 0
fi

if [[ -n "${installed_sha}" && "${installed_sha}" == "${available_sha}" && "${FORCE}" -ne 1 ]]; then
  echo "installed-version: ${installed_version}"
  echo "available-version: ${available_version}"
  echo "Already up to date"
  exit 0
fi

require_cmd tar
require_cmd rsync
require_cmd systemctl
require_cmd python3
if ! id -u "${SERVICE_USER}" >/dev/null 2>&1; then
  echo "system user ${SERVICE_USER} does not exist" >&2
  exit 1
fi
if [[ ! -d "${BACKUP_HOME}" ]]; then
  echo "${BACKUP_HOME} does not exist; cannot store backups." >&2
  exit 1
fi
if [[ ! -d "${APP_DIR}" ]]; then
  echo "${APP_DIR} does not exist. Install Hydrotronics before updating it." >&2
  exit 1
fi
if [[ ! -f "${UNIT_PATH}" ]]; then
  echo "${UNIT_PATH} does not exist. Install the systemd unit before updating." >&2
  exit 1
fi

staging="$(mktemp -d)"
listing="$(mktemp)"
tar -tzf "${workdir}/${TARBALL_NAME}" > "${listing}"
if grep -E -q '(^/|(^|/)\.\.(/|$))' "${listing}"; then
  echo "release archive contains unsafe paths; not changing the installation." >&2
  exit 1
fi
rm -f "${listing}"
listing=""
tar -xzf "${workdir}/${TARBALL_NAME}" -C "${staging}"
if [[ ! -f "${staging}/Hydrotronics.Api" || ! -f "${staging}/Hydrotronics.Api.dll" ]]; then
  echo "release archive is missing Hydrotronics.Api; not changing the installation." >&2
  exit 1
fi
if [[ ! -f "${staging}/Hydrotronics.Application.dll" || ! -f "${staging}/Hydrotronics.Infrastructure.dll" ]]; then
  echo "release archive is missing Hydrotronics assemblies; not changing the installation." >&2
  exit 1
fi

stamp="$(date -u +%Y%m%dT%H%M%S%NZ)"
backup_dir="${BACKUP_ROOT}/before-update-${stamp}"
mkdir -p "${BACKUP_ROOT}"
chmod 0700 "${BACKUP_ROOT}"
mkdir -p "${backup_dir}"
chmod 0700 "${backup_dir}"
mkdir -p "${backup_dir}/opt-hydrotronics"
cp -a "${APP_DIR}/." "${backup_dir}/opt-hydrotronics/"
cp -a "${UNIT_PATH}" "${backup_dir}/hydrotronics.service"
backup_database
backup_complete=1
prune_backups

echo "installed-version: ${installed_version}"
echo "available-version: ${available_version}"
echo "Installing ${DISPLAY_TAG} (${available_version}, ${available_sha})"
systemctl stop hydrotronics.service
rollback_needed=1

settings_hold="$(mktemp -d)"
copy_appsettings "${APP_DIR}" "${settings_hold}"
rsync -aI --delete \
  --exclude '/tools/***' \
  --filter 'protect /tools/***' \
  --exclude '/.release-sha256' \
  --exclude '/.release-info.json' \
  --exclude '/.release-version' \
  "${staging}/" "${APP_DIR}/"
copy_appsettings "${settings_hold}" "${APP_DIR}"
rm -rf "${settings_hold}"
settings_hold=""

chown -R "${SERVICE_USER}:${SERVICE_USER}" "${APP_DIR}"
chmod 0755 "${APP_DIR}" "${APP_DIR}/Hydrotronics.Api"
printf '%s\n' "${available_sha}" > "${APP_DIR}/.release-sha256"
chown "${SERVICE_USER}:${SERVICE_USER}" "${APP_DIR}/.release-sha256"
chmod 0644 "${APP_DIR}/.release-sha256"
if [[ -f "${workdir}/release-info.json" ]]; then
  cp -a "${workdir}/release-info.json" "${APP_DIR}/.release-info.json"
  chown "${SERVICE_USER}:${SERVICE_USER}" "${APP_DIR}/.release-info.json"
  chmod 0644 "${APP_DIR}/.release-info.json"
fi
printf '%s\n' "${available_version}" > "${APP_DIR}/.release-version"
chown "${SERVICE_USER}:${SERVICE_USER}" "${APP_DIR}/.release-version"
chmod 0644 "${APP_DIR}/.release-version"
sync

systemctl start hydrotronics.service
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
  echo "${HEALTH_URL} did not return 200 within ${HEALTH_TIMEOUT_SECONDS} seconds." >&2
  systemctl --no-pager --full status hydrotronics.service >&2 || true
  journalctl -u hydrotronics.service -n 80 --no-pager >&2 || true
  fail_and_restore
fi

rollback_needed=0
echo "Updated ${APP_DIR}"
echo "tag: ${DISPLAY_TAG}"
echo "installed-version: ${available_version}"
echo "available-version: ${available_version}"
echo "sha256: ${available_sha}"
if [[ "${available_commit}" != "unknown" ]]; then
  echo "commit: ${available_commit}"
fi
exit 0
