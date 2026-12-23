# Updates center (Phase 1)

The server Pi is the only machine that talks to GitHub Releases. The kiosk, camera, and ESP boards stay on the isolated `10.42.0.0/24` AP.

Phase 1 implements inventory, check, install jobs, settings, and the three hub events. Real install targets are `server-api`, `timers-service`, and `kiosk`. Camera and ESP rows appear in the inventory and refuse install. Desktop is client-managed.

## Timers hosting

After the v2 timers work, the supported default is **in-process** timers on `:8080` (`TimersService:BaseUrl` empty). In that mode:

- `timers-service` reports the same version as `server-api`
- installing `timers-service` alone runs the same server update
- if both are selected, `timers-service` is skipped as installed together with `server-api`

If `TimersService:BaseUrl` is set (standalone `:8081`), `timers-service` is a separate helper install via `hydrotronics-timers-update`. Releases then need `hydrotronics-timers-linux-arm64.tar.gz`.

Safety checks follow the live control path: v2 interval pulses, a v2 transition due within two minutes, manual overrides, one-shots, legacy cycles, safety latches, and fail-safe/interlock holds. Restarting `server-api` or `timers-service` waits on the same busy/fail-safe policy.

## Routes

All of these need `X-Api-Key`.

| Method | Path |
| --- | --- |
| GET | `/api/v2/updates` |
| POST | `/api/v2/updates/check` |
| POST | `/api/v2/updates/install` |
| GET | `/api/v2/updates/jobs/{id}` |
| GET | `/api/v2/updates/jobs?limit=` |
| POST | `/api/v2/updates/jobs/{id}/targets/{target}/retry` |
| POST | `/api/v2/updates/jobs/{id}/cancel` |
| GET | `/api/v2/settings` (includes `updates`) |
| PUT | `/api/v2/settings/updates` |

Hub events on `/hubs/live`: `UpdateProgress`, `UpdateJobCompleted`, `UpdatesAvailable`. Existing events are unchanged. `UpdateProgress` is `{jobId,target,stage,percent,error,seq,timestampUtc}`.

Job files live in `/var/lib/hydrotronics/updates/jobs/<id>.json`. Settings live in `/var/lib/hydrotronics/updates/settings.json`, not in `appsettings*.json`. Cached artifacts live in `/var/lib/hydrotronics/updates/cache/`. `hydrotronics-update` still preserves `appsettings*.json` and `tools/`.

## Pi setup

1. Install the existing API updater if needed: `sudo bash deploy/install-updater.sh deploy/hydrotronics-update.sh`
2. Install the Updates helper: `sudo bash deploy/install-updates-center.sh`
3. Confirm `/var/lib/hydrotronics/updates` is owned by `hydro`
4. Create the kiosk key (no passphrase):
   ```bash
   sudo -u hydro ssh-keygen -t ed25519 -f /var/lib/hydrotronics/.ssh/kiosk_ed25519 -N '' -C hydro-kiosk
   ```
5. Pin the kiosk host key:
   ```bash
   sudo -u hydro ssh-keyscan -H 10.42.0.10 | sudo tee -a /var/lib/hydrotronics/.ssh/known_hosts
   sudo chown hydro:hydro /var/lib/hydrotronics/.ssh/known_hosts
   ```
6. On the kiosk (`10.42.0.10`), install `deploy/kiosk-ssh-command.sh` as `/usr/local/bin/hydrotronics-kiosk-ssh-command`, create `/home/samual/incoming` writable by the SSH user, and add the public key to `authorized_keys` with:
   ```
   command="/usr/local/bin/hydrotronics-kiosk-ssh-command",no-port-forwarding,no-X11-forwarding,no-agent-forwarding,no-pty ssh-ed25519 AAAA... hydro-kiosk
   ```
   The wrapper accepts the SHA probe even when `/opt/hydroponics/.installed-sha256` is missing, and it accepts legacy `scp -t` uploads into `/home/samual/incoming`. The API calls `scp -O` so OpenSSH 10 uses the SCP protocol instead of SFTP.
   The `version` command prints `version=<semver>` from `.release-version` when that file exists, plus `sha256=<hex>` from `.installed-sha256`. Until the kiosk has the updated wrapper, the API falls back to the legacy SHA probe and shows a 7-character hash instead of the full digest.

The API starts `hydrotronics-updater@<jobId>.service` through polkit (`deploy/49-hydrotronics-updater.rules`). The sudoers fallback is `deploy/hydrotronics-updater.sudoers`. The helper runs `/usr/local/bin/hydrotronics-update --tag <tag>` outside the API cgroup. `hydrotronics-update` already waits for `/health` before exiting 0, so the restarted API treats `helperExitCode: 0` as success and does not wait on a second `health-check` stage. Existing Pi helpers may still write `stage: "health-check"` with `helperExitCode: 0`; recovery accepts that combination, and if the helper has not written its exit code yet the API watches the job file until it appears.

## Kiosk updater flag (separate kiosk-repo change)

The kiosk cannot reach GitHub on the AP. The server pushes the cached tarball and runs:

```bash
hydroponics-ui-update --source /home/samual/incoming/hydroponics-ui-linux-arm64.tar.gz --sha256 <hex>
```

`--source` must install from that local file and skip every GitHub call. `--sha256` is the expected hex digest. Until the kiosk repo adds those flags, a kiosk install fails after the push. The API does not pass extra flags such as `--version`; a semver `.release-version` file is bundled in the kiosk tarball and extracted by the existing updater.

Kiosk `availableVersion` comes from GitHub's latest non-prerelease release (`v1.0.0` and later). If that endpoint is missing, the API falls back to the legacy `latest` tag. `currentVersion` is the installed `.release-version` when present, otherwise a 7-character SHA-256 prefix. The kiosk is up to date when the installed SHA-256 matches the release asset, or when both versions are semver and the installed version is at least the available version.

## What is real vs stubbed

Real: GitHub metadata/download/SHA-256 cache, job file store, inventory, settings, safety/window policy, server self-update helper path, kiosk SSH push (once the kiosk flag exists), in-process timers represented honestly.

Stubbed / later phases: camera install (`UPD_NO_RELEASE_SOURCE` in inventory, `UPD_OTA_UNSUPPORTED` on install), ESP OTA (`UPD_OTA_UNSUPPORTED`), desktop install (`UPD_CLIENT_MANAGED`), `GET /api/v2/updates/artifacts/{id}`.
