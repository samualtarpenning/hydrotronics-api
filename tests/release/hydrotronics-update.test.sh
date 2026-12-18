#!/usr/bin/env bash
# Fixture tests for the Pi updater. Curl, systemctl, and the install paths are faked.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
UPDATER="${ROOT}/deploy/hydrotronics-update.sh"
INSTALLER="${ROOT}/deploy/install-updater.sh"
SERVICE_USER="$(id -un)"
SERVICE_GROUP="$(id -gn)"

if [[ "${SERVICE_USER}" != "${SERVICE_GROUP}" ]]; then
  echo "this fixture expects the primary group name to match the user (${SERVICE_USER} != ${SERVICE_GROUP})" >&2
  exit 1
fi

fail() {
  echo "FAIL: $*" >&2
  exit 1
}

ok() {
  echo "ok: $*"
}

assert_eq() {
  local name="$1" expected="$2" actual="$3"
  if [[ "${expected}" != "${actual}" ]]; then
    printf 'FAIL: %s\nexpected: [%s]\nactual:   [%s]\n' "${name}" "${expected}" "${actual}" >&2
    exit 1
  fi
  ok "${name}"
}

assert_contains() {
  local name="$1" needle="$2" haystack="$3"
  if [[ "${haystack}" != *"${needle}"* ]]; then
    printf 'FAIL: %s missing [%s]\n---\n%s\n' "${name}" "${needle}" "${haystack}" >&2
    exit 1
  fi
  ok "${name}"
}

# Unit dir must contain the two systemd names and nothing downloaded as tmp.*.
assert_named_units() {
  local label="$1"
  local unit_dir="$2"
  local service="${unit_dir}/hydrotronics-time-sync.service"
  local timer="${unit_dir}/hydrotronics-time-sync.timer"
  if [[ ! -f "${service}" || ! -f "${timer}" ]]; then
    printf 'FAIL: %s missing fixed unit names in %s\n' "${label}" "${unit_dir}" >&2
    find "${unit_dir}" -maxdepth 1 -printf '%f\n' >&2 || true
    exit 1
  fi
  local tmp_hit
  tmp_hit="$(find "${unit_dir}" -maxdepth 1 -type f -name 'tmp.*' -printf '%f\n')"
  if [[ -n "${tmp_hit}" ]]; then
    fail "${label} installed a temp unit filename: ${tmp_hit}"
  fi
  cmp -s "${ROOT}/deploy/hydrotronics-time-sync.service" "${service}" || fail "${label} service content mismatch"
  cmp -s "${ROOT}/deploy/hydrotronics-time-sync.timer" "${timer}" || fail "${label} timer content mismatch"
  local mode
  mode="$(stat -c '%a' "${service}")"
  assert_eq "${label} service mode" "644" "${mode}"
  mode="$(stat -c '%a' "${timer}")"
  assert_eq "${label} timer mode" "644" "${mode}"
  local names=()
  mapfile -t names < <(find "${unit_dir}" -maxdepth 1 -type f -printf '%f\n' | sort)
  assert_eq "${label} unit count" "2" "${#names[@]}"
  assert_eq "${label} service file" "hydrotronics-time-sync.service" "${names[0]}"
  assert_eq "${label} timer file" "hydrotronics-time-sync.timer" "${names[1]}"
}

FIXTURE=""
INSTALL_TMP=""
cleanup() {
  local status=$?
  if [[ -n "${FIXTURE}" && -d "${FIXTURE}" ]]; then
    rm -rf "${FIXTURE}"
  fi
  if [[ -n "${INSTALL_TMP}" && -d "${INSTALL_TMP}" ]]; then
    sudo rm -rf "${INSTALL_TMP}" || true
  fi
  exit "${status}"
}
trap cleanup EXIT

bash -n "${UPDATER}"
bash -n "${INSTALLER}"
ok "bash -n updater and installer"

