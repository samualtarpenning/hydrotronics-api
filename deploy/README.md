# Releases and the Pi updater

Pushes to `master` build a self-contained **linux-arm64** binary and publish a GitHub Release tagged `vMAJOR.MINOR.PATCH`. The release is not a prerelease. It is marked as GitHub's latest release, so this URL follows that tag:

`https://github.com/samualtarpenning/hydrotronics-api/releases/latest/download/hydrotronics-api-linux-arm64.tar.gz`

The same build is also attached to the literal `latest` tag. That tag is not GitHub's latest pointer (`--latest=false`). It exists so a Pi that still downloads `/releases/download/latest/` keeps updating before `install-updater.sh` is run again.

## How the version is chosen

`.github/workflows/release-arm64.yml` checks out the full history (`fetch-depth: 0`, tags included) and runs `deploy/compute-version.sh`.

The newest tag matching `vMAJOR.MINOR.PATCH` is the base. Tags that are not that shape, including `latest` and `archive/*`, are ignored. When no semver tag exists yet, the release is `v4.0.0`. A manual `patch`, `minor`, or `major` choice does not move the first release off `v4.0.0`, because there is no previous version to increment.

After that, a push to `master` looks at every commit since the latest semver tag:

| Commits since the tag | Next version |
| --- | --- |
| Any message contains `BREAKING CHANGE:` or `BREAKING-CHANGE:`, or a subject uses a breaking prefix such as `feat!:` or `fix(api)!:` | `vX+1.0.0` |
| Any subject starts with `feat:` or `feat(scope):`, and nothing in the range is breaking | `vX.Y+1.0` |
| Anything else (`fix:`, `chore:`, or a subject with no Conventional Commit prefix) | `vX.Y.Z+1` |

If that major is below 4, it is raised to 4 and the bumped minor and patch stay. `v1.1.1` plus a patch is `v4.1.2`. `v1.1.1` plus a minor is `v4.2.0`. A patch on `v4.1.2` is `v4.1.3`, and a breaking change on `v4.1.2` is `v5.0.0`. Pushing the tag `v1.2.3` publishes that exact version instead of calculating a bump. A tag that is already published is reported unchanged, including when its major is below 4.

`workflow_dispatch` has a `bump` input: `auto` (the default), `patch`, `minor`, or `major`. `auto` uses the table above. The other values force that bump even when the commit subjects would choose a different level.

The `vX.Y.Z` tag is created by `gh release create` with `GITHUB_TOKEN`. That token does not start another workflow run. A tag push from `github-actions[bot]` is skipped as well, so publishing the tag cannot build the same commit twice. Re-running the workflow on a commit that already has a published semver release does not build again.

`dotnet publish` receives the numeric version (`1.2.3`), `AssemblyVersion` and `FileVersion` (`1.2.3.0`), and `InformationalVersion` (`1.2.3` plus the commit SHA). `release-info.json` keeps `commit`, `ref`, `builtAtUtc`, `tarballSha256`, and the assembly hashes, and adds `"version": "v1.2.3"`. The release notes are generated from the commits since the previous semver tag, with that metadata in front. The assets are:

- `hydrotronics-api-linux-arm64.tar.gz`
- `hydrotronics-api-linux-arm64.tar.gz.sha256`
- `release-info.json`

## Pi updater

Install it once:

```bash
sudo bash deploy/install-updater.sh deploy/hydrotronics-update.sh
hydrotronics-update --check
```

With no `--tag`, the script downloads `/releases/latest/download/`, which is the newest non-prerelease `vX.Y.Z`. `--check` prints `installed-version` and `available-version` next to the SHA-256 and commit. After a successful update the Pi writes `/opt/hydrotronics/.release-version` beside `/opt/hydrotronics/.release-sha256`.

Roll back or pin a build with the semver tag:

```bash
sudo hydrotronics-update --tag v1.0.0
```

That downloads `/releases/download/v1.0.0/`. `--tag latest` still means the literal `latest` tag, which is only the compatibility mirror.

Re-run `install-updater.sh` once on a Pi that already has the updater. Until that reinstall, the old script keeps using `/releases/download/latest/` and still receives each new build, but it will not print `installed-version` or `available-version`.
