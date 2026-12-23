#!/usr/bin/env bash
# Restricted command= wrapper for the hydro kiosk key.
# Install on the kiosk as /usr/local/bin/hydrotronics-kiosk-ssh-command
# and point authorized_keys at it:
#   command="/usr/local/bin/hydrotronics-kiosk-ssh-command",no-port-forwarding,no-X11-forwarding,no-agent-forwarding,no-pty ssh-ed25519 AAAA... hydro-kiosk
set -euo pipefail

orig="${SSH_ORIGINAL_COMMAND:-}"
incoming="/home/samual/incoming"
sha_file="${HYDRO_KIOSK_SHA_FILE:-}"
version_file="${HYDRO_KIOSK_VERSION_FILE:-}"

reject() {
  echo "${1:-rejected command}" >&2
  exit 1
}

is_safe_incoming_path() {
  local path="$1"
  [[ -n "${path}" ]] || return 1
  [[ "${path}" != *$'\n'* && "${path}" != *$'\r'* ]] || return 1
  [[ "${path}" != *".."* ]] || return 1
  [[ "${path}" == "${incoming}" || "${path}" == "${incoming}/"* ]] || return 1
  return 0
}

strip_optional_quotes() {
  local value="$1"
  if [[ "${value}" == \"*\" && "${value}" == *\" ]]; then
    value="${value:1:${#value}-2}"
  elif [[ "${value}" == \'*\' && "${value}" == *\' ]]; then
    value="${value:1:${#value}-2}"
  fi
  printf '%s' "${value}"
}

first_existing_file() {
  local candidate
  for candidate in "$@"; do
    [[ -n "${candidate}" && -f "${candidate}" ]] || continue
    printf '%s' "${candidate}"
    return 0
  done
  return 1
}

resolve_sha_file() {
  if [[ -n "${sha_file}" ]]; then
    printf '%s' "${sha_file}"
    return 0
  fi

  first_existing_file \
    /opt/hydroponics/.installed-sha256 \
    /opt/hydroponics-ui/.installed-sha256
}

resolve_version_file() {
  if [[ -n "${version_file}" ]]; then
    printf '%s' "${version_file}"
    return 0
  fi

  first_existing_file \
    /opt/hydroponics/.release-version \
    /opt/hydroponics-ui/.release-version
}

read_installed_sha() {
  local file
  file="$(resolve_sha_file || true)"
  if [[ -n "${file}" && -f "${file}" ]]; then
    cat "${file}"
  fi
}

read_release_version() {
  local file
  file="$(resolve_version_file || true)"
  if [[ -n "${file}" && -f "${file}" ]]; then
    awk 'NF { print $1; exit }' "${file}"
  fi
}

print_kiosk_version() {
  local version sha
  version="$(read_release_version || true)"
  sha="$(read_installed_sha | awk 'NF { print tolower($1); exit }' || true)"
  printf 'version=%s\n' "${version}"
  printf 'sha256=%s\n' "${sha}"
}

accept_legacy_scp() {
  local -a parts=()
  local part dest="" saw_target=0
  read -r -a parts <<< "${orig}"
  [[ "${#parts[@]}" -ge 3 && "${parts[0]}" == "scp" ]] || return 1

  local index=1
  while [[ "${index}" -lt "${#parts[@]}" ]]; do
    part="${parts[$index]}"
    case "${part}" in
      -t)
        saw_target=1
        ;;
      -p|-d|-v)
        ;;
      --)
        ;;
      -*)
        return 1
        ;;
      *)
        dest="$(strip_optional_quotes "${part}")"
        [[ "${index}" -eq $((${#parts[@]} - 1)) ]] || return 1
        ;;
    esac
    index=$((index + 1))
  done

  [[ "${saw_target}" -eq 1 && -n "${dest}" ]] || return 1
  is_safe_incoming_path "${dest}" || reject "rejected path"
  exec scp -t -- "${dest}"
}

case "${orig}" in
  version)
    print_kiosk_version
    ;;
  "cat /opt/hydroponics/.installed-sha256")
    read_installed_sha
    ;;
  python3\ -c\ *)
    exec bash -lc "${orig}"
    ;;
  sha256sum\ /home/samual/incoming/*)
    file="${orig#sha256sum }"
    is_safe_incoming_path "${file}" || reject "rejected path"
    exec sha256sum "${file}"
    ;;
  hydroponics-ui-update\ --source\ /home/samual/incoming/*)
    # Expected Phase 1 kiosk flags (kiosk repo change):
    #   hydroponics-ui-update --source <file> --sha256 <hex>
    exec sudo -n /usr/local/bin/${orig}
    ;;
  hydroponics-ui-update\ --check)
    exec sudo -n /usr/local/bin/hydroponics-ui-update --check
    ;;
  scp\ *)
    accept_legacy_scp || reject "rejected command"
    ;;
  *)
    reject "rejected command"
    ;;
esac