new_fixture() {
  if [[ -n "${FIXTURE}" && -d "${FIXTURE}" ]]; then
    rm -rf "${FIXTURE}"
  fi
  FIXTURE="$(mktemp -d)"
  mkdir -p \
    "${FIXTURE}/bin" \
    "${FIXTURE}/opt/hydrotronics/tools/host-metrics" \
    "${FIXTURE}/var/lib/hydrotronics" \
    "${FIXTURE}/etc/systemd/system" \
    "${FIXTURE}/home/samual" \
    "${FIXTURE}/releases/github-latest" \
    "${FIXTURE}/releases/tags"
  printf '%s\n' 'LIVE' > "${FIXTURE}/opt/hydrotronics/appsettings.json"
  printf '%s\n' 'METRICS' > "${FIXTURE}/opt/hydrotronics/tools/host-metrics/app.py"
  printf '%s\n' 'OLD' > "${FIXTURE}/opt/hydrotronics/Hydrotronics.Api"
  printf '%s\n' '[Unit]' > "${FIXTURE}/etc/systemd/system/hydrotronics.service"
  python3 - "${FIXTURE}/var/lib/hydrotronics/hydrotronics.db" <<'PY'
import sqlite3, sys
connection = sqlite3.connect(sys.argv[1])
connection.execute("create table if not exists sample(id integer)")
connection.commit()
PY
  cat > "${FIXTURE}/bin/curl" <<EOF
#!/usr/bin/env bash
set -euo pipefail
fixture="${FIXTURE}"
log="\${HYDRO_FAKE_CURL_LOG:-${FIXTURE}/curl.log}"
out=""
url=""
write_format=""
args=("\$@")
i=0
while (( i < \${#args[@]} )); do
  arg="\${args[\$i]}"
  case "\${arg}" in
    -o)
      i=\$((i + 1))
      out="\${args[\$i]}"
      ;;
    -w)
      i=\$((i + 1))
      write_format="\${args[\$i]}"
      ;;
    http://*|https://*)
      url="\${arg}"
      ;;
  esac
  i=\$((i + 1))
done
if [[ -z "\${url}" ]]; then
  echo "curl fixture: no url" >&2
  exit 2
fi
printf '%s\n' "\${url}" >> "\${log}"
if [[ "\${url}" == "http://127.0.0.1:8080/health" ]]; then
  code="\${HYDRO_FAKE_HEALTH_CODE:-200}"
  if [[ -n "\${out}" && "\${out}" != "/dev/null" ]]; then
    printf '%s' "\${code}" > "\${out}"
  fi
  if [[ "\${write_format}" == *http_code* ]]; then
    printf '%s' "\${code}"
  fi
  exit 0
fi
rel=""
if [[ "\${url}" == *"/releases/latest/download/"* ]]; then
  rel="github-latest/\${url##*/releases/latest/download/}"
elif [[ "\${url}" == *"/releases/download/"* ]]; then
  rel="tags/\${url##*/releases/download/}"
else
  echo "curl fixture: unexpected url \${url}" >&2
  exit 6
fi
src="\${fixture}/releases/\${rel}"
if [[ ! -f "\${src}" ]]; then
  echo "curl fixture: missing \${src}" >&2
  exit 22
fi
if [[ -z "\${out}" ]]; then
  echo "curl fixture: download without -o" >&2
  exit 2
fi
cp -a "\${src}" "\${out}"
exit 0
EOF
  cat > "${FIXTURE}/bin/systemctl" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >> "${HYDRO_FAKE_SYSTEMCTL_LOG:?}"
exit 0
EOF
  chmod 0755 "${FIXTURE}/bin/curl" "${FIXTURE}/bin/systemctl"
  : > "${FIXTURE}/curl.log"
  : > "${FIXTURE}/systemctl.log"
}

publish_release() {
  local dest="$1" version="$2" commit="$3" marker="$4"
  local stage hash
  stage="$(mktemp -d)"
  printf '%s\n' "${marker}" > "${stage}/Hydrotronics.Api"
  printf '%s\n' "api-${marker}" > "${stage}/Hydrotronics.Api.dll"
  printf '%s\n' "application-${marker}" > "${stage}/Hydrotronics.Application.dll"
  printf '%s\n' "infrastructure-${marker}" > "${stage}/Hydrotronics.Infrastructure.dll"
  printf '%s\n' 'BUNDLE' > "${stage}/appsettings.json"
  mkdir -p "${stage}/tools/host-metrics"
  printf '%s\n' 'NEWMETRICS' > "${stage}/tools/host-metrics/app.py"
  printf '%s\n' 'SHOULD-NOT-COPY' > "${stage}/tools/host-metrics/new-marker"
  mkdir -p "${dest}"
  tar -czf "${dest}/hydrotronics-api-linux-arm64.tar.gz" -C "${stage}" .
  (
    cd "${dest}"
    sha256sum hydrotronics-api-linux-arm64.tar.gz > hydrotronics-api-linux-arm64.tar.gz.sha256
  )
  hash="$(awk 'NR==1 { print $1 }' "${dest}/hydrotronics-api-linux-arm64.tar.gz.sha256")"
  jq -n \
    --arg version "${version}" \
    --arg commit "${commit}" \
    --arg sha "${hash}" \
    '{
      version: $version,
      commit: $commit,
      ref: ("refs/tags/" + $version),
      builtAtUtc: "2026-12-18T00:00:00Z",
      tarballSha256: $sha,
      assemblies: {}
    }' > "${dest}/release-info.json"
  rm -rf "${stage}"
  printf '%s' "${hash}"
}

