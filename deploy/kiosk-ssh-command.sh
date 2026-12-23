#!/usr/bin/env bash
# Restricted command= wrapper for the hydro kiosk key.
# Install on the kiosk as /usr/local/bin/hydrotronics-kiosk-ssh-command
# and point authorized_keys at it:
#   command="/usr/local/bin/hydrotronics-kiosk-ssh-command",no-port-forwarding,no-X11-forwarding,no-agent-forwarding,no-pty ssh-ed25519 AAAA... hydro-kiosk
set -euo pipefail

orig="${SSH_ORIGINAL_COMMAND:-}"
incoming="/home/samual/incoming"

case "${orig}" in
  "cat /opt/hydroponics/.installed-sha256")
    exec cat /opt/hydroponics/.installed-sha256
    ;;
  python3\ -c\ *)
    exec bash -lc "${orig}"
    ;;
  sha256sum\ /home/samual/incoming/*)
    file="${orig#sha256sum }"
    [[ "${file}" == "${incoming}/"* && "${file}" != *".."* ]] || { echo "rejected path" >&2; exit 1; }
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
  *)
    echo "rejected command" >&2
    exit 1
    ;;
esac
