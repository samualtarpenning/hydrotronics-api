#!/usr/bin/env bash
# Compute the Hydrotronics release tag (vMAJOR.MINOR.PATCH).
#
# Latest tag: the highest tag matching ^v[0-9]+\.[0-9]+\.[0-9]+$.
# Tags such as "latest" and "archive/*" are ignored. With no semver tag,
# the version is v4.0.0 for every bump choice (there is nothing to increment).
#
# On a push of an explicit vMAJOR.MINOR.PATCH tag, that tag is the version
# and is not raised to the major floor.
# Otherwise the bump is:
#   major  any commit message contains BREAKING CHANGE: or BREAKING-CHANGE:,
#          or the subject has a breaking prefix such as feat!: or fix(api)!:
#   minor  any subject starts with feat: or feat(scope):
#   patch  every other commit
# After the bump, a major below 4 is raised to 4. The bumped minor and patch
# stay, so v1.1.1 plus a patch is v4.1.2 and a breaking change on v4.1.2 is
# v5.0.0. An unchanged tag is reported as-is, even when its major is below 4.
# Manual --bump patch|minor|major overrides that classification.
# --bump auto with no commits since the latest semver tag reports that tag
# and sets unchanged=true so the workflow does not publish a duplicate.
#
# --format text   (default) prints the tag
# --format github prints Actions output keys
set -euo pipefail

event="push"
ref="refs/heads/master"
bump="auto"
sha=""
format="text"
minimum_major=4

usage() {
  echo "usage: compute-version.sh [--event NAME] [--ref REF] [--bump auto|patch|minor|major] [--sha SHA] [--format text|github]" >&2
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --event)
      event="${2:-}"
      shift 2
      ;;
    --ref)
      ref="${2:-}"
      shift 2
      ;;
    --bump)
      bump="${2:-}"
      shift 2
      ;;
    --sha)
      sha="${2:-}"
      shift 2
      ;;
    --format)
      format="${2:-}"
      shift 2
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "unknown argument: ${1}" >&2
      usage
      exit 2
      ;;
  esac
done

case "${bump}" in
  auto|patch|minor|major) ;;
  *)
    echo "invalid bump: ${bump}" >&2
    exit 2
    ;;
esac

case "${format}" in
  text|github) ;;
  *)
    echo "invalid format: ${format}" >&2
    exit 2
    ;;
esac

if ! git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
  echo "compute-version.sh must run inside a git repository" >&2
  exit 1
fi

latest_semver() {
  local tags
  tags="$(git tag --list | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' || true)"
  if [[ -z "${tags}" ]]; then
    return 0
  fi
  printf '%s\n' "${tags}" | sort -V | tail -n 1
}

previous_tag() {
  local version="$1"
  local tags tag previous="" smaller
  tags="$(git tag --list | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' || true)"
  if [[ -z "${tags}" ]]; then
    return 0
  fi
  while IFS= read -r tag; do
    [[ -n "${tag}" ]] || continue
    smaller="$(printf '%s\n%s\n' "${tag}" "${version}" | sort -V | head -n 1)"
    # Stop at the chosen version or any higher tag. The last tag kept is the
    # greatest semver strictly below the release being published.
    if [[ "${smaller}" == "${version}" ]]; then
      break
    fi
    previous="${tag}"
  done < <(printf '%s\n' "${tags}" | sort -V)
  printf '%s' "${previous}"
}

classify_commit() {
  local subject="$1"
  local body="$2"
  local message="${subject}"$'\n'"${body}"
  local breaking_subject='^[[:space:]]*[A-Za-z]+(\([^)]*\))?!:'
  local feat_subject='^[[:space:]]*feat(\([^)]*\))?:'
  if [[ "${subject}" =~ ${breaking_subject} ]] \
    || [[ "${message}" == *"BREAKING CHANGE:"* ]] \
    || [[ "${message}" == *"BREAKING-CHANGE:"* ]]; then
    printf '3'
    return 0
  fi
  if [[ "${subject}" =~ ${feat_subject} ]]; then
    printf '2'
    return 0
  fi
  printf '1'
}

highest_bump() {
  local range="$1"
  local rank=1
  local commit subject body commit_rank
  while IFS= read -r commit; do
    [[ -n "${commit}" ]] || continue
    subject="$(git log -1 --format=%s "${commit}" | tr -d '\r')"
    body="$(git log -1 --format=%b "${commit}" | tr -d '\r')"
    commit_rank="$(classify_commit "${subject}" "${body}")"
    if (( commit_rank > rank )); then
      rank="${commit_rank}"
    fi
  done < <(git rev-list "${range}")
  case "${rank}" in
    3) printf 'major' ;;
    2) printf 'minor' ;;
    *) printf 'patch' ;;
  esac
}

bump_version() {
  local current="$1"
  local level="$2"
  local semver_re='^v([0-9]+)\.([0-9]+)\.([0-9]+)$'
  if [[ ! "${current}" =~ ${semver_re} ]]; then
    echo "not a semver tag: ${current}" >&2
    exit 1
  fi
  local major="${BASH_REMATCH[1]}"
  local minor="${BASH_REMATCH[2]}"
  local patch="${BASH_REMATCH[3]}"
  case "${level}" in
    major)
      major=$((10#${major} + 1))
      minor=0
      patch=0
      ;;
    minor)
      minor=$((10#${minor} + 1))
      patch=0
      ;;
    patch)
      patch=$((10#${patch} + 1))
      ;;
    *)
      echo "unknown bump level: ${level}" >&2
      exit 1
      ;;
  esac
  if (( 10#${major} < minimum_major )); then
    major="${minimum_major}"
  fi
  printf 'v%s.%s.%s' "${major}" "${minor}" "${patch}"
}

explicit_tag=""
if [[ "${event}" == "push" && "${ref}" == refs/tags/* ]]; then
  explicit_tag="${ref#refs/tags/}"
  if [[ ! "${explicit_tag}" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "explicit release tag must be vMAJOR.MINOR.PATCH, got ${explicit_tag}" >&2
    exit 1
  fi
fi

version=""
unchanged="false"
if [[ -n "${explicit_tag}" ]]; then
  version="${explicit_tag}"
  unchanged="false"
else
  base="$(latest_semver)"
  if [[ -z "${base}" ]]; then
    version="v${minimum_major}.0.0"
    unchanged="false"
  else
    count="$(git rev-list --count "${base}..HEAD")"
    if [[ "${count}" -eq 0 && "${bump}" == "auto" ]]; then
      version="${base}"
      unchanged="true"
    else
      level="${bump}"
      if [[ "${bump}" == "auto" ]]; then
        level="$(highest_bump "${base}..HEAD")"
      fi
      version="$(bump_version "${base}" "${level}")"
      unchanged="false"
    fi
  fi
fi

previous="$(previous_tag "${version}")"

if [[ "${format}" == "github" ]]; then
  numeric="${version#v}"
  informational="${numeric}"
  if [[ -n "${sha}" ]]; then
    informational="${numeric}+${sha}"
  fi
  printf 'version=%s\n' "${version}"
  printf 'numeric=%s\n' "${numeric}"
  printf 'assembly_version=%s.0\n' "${numeric}"
  printf 'informational_version=%s\n' "${informational}"
  printf 'unchanged=%s\n' "${unchanged}"
  printf 'previous=%s\n' "${previous}"
else
  printf '%s\n' "${version}"
fi