run_update() {
  env \
    HYDROTRONICS_UPDATE_SKIP_ROOT_CHECK=1 \
    HYDROTRONICS_APP_DIR="${FIXTURE}/opt/hydrotronics" \
    HYDROTRONICS_DB_PATH="${FIXTURE}/var/lib/hydrotronics/hydrotronics.db" \
    HYDROTRONICS_UNIT_PATH="${FIXTURE}/etc/systemd/system/hydrotronics.service" \
    HYDROTRONICS_BACKUP_ROOT="${FIXTURE}/home/samual/hydrotronics-backups" \
    HYDROTRONICS_BACKUP_HOME="${FIXTURE}/home/samual" \
    HYDROTRONICS_SERVICE_USER="${SERVICE_USER}" \
    HYDROTRONICS_HEALTH_TIMEOUT_SECONDS="${HYDRO_TIMEOUT:-5}" \
    HYDRO_FAKE_HEALTH_CODE="${HYDRO_FAKE_HEALTH_CODE:-200}" \
    HYDRO_FAKE_CURL_LOG="${FIXTURE}/curl.log" \
    HYDRO_FAKE_SYSTEMCTL_LOG="${FIXTURE}/systemctl.log" \
    PATH="${FIXTURE}/bin:${PATH}" \
    bash "${UPDATER}" "$@"
}

run_capture() {
  local expected_status="$1"
  shift
  local output status
  set +e
  output="$(run_update "$@" 2>"${FIXTURE}/err")"
  status=$?
  set -e
  if [[ "${status}" -ne "${expected_status}" ]]; then
    echo "stdout:" >&2
    printf '%s\n' "${output}" >&2
    echo "stderr:" >&2
    cat "${FIXTURE}/err" >&2
    echo "curl log:" >&2
    cat "${FIXTURE}/curl.log" >&2 || true
    fail "exit ${status}, expected ${expected_status} for: $*"
  fi
  printf '%s' "${output}"
}

# Reject a tag that could escape the download path, before any download.
set +e
bad_tag="$(env HYDROTRONICS_UPDATE_SKIP_ROOT_CHECK=1 bash "${UPDATER}" --tag '../evil' 2>&1)"
bad_status=$?
set -e
if [[ "${bad_status}" -ne 2 ]]; then
  fail "invalid tag exit ${bad_status}: ${bad_tag}"
fi
assert_contains "invalid tag message" "invalid tag" "${bad_tag}"

set +e
help_text="$(env HYDROTRONICS_UPDATE_SKIP_ROOT_CHECK=1 bash "${UPDATER}" --help 2>&1)"
help_status=$?
set -e
if [[ "${help_status}" -ne 0 ]]; then
  fail "--help exited ${help_status}"
fi
assert_contains "help mentions rollback tag" "v1.0.0" "${help_text}"

