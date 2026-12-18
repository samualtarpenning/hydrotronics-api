#!/usr/bin/env bash
# Root clock helper for Hydrotronics. Installed as /usr/local/bin/hydrotronics-time.
# The API reaches it only through passwordless sudo. A manual clock is never overwritten.
set -euo pipefail
export LC_ALL=C

utc_pattern='^[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}$'

die() {
  echo "hydrotronics-time: $*" >&2
  exit 2
}

yes_no() {
  local value="${1,,}"
  case "${value}" in
    yes|true|1) printf 'yes' ;;
    no|false|0) printf 'no' ;;
    *) printf '%s' "$1" ;;
  esac
}

usage() {
  cat <<'EOF'
Usage: hydrotronics-time status
       hydrotronics-time set-ntp on
       hydrotronics-time set-utc "YYYY-MM-DD HH:MM:SS"
       hydrotronics-time ensure-sync
EOF
}

chrony_in_use() {
  systemctl is-enabled chrony.service >/dev/null 2>&1 && return 0
  systemctl is-enabled chronyd.service >/dev/null 2>&1 && return 0
  return 1
}

# timedatectl prints "Mon 2026-06-15 18:00:00 UTC". GNU date ignores a weekday
# that disagrees with the calendar date. Ubuntu's uutils date moves the date
# onto that weekday, so "Fri 2026-06-15" becomes Friday 2026-06-19. Drop the
# weekday and let date convert the remaining stamp to UTC.
clock_stamp() {
  local raw="$1"
  if [[ "${raw}" =~ ^(Sunday|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sun|Mon|Tue|Wed|Thu|Fri|Sat),?[[:space:]]+(.*)$ ]]; then
    raw="${BASH_REMATCH[2]}"
  fi
  printf '%s' "${raw}"
}

# NTP left off means the operator chose a manual clock. Do not start a time daemon.
# NTP on but unsynced gets a nudge. Offline restarts must not fail the timer.
ensure_sync() {
  local ntp sync
  ntp="$(timedatectl show -p NTP --value 2>/dev/null | tr -d '[:space:]' || true)"
  sync="$(timedatectl show -p NTPSynchronized --value 2>/dev/null | tr -d '[:space:]' || true)"
  ntp="$(yes_no "${ntp}")"
  sync="$(yes_no "${sync}")"
  if [[ -z "${ntp}" ]]; then
    echo "hydrotronics-time: timedatectl did not report NTP; leaving the clock alone" >&2
    exit 0
  fi
  if [[ "${ntp}" == "no" ]]; then
    exit 0
  fi
  if [[ "${ntp}" != "yes" ]]; then
    echo "hydrotronics-time: unrecognized NTP state '${ntp}'; leaving the clock alone" >&2
    exit 0
  fi
  if [[ "${sync}" == "yes" ]]; then
    exit 0
  fi
  if chrony_in_use; then
    systemctl restart chrony.service >/dev/null 2>&1 || systemctl restart chronyd.service >/dev/null 2>&1 || true
  else
    systemctl enable systemd-timesyncd.service >/dev/null 2>&1 || true
    systemctl restart systemd-timesyncd.service >/dev/null 2>&1 || true
  fi
  exit 0
}

if [[ $# -lt 1 ]]; then
  usage >&2
  exit 2
fi

case "$1" in
  -h|--help)
    usage
    exit 0
    ;;
  status)
    [[ $# -eq 1 ]] || die "status takes no arguments"
    ntp="$(timedatectl show -p NTP --value | tr -d '[:space:]')"
    sync="$(timedatectl show -p NTPSynchronized --value | tr -d '[:space:]')"
    raw="$(timedatectl show -p TimeUSec --value)"
    stamp="$(clock_stamp "${raw}")"
    if ! utc="$(date -u -d "${stamp}" +%Y-%m-%d\ %H:%M:%S 2>/dev/null)"; then
      utc="$(date -u +%Y-%m-%d\ %H:%M:%S)"
    fi
    printf 'NTP=%s\n' "$(yes_no "${ntp}")"
    printf 'NTPSynchronized=%s\n' "$(yes_no "${sync}")"
    printf 'UTC=%s\n' "${utc}"
    ;;
  set-ntp)
    [[ $# -eq 2 && "$2" == "on" ]] || die "set-ntp only accepts on"
    timedatectl set-ntp true
    ;;
  set-utc)
    [[ $# -eq 2 ]] || die "set-utc requires one UTC timestamp"
    stamp="$2"
    [[ "${stamp}" =~ ${utc_pattern} ]] || die "UTC timestamp must be YYYY-MM-DD HH:MM:SS"
    timedatectl set-ntp false
    # A zone-less stamp is read in the process timezone. Pin UTC so the host zone cannot skew it.
    TZ=UTC timedatectl set-time "${stamp} UTC"
    ;;
  ensure-sync)
    [[ $# -eq 1 ]] || die "ensure-sync takes no arguments"
    ensure_sync
    ;;
  *)
    die "unknown command: $1"
    ;;
esac
