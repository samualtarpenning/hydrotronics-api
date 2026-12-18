#!/usr/bin/env bash
# Shell tests for deploy/compute-version.sh. Each case uses a throwaway git repo.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
SCRIPT="${ROOT}/deploy/compute-version.sh"
WORKFLOW="${ROOT}/.github/workflows/release-arm64.yml"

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

git_init() {
  local dir="$1"
  git init -q -b master "${dir}"
  git -C "${dir}" config user.email "version-test@example.com"
  git -C "${dir}" config user.name "Version Test"
  git -C "${dir}" config commit.gpgsign false
  git -C "${dir}" config tag.gpgsign false
  git -C "${dir}" config core.fsmonitor false
  git -C "${dir}" config core.untrackedcache false
}

commit_msg() {
  local dir="$1"
  shift
  git -C "${dir}" commit -q --allow-empty "$@"
}

version_of() {
  local dir="$1"
  shift
  (
    cd "${dir}"
    bash "${SCRIPT}" "$@"
  )
}

github_value() {
  local output="$1" key="$2"
  printf '%s\n' "${output}" | awk -F= -v key="${key}" '$1 == key { sub(/^[^=]*=/, ""); print; exit }'
}

bash -n "${SCRIPT}"

tmpdir="$(mktemp -d)"
trap 'rm -rf "${tmpdir}"' EXIT

# No tags yet: the first release is v4.0.0, including breaking commits and a manual major.
repo="${tmpdir}/none"
git_init "${repo}"
commit_msg "${repo}" -m "feat!: initial api"
assert_eq "no tags" "v4.0.0" "$(version_of "${repo}")"
assert_eq "no tags, manual major" "v4.0.0" "$(version_of "${repo}" --event workflow_dispatch --bump major)"

# Non-semver tags do not count as a starting point.
repo="${tmpdir}/ignored"
git_init "${repo}"
commit_msg "${repo}" -m "chore: import"
git -C "${repo}" tag latest
git -C "${repo}" tag archive/legacy
git -C "${repo}" tag v1.0.0-rc.1
git -C "${repo}" tag v1
commit_msg "${repo}" -m "feat: add a sensor"
assert_eq "ignore latest and archive tags" "v4.0.0" "$(version_of "${repo}")"

# Patch: a normal subject, fix:, and chore: after v1.2.3.
repo="${tmpdir}/patch"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "Tighten the pump latch"
assert_eq "normal commit" "v4.2.4" "$(version_of "${repo}" --event push --ref refs/heads/master --bump auto)"
commit_msg "${repo}" -m "fix: null sensor"
commit_msg "${repo}" -m "chore: tidy logs"
commit_msg "${repo}" -m "Feature: not a conventional feat"
assert_eq "fix and chore stay on patch" "v4.2.4" "$(version_of "${repo}")"

# Minor: feat: and feat(scope): beat an earlier fix.
repo="${tmpdir}/minor"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "fix: latch"
commit_msg "${repo}" -m "feat: add nightly flush"
assert_eq "feat: minor" "v4.3.0" "$(version_of "${repo}")"

repo="${tmpdir}/minor-scope"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "feat(api): expose the release version"
assert_eq "feat(scope): minor" "v4.3.0" "$(version_of "${repo}")"

# Major: subject bang prefix and breaking footers beat feat:.
# A computed major below 4 is raised to 4, so these land on v4.0.0.
repo="${tmpdir}/major-bang"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "feat: add a screen"
commit_msg "${repo}" -m "feat!: rename the relay contract"
assert_eq "feat!: major" "v4.0.0" "$(version_of "${repo}")"

repo="${tmpdir}/major-scope"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.4.0
commit_msg "${repo}" -m "fix(api)!: drop the legacy header"
assert_eq "fix(api)!: major" "v4.0.0" "$(version_of "${repo}")"

repo="${tmpdir}/major-footer"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.4.0
commit_msg "${repo}" -m "refactor: split the hub" -m "BREAKING CHANGE: clients must send the new header"
assert_eq "BREAKING CHANGE: major" "v4.0.0" "$(version_of "${repo}")"

repo="${tmpdir}/major-hyphen"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v3.1.4
commit_msg "${repo}" -m "refactor: split the hub" -m "BREAKING-CHANGE: clients must send the new header"
assert_eq "BREAKING-CHANGE: major" "v4.0.0" "$(version_of "${repo}")"

# Highest semver wins, and v1.10.0 sorts above v1.9.0.
repo="${tmpdir}/sort"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.0
git -C "${repo}" tag v1.9.0
git -C "${repo}" tag v1.10.0
git -C "${repo}" tag latest
git -C "${repo}" tag archive/v9.9.9
commit_msg "${repo}" -m "fix: clock skew"
assert_eq "highest semver tag" "v4.10.1" "$(version_of "${repo}")"

# Manual workflow_dispatch overrides commit classification.
repo="${tmpdir}/manual"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "feat!: breaking rename"
assert_eq "dispatch patch overrides breaking" "v4.2.4" "$(version_of "${repo}" --event workflow_dispatch --bump patch)"
assert_eq "dispatch minor overrides breaking" "v4.3.0" "$(version_of "${repo}" --event workflow_dispatch --bump minor)"
assert_eq "dispatch major" "v4.0.0" "$(version_of "${repo}" --event workflow_dispatch --bump major)"
assert_eq "dispatch auto still breaking" "v4.0.0" "$(version_of "${repo}" --event workflow_dispatch --bump auto)"

repo="${tmpdir}/manual-chore"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "chore: comments only"
assert_eq "dispatch minor overrides chore" "v4.3.0" "$(version_of "${repo}" --event workflow_dispatch --bump minor)"