new_fixture
hash="$(publish_release "${FIXTURE}/releases/github-latest" "v1.1.0" "abc111" "NEW")"
printf '%s\n' 'v1.0.0' > "${FIXTURE}/opt/hydrotronics/.release-version"
printf '%s\n' 'oldsha' > "${FIXTURE}/opt/hydrotronics/.release-sha256"
jq -n '{version:"v1.0.0", commit:"oldcommit"}' > "${FIXTURE}/opt/hydrotronics/.release-info.json"
: > "${FIXTURE}/curl.log"
check="$(run_capture 0 --check)"
assert_contains "check tag" "tag: latest" "${check}"
assert_contains "check installed version" "installed-version: v1.0.0" "${check}"
assert_contains "check available version" "available-version: v1.1.0" "${check}"
assert_contains "check update available" "Update available" "${check}"
assert_contains "check installed commit" "installed-commit: oldcommit" "${check}"
assert_contains "check available commit" "available-commit: abc111" "${check}"
if grep -q '/releases/download/' "${FIXTURE}/curl.log"; then
  cat "${FIXTURE}/curl.log" >&2
  fail "default --check used a tag download URL"
fi
if ! grep -q '/releases/latest/download/hydrotronics-api-linux-arm64.tar.gz$' "${FIXTURE}/curl.log"; then
  cat "${FIXTURE}/curl.log" >&2
  fail "default --check did not use /releases/latest/download/"
fi
ok "default download URL is GitHub latest"

# Pin and the literal latest tag use /releases/download/<tag>/.
publish_release "${FIXTURE}/releases/tags/v1.0.0" "v1.0.0" "pincommit" "PIN" >/dev/null
: > "${FIXTURE}/curl.log"
pin="$(run_capture 0 --tag v1.0.0 --check)"
assert_contains "pin tag" "tag: v1.0.0" "${pin}"
assert_contains "pin available version" "available-version: v1.0.0" "${pin}"
if ! grep -q '/releases/download/v1.0.0/hydrotronics-api-linux-arm64.tar.gz$' "${FIXTURE}/curl.log"; then
  cat "${FIXTURE}/curl.log" >&2
  fail "--tag v1.0.0 did not use /releases/download/v1.0.0/"
fi
ok "pinned tag URL"

publish_release "${FIXTURE}/releases/tags/latest" "v9.9.9" "literal" "LITERAL" >/dev/null
: > "${FIXTURE}/curl.log"
literal="$(run_capture 0 --tag latest --check)"
assert_contains "literal tag label" "tag: latest" "${literal}"
assert_contains "literal tag version" "available-version: v9.9.9" "${literal}"
if grep -q '/releases/latest/download/' "${FIXTURE}/curl.log"; then
  cat "${FIXTURE}/curl.log" >&2
  fail "--tag latest used the GitHub latest endpoint"
fi
if ! grep -q '/releases/download/latest/hydrotronics-api-linux-arm64.tar.gz$' "${FIXTURE}/curl.log"; then
  cat "${FIXTURE}/curl.log" >&2
  fail "--tag latest did not use /releases/download/latest/"
fi
ok "literal latest tag URL"

# Bad checksum does not touch the installation.
new_fixture
publish_release "${FIXTURE}/releases/github-latest" "v1.1.0" "abc111" "NEW" >/dev/null
printf '%s  %s\n' '0000000000000000000000000000000000000000000000000000000000000000' \
  'hydrotronics-api-linux-arm64.tar.gz' \
  > "${FIXTURE}/releases/github-latest/hydrotronics-api-linux-arm64.tar.gz.sha256"
set +e
bad_sum="$(run_update 2>"${FIXTURE}/err")"
bad_sum_status=$?
set -e
if [[ "${bad_sum_status}" -eq 0 ]]; then
  fail "bad checksum was accepted"
fi
assert_contains "checksum error" "SHA-256 verification failed" "$(cat "${FIXTURE}/err")"
assert_eq "checksum leaves binary" "OLD" "$(cat "${FIXTURE}/opt/hydrotronics/Hydrotronics.Api")"
if [[ -d "${FIXTURE}/home/samual/hydrotronics-backups" ]]; then
  fail "checksum failure created a backup"
fi
ok "checksum rejection"

# Unsafe archive paths are rejected after the checksum matches.
new_fixture
python3 - "${FIXTURE}/releases/github-latest/hydrotronics-api-linux-arm64.tar.gz" <<'PY'
import io, tarfile, sys
path = sys.argv[1]
with tarfile.open(path, "w:gz") as archive:
    payload = b"nope\n"
    info = tarfile.TarInfo("../evil")
    info.size = len(payload)
    archive.addfile(info, io.BytesIO(payload))
