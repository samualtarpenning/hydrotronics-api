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

set +e
unprivileged="$(bash "${INSTALLER}" 2>&1)"
unprivileged_status=$?
set -e
if [[ "${unprivileged_status}" -eq 0 ]]; then
  fail "install-updater ran without root: ${unprivileged}"
fi
assert_contains "install-updater requires root" "Run this script as root" "${unprivileged}"

echo "hydrotronics-update tests passed"