# An explicit semver tag push is that version, not an automatic bump.
repo="${tmpdir}/explicit"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "feat!: would have been major"
assert_eq "explicit tag" "v3.4.5" "$(version_of "${repo}" --event push --ref refs/tags/v3.4.5 --bump auto)"
assert_eq "explicit tag below the floor" "v1.1.1" "$(version_of "${repo}" --event push --ref refs/tags/v1.1.1 --bump auto)"

set +e
explicit_err="$(version_of "${repo}" --event push --ref refs/tags/v1.2 2>&1 >/dev/null)"
explicit_status=$?
set -e
if [[ "${explicit_status}" -eq 0 ]]; then
  fail "non-semver tag push should fail, got: ${explicit_err}"
fi
ok "reject v1.2 tag push"

set +e
latest_err="$(version_of "${repo}" --event push --ref refs/tags/latest 2>&1 >/dev/null)"
latest_status=$?
set -e
if [[ "${latest_status}" -eq 0 ]]; then
  fail "latest tag push should fail, got: ${latest_err}"
fi
ok "reject latest tag push"

# No commits since the tag: auto reports the existing release and unchanged=true.
repo="${tmpdir}/unchanged"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.2.3
github="$(version_of "${repo}" --format github --sha abcdef1234567890 --bump auto)"
assert_eq "unchanged version" "v1.2.3" "$(github_value "${github}" version)"
assert_eq "unchanged flag" "true" "$(github_value "${github}" unchanged)"
assert_eq "unchanged numeric" "1.2.3" "$(github_value "${github}" numeric)"
assert_eq "unchanged assembly" "1.2.3.0" "$(github_value "${github}" assembly_version)"
assert_eq "unchanged informational" "1.2.3+abcdef1234567890" "$(github_value "${github}" informational_version)"

github="$(version_of "${repo}" --format github --event workflow_dispatch --bump minor --sha deadbeef)"
assert_eq "manual bump with no new commits" "v4.3.0" "$(github_value "${github}" version)"
assert_eq "manual bump is not unchanged" "false" "$(github_value "${github}" unchanged)"
assert_eq "manual informational" "4.3.0+deadbeef" "$(github_value "${github}" informational_version)"

# previous is the greatest semver strictly below the release.
repo="${tmpdir}/previous"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.0.0
git -C "${repo}" tag v1.2.3
commit_msg "${repo}" -m "fix: one"
github="$(version_of "${repo}" --format github)"
assert_eq "previous tag" "v1.2.3" "$(github_value "${github}" previous)"
assert_eq "previous version" "v4.2.4" "$(github_value "${github}" version)"
assert_eq "previous unchanged" "false" "$(github_value "${github}" unchanged)"

# Major floor: a bump from below v4 keeps the bumped minor and patch.
repo="${tmpdir}/floor-patch"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.1.1
commit_msg "${repo}" -m "fix: latch the pump"
assert_eq "v1.1.1 patch lifts to v4" "v4.1.2" "$(version_of "${repo}")"
assert_eq "v1.1.1 manual patch lifts to v4" "v4.1.2" "$(version_of "${repo}" --event workflow_dispatch --bump patch)"

repo="${tmpdir}/floor-minor"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v1.1.1
commit_msg "${repo}" -m "feat: add nightly flush"
assert_eq "v1.1.1 minor lifts to v4" "v4.2.0" "$(version_of "${repo}")"
assert_eq "v1.1.1 manual minor lifts to v4" "v4.2.0" "$(version_of "${repo}" --event workflow_dispatch --bump minor)"

# At major 4 the floor does not change the bump, and a breaking change goes to v5.
repo="${tmpdir}/floor-current-patch"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v4.1.2
commit_msg "${repo}" -m "fix: clock skew"
assert_eq "v4 patch" "v4.1.3" "$(version_of "${repo}")"

repo="${tmpdir}/floor-current-minor"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v4.1.2
commit_msg "${repo}" -m "feat: expose server version"
assert_eq "v4 minor" "v4.2.0" "$(version_of "${repo}")"

repo="${tmpdir}/floor-current-major"
git_init "${repo}"
commit_msg "${repo}" -m "chore: base"
git -C "${repo}" tag v4.1.2
commit_msg "${repo}" -m "feat!: rename the relay contract"
assert_eq "v4 breaking change" "v5.0.0" "$(version_of "${repo}")"
assert_eq "v4 manual major" "v5.0.0" "$(version_of "${repo}" --event workflow_dispatch --bump major)"

# Workflow contract: permissions, full git history, and the release shape.
require_workflow() {
  local needle="$1"
  if ! grep -F -q -- "${needle}" "${WORKFLOW}"; then
    fail "workflow is missing: ${needle}"
  fi
  ok "workflow has ${needle}"
}

require_workflow "contents: write"
require_workflow "fetch-depth: 0"
require_workflow "fetch-tags: true"
require_workflow "default: auto"
require_workflow "- auto"
require_workflow "- patch"
require_workflow "- minor"
require_workflow "- major"
require_workflow "github-actions[bot]"
require_workflow "-p:Version="
require_workflow "-p:AssemblyVersion="
require_workflow "-p:FileVersion="
require_workflow "-p:InformationalVersion="
require_workflow "IncludeSourceRevisionInInformationalVersion=false"
require_workflow "--generate-notes"
require_workflow "--latest=true"
require_workflow "--latest=false"
require_workflow "--prerelease=false"
require_workflow "version: \$version"
require_workflow "refs/tags/latest"

echo "compute-version tests passed"