PY
(
  cd "${FIXTURE}/releases/github-latest"
  sha256sum hydrotronics-api-linux-arm64.tar.gz > hydrotronics-api-linux-arm64.tar.gz.sha256
)
jq -n '{version:"v1.2.0", commit:"bad"}' > "${FIXTURE}/releases/github-latest/release-info.json"
set +e
unsafe_out="$(run_update 2>"${FIXTURE}/err")"
unsafe_status=$?
set -e
if [[ "${unsafe_status}" -eq 0 ]]; then
  fail "unsafe archive was accepted: ${unsafe_out}"
fi
assert_contains "unsafe archive error" "unsafe paths" "$(cat "${FIXTURE}/err")"
assert_eq "unsafe leaves binary" "OLD" "$(cat "${FIXTURE}/opt/hydrotronics/Hydrotronics.Api")"
ok "unsafe archive rejection"

# A release-info.json without version still checks out.
new_fixture
publish_release "${FIXTURE}/releases/github-latest" "v1.1.0" "abc111" "NEW" >/dev/null
rm -f "${FIXTURE}/releases/github-latest/release-info.json"
missing="$(run_capture 0 --check)"
assert_contains "missing release-info version" "available-version: unknown" "${missing}"
assert_contains "missing release-info commit" "available-commit: unknown" "${missing}"
ok "missing release-info"

# Successful update preserves settings and host-metrics, and records the version.
new_fixture
publish_release "${FIXTURE}/releases/github-latest" "v1.1.0" "abc111" "NEW" >/dev/null
printf '%s\n' 'v1.0.0' > "${FIXTURE}/opt/hydrotronics/.release-version"
printf '%s\n' 'oldsha' > "${FIXTURE}/opt/hydrotronics/.release-sha256"
: > "${FIXTURE}/systemctl.log"
installed="$(run_capture 0)"
assert_contains "install log installed version" "installed-version: v1.0.0" "${installed}"
assert_contains "install log available version" "available-version: v1.1.0" "${installed}"
assert_contains "install log tag" "tag: latest" "${installed}"
assert_contains "install log sha" "sha256: " "${installed}"
assert_eq "preserves appsettings" "LIVE" "$(tr -d '\n' < "${FIXTURE}/opt/hydrotronics/appsettings.json")"
assert_eq "preserves host-metrics" "METRICS" "$(tr -d '\n' < "${FIXTURE}/opt/hydrotronics/tools/host-metrics/app.py")"
if [[ -e "${FIXTURE}/opt/hydrotronics/tools/host-metrics/new-marker" ]]; then
  fail "rsync copied tools/host-metrics/new-marker"
fi
assert_eq "installs binary" "NEW" "$(tr -d '\n' < "${FIXTURE}/opt/hydrotronics/Hydrotronics.Api")"
assert_eq "records version" "v1.1.0" "$(tr -d '[:space:]' < "${FIXTURE}/opt/hydrotronics/.release-version")"
recorded_sha="$(tr -d '[:space:]' < "${FIXTURE}/opt/hydrotronics/.release-sha256")"
available_sha="$(awk 'NR==1 { print $1 }' "${FIXTURE}/releases/github-latest/hydrotronics-api-linux-arm64.tar.gz.sha256")"
assert_eq "records sha256" "${available_sha}" "${recorded_sha}"
assert_eq "records release-info version" "v1.1.0" "$(jq -r .version "${FIXTURE}/opt/hydrotronics/.release-info.json")"
if ! grep -q 'stop hydrotronics.service' "${FIXTURE}/systemctl.log"; then
  cat "${FIXTURE}/systemctl.log" >&2
  fail "update did not stop the service"
fi
if ! grep -q 'start hydrotronics.service' "${FIXTURE}/systemctl.log"; then
  fail "update did not start the service"
fi
backup_count="$(find "${FIXTURE}/home/samual/hydrotronics-backups" -mindepth 1 -maxdepth 1 -type d -name 'before-update-*' | wc -l | tr -d '[:space:]')"
assert_eq "first backup kept" "1" "${backup_count}"
if ! find "${FIXTURE}/home/samual/hydrotronics-backups" -name 'hydrotronics.db' | grep -q .; then
  fail "database was not backed up"
fi
ok "successful update"

# Same tarball is a no-op unless --force is set.
: > "${FIXTURE}/systemctl.log"
uptodate="$(run_capture 0)"
printf '%s\n' "${uptodate}" | grep -qx "Already up to date"
ok "exact Already up to date"
if [[ -s "${FIXTURE}/systemctl.log" ]]; then
  cat "${FIXTURE}/systemctl.log" >&2
  fail "up-to-date short-circuit stopped the service"
fi
ok "up-to-date does not stop the service"
assert_contains "up-to-date versions" "installed-version: v1.1.0" "${uptodate}"
assert_contains "up-to-date available" "available-version: v1.1.0" "${uptodate}"

: > "${FIXTURE}/systemctl.log"
forced="$(run_capture 0 --force)"
assert_contains "force available version" "available-version: v1.1.0" "${forced}"
if ! grep -q 'stop hydrotronics.service' "${FIXTURE}/systemctl.log"; then
  fail "--force did not reinstall"
fi
ok "--force reinstalls"

# Health failure rolls the app, version file, and database marker back.
new_fixture
publish_release "${FIXTURE}/releases/github-latest" "v1.2.0" "def222" "BROKEN" >/dev/null
printf '%s\n' 'KEEP' > "${FIXTURE}/opt/hydrotronics/keep-me"
printf '%s\n' 'v1.0.0' > "${FIXTURE}/opt/hydrotronics/.release-version"
printf '%s\n' 'oldsha' > "${FIXTURE}/opt/hydrotronics/.release-sha256"
HYDRO_FAKE_HEALTH_CODE=500
HYDRO_TIMEOUT=0
set +e
rollback_out="$(run_update 2>"${FIXTURE}/err")"
rollback_status=$?
set -e
HYDRO_FAKE_HEALTH_CODE=200
HYDRO_TIMEOUT=5
if [[ "${rollback_status}" -eq 0 ]]; then
  fail "unhealthy update succeeded: ${rollback_out}"
fi
assert_contains "health failure" "did not return 200" "$(cat "${FIXTURE}/err")"
assert_contains "rollback log" "Restoring backup" "$(cat "${FIXTURE}/err")"
assert_eq "rollback restores marker" "KEEP" "$(tr -d '\n' < "${FIXTURE}/opt/hydrotronics/keep-me")"
assert_eq "rollback restores version" "v1.0.0" "$(tr -d '[:space:]' < "${FIXTURE}/opt/hydrotronics/.release-version")"
assert_eq "rollback restores binary" "OLD" "$(tr -d '\n' < "${FIXTURE}/opt/hydrotronics/Hydrotronics.Api")"
ok "health failure rollback"

# Six distinct updates keep the five newest backups.
new_fixture
for n in 1 2 3 4 5 6; do
  publish_release "${FIXTURE}/releases/github-latest" "v1.0.${n}" "commit${n}" "BUILD${n}" >/dev/null
  run_capture 0 >/dev/null
done
prune_count="$(find "${FIXTURE}/home/samual/hydrotronics-backups" -mindepth 1 -maxdepth 1 -type d -name 'before-update-*' | wc -l | tr -d '[:space:]')"
assert_eq "backup prune keeps 5" "5" "${prune_count}"
assert_eq "last pruned install" "BUILD6" "$(tr -d '\n' < "${FIXTURE}/opt/hydrotronics/Hydrotronics.Api")"
assert_eq "last pruned version" "v1.0.6" "$(tr -d '[:space:]' < "${FIXTURE}/opt/hydrotronics/.release-version")"

# install-updater writes a root-owned script and a visudo-checked sudoers drop-in.
# Keep the time helper, its sudoers file, and the timer units out of /usr and /etc.
# The release job runs this script before dotnet test, and a real
# /usr/local/bin/hydrotronics-time would let the API tests drive the runner clock.
INSTALL_TMP="$(mktemp -d)"
sudo mkdir -p "${INSTALL_TMP}/sudoers" "${INSTALL_TMP}/bin" "${INSTALL_TMP}/systemd"
install_out="$(
  sudo -n \
    HYDROTRONICS_UPDATER_DEST="${INSTALL_TMP}/bin/hydrotronics-update" \
    HYDROTRONICS_SUDOERS_PATH="${INSTALL_TMP}/sudoers/hydrotronics-update" \
    HYDROTRONICS_TIME_DEST="${INSTALL_TMP}/bin/hydrotronics-time" \
    HYDROTRONICS_TIME_SUDOERS_PATH="${INSTALL_TMP}/sudoers/hydrotronics-time" \
    HYDROTRONICS_SYSTEMD_UNIT_DIR="${INSTALL_TMP}/systemd" \
    bash "${INSTALLER}" "${UPDATER}"
)"
assert_contains "time helper stays in the temp dir" "Installed ${INSTALL_TMP}/bin/hydrotronics-time" "${install_out}"
assert_contains "timer not started on the host" "did not start it" "${install_out}"
installed_mode="$(stat -c '%a' "${INSTALL_TMP}/bin/hydrotronics-update")"
assert_eq "updater mode" "755" "${installed_mode}"
bash -n "${INSTALL_TMP}/bin/hydrotronics-update"
cmp -s "${UPDATER}" "${INSTALL_TMP}/bin/hydrotronics-update"
ok "installed updater matches source"
sudoers_rule="$(sudo cat "${INSTALL_TMP}/sudoers/hydrotronics-update")"
assert_eq "sudoers rule" "samual ALL=(root) NOPASSWD: ${INSTALL_TMP}/bin/hydrotronics-update" "${sudoers_rule}"
sudoers_mode="$(sudo stat -c '%a' "${INSTALL_TMP}/sudoers/hydrotronics-update")"
assert_eq "sudoers mode" "440" "${sudoers_mode}"
ok "visudo accepted sudoers drop-in"
assert_contains "in-tree service unit" "Installed ${INSTALL_TMP}/systemd/hydrotronics-time-sync.service" "${install_out}"
assert_contains "in-tree timer unit" "Installed ${INSTALL_TMP}/systemd/hydrotronics-time-sync.timer" "${install_out}"
assert_named_units "in-tree installer" "${INSTALL_TMP}/systemd"

# Standalone execution has no sibling .service/.timer files. download() stores
# the units in mktemp paths (tmp.XXXXXXXXXX). install_unit must still write the
# systemd filenames, and a piped `curl | bash` must not trip `set -u`.
STANDALONE_DIR="${INSTALL_TMP}/standalone"
FAKE_BIN="${INSTALL_TMP}/fake-bin"
STANDALONE_UNITS="${INSTALL_TMP}/systemd-standalone"
PIPED_UNITS="${INSTALL_TMP}/systemd-piped"
mkdir -p "${STANDALONE_DIR}" "${FAKE_BIN}"
sudo mkdir -p "${STANDALONE_UNITS}" "${PIPED_UNITS}"
cp "${INSTALLER}" "${STANDALONE_DIR}/install-updater.sh"
if find "${STANDALONE_DIR}" -maxdepth 1 -type f \( -name '*.service' -o -name '*.timer' \) | grep -q .; then
  fail "standalone fixture includes sibling unit files"
fi
cat > "${FAKE_BIN}/curl" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
out=""
url=""
prev=""
for arg in "$@"; do
  if [[ "${prev}" == "-o" ]]; then
    out="${arg}"
  elif [[ "${arg}" == http://* || "${arg}" == https://* ]]; then
    url="${arg}"
  fi
  prev="${arg}"
done
if [[ -z "${out}" || -z "${url}" ]]; then
  echo "fake curl missing -o or url: $*" >&2
  exit 1
fi
if [[ -z "${HYDRO_FAKE_CURL_LOG:-}" ]]; then
  echo "HYDRO_FAKE_CURL_LOG is not set" >&2
  exit 1
fi
printf '%s\n' "${url}" >> "${HYDRO_FAKE_CURL_LOG}"
case "${url}" in
  */hydrotronics-time-sync.service)
    cp "${HYDRO_FAKE_SERVICE_FILE}" "${out}"
    ;;
  */hydrotronics-time-sync.timer)
    cp "${HYDRO_FAKE_TIMER_FILE}" "${out}"
    ;;
  *)
    echo "unexpected download: ${url}" >&2
    exit 1
    ;;
esac
EOF
chmod 755 "${FAKE_BIN}/curl"

run_installer_with_fake_curl() {
  local unit_dir="$1"
  local curl_log="$2"
  shift 2
  sudo -n env \
    PATH="${FAKE_BIN}:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin" \
    HYDRO_FAKE_CURL_LOG="${curl_log}" \
    HYDRO_FAKE_SERVICE_FILE="${ROOT}/deploy/hydrotronics-time-sync.service" \
    HYDRO_FAKE_TIMER_FILE="${ROOT}/deploy/hydrotronics-time-sync.timer" \
    HYDROTRONICS_UPDATER_DEST="${INSTALL_TMP}/bin/hydrotronics-update" \
    HYDROTRONICS_SUDOERS_PATH="${INSTALL_TMP}/sudoers/hydrotronics-update" \
    HYDROTRONICS_TIME_DEST="${INSTALL_TMP}/bin/hydrotronics-time" \
    HYDROTRONICS_TIME_SUDOERS_PATH="${INSTALL_TMP}/sudoers/hydrotronics-time" \
    HYDROTRONICS_SYSTEMD_UNIT_DIR="${unit_dir}" \
    "$@"
}

assert_unit_downloads() {
  local label="$1"
  local curl_log="$2"
  local out="$3"
  local unit_dir="$4"
  [[ -s "${curl_log}" ]] || fail "${label} did not download unit files"
  local count
  count="$(wc -l < "${curl_log}" | tr -d '[:space:]')"
  assert_eq "${label} download count" "2" "${count}"
  grep -q '/hydrotronics-time-sync.service$' "${curl_log}" || fail "${label} did not download the service unit"
  grep -q '/hydrotronics-time-sync.timer$' "${curl_log}" || fail "${label} did not download the timer unit"
  assert_contains "${label} service installed" "Installed ${unit_dir}/hydrotronics-time-sync.service" "${out}"
  assert_contains "${label} timer installed" "Installed ${unit_dir}/hydrotronics-time-sync.timer" "${out}"
  assert_named_units "${label}" "${unit_dir}"
}

standalone_err="${INSTALL_TMP}/standalone.err"
standalone_log="${INSTALL_TMP}/curl-standalone.log"
: > "${standalone_log}"
standalone_status=0
standalone_out="$(run_installer_with_fake_curl "${STANDALONE_UNITS}" "${standalone_log}" \
  bash "${STANDALONE_DIR}/install-updater.sh" "${UPDATER}" "${ROOT}/deploy/hydrotronics-time.sh" \
  2>"${standalone_err}")" || standalone_status=$?
if [[ "${standalone_status}" -ne 0 ]]; then
  printf 'FAIL: standalone install-updater exited %s\n%s\n%s\n' \
    "${standalone_status}" "${standalone_out}" "$(cat "${standalone_err}")" >&2
  exit 1
fi
assert_unit_downloads "standalone installer" "${standalone_log}" "${standalone_out}" "${STANDALONE_UNITS}"
ok "standalone installer keeps unit filenames"

piped_err="${INSTALL_TMP}/piped.err"
piped_log="${INSTALL_TMP}/curl-piped.log"
: > "${piped_log}"
piped_status=0
piped_out="$(
  cd "${STANDALONE_DIR}" &&
  run_installer_with_fake_curl "${PIPED_UNITS}" "${piped_log}" \
    bash -s -- "${UPDATER}" "${ROOT}/deploy/hydrotronics-time.sh" \
    < "${STANDALONE_DIR}/install-updater.sh" \
    2>"${piped_err}"
)" || piped_status=$?
if [[ "${piped_status}" -ne 0 ]]; then
  printf 'FAIL: piped install-updater exited %s\n%s\n%s\n' \
    "${piped_status}" "${piped_out}" "$(cat "${piped_err}")" >&2
  exit 1
fi
if grep -q 'unbound variable' "${piped_err}"; then
  fail "piped install-updater tripped set -u: $(cat "${piped_err}")"
fi
assert_unit_downloads "piped installer" "${piped_log}" "${piped_out}" "${PIPED_UNITS}"
ok "piped installer keeps unit filenames"

set +e
unprivileged="$(bash "${INSTALLER}" 2>&1)"
unprivileged_status=$?
set -e
if [[ "${unprivileged_status}" -eq 0 ]]; then
  fail "install-updater ran without root: ${unprivileged}"
fi
assert_contains "install-updater requires root" "Run this script as root" "${unprivileged}"

echo "hydrotronics-update tests passed"
