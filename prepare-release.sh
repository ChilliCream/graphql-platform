#!/usr/bin/env bash

# Prepare graphql-platform and the downstream repositories for the first release of a new minor
# or major version. In graphql-platform, create the release/vX.Y branch from main for the stable
# X.Y.0 release, and keep main as the default branch. A later patch fails there when its branch
# is missing. In the downstream repositories, create the branch where it is missing and make it
# the default branch where it is the newest one. Uses the gh CLI with your login.

set -euo pipefail

if (( $# != 1 )); then
    echo "Usage: ./prepare-release.sh <version>" >&2
    exit 2
fi

version="$1"
number='(0|[1-9][0-9]*)'
if [[ ! "$version" =~ ^$number\.$number(\.$number(-[0-9A-Za-z.-]+)?)?$ ]]; then
    echo "Invalid version: '$version'. Expected X.Y, X.Y.Z, or X.Y.Z-<suffix>." >&2
    exit 2
fi

# X.Y stands for the stable release X.Y.0.
if [[ "$version" != *.*.* ]]; then
    version="$version.0"
fi

IFS=. read -r major minor _ <<< "$version"
lane="release/v$major.$minor"
lane_key=$(( major * 1000 + minor ))

repos=(
    graphql-platform-commercial
    nitro-client-publish
    nitro-client-upload
    nitro-client-validate
    nitro-fusion-publish
    nitro-fusion-upload
    nitro-fusion-validate
    nitro-mcp-publish
    nitro-mcp-upload
    nitro-mcp-validate
    nitro-openapi-publish
    nitro-openapi-upload
    nitro-openapi-validate
    nitro-schema-download
    nitro-schema-publish
    nitro-schema-upload
    nitro-schema-validate
)

# graphql-platform gets its branch, and nitro-azure-pipelines-tasks is released, for stable
# versions only.
if [[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    repos+=(graphql-platform nitro-azure-pipelines-tasks)
fi

prepare_platform() {
    local repo="ChilliCream/graphql-platform"
    local existing_ref main_sha
    existing_ref=$(gh api "repos/$repo/git/matching-refs/heads/$lane" \
        --jq ".[] | select(.ref == \"refs/heads/$lane\") | .ref")

    if [[ -n "$existing_ref" ]]; then
        return
    fi

    if [[ "$version" != "$major.$minor.0" ]]; then
        echo "$repo: $lane is missing, and only $major.$minor.0 creates it from main. Create it" \
            "from the existing $major.$minor branch, or from the latest $major.$minor release." >&2
        return 1
    fi

    main_sha=$(gh api "repos/$repo/git/ref/heads/main" --jq .object.sha)
    echo "$repo: creating $lane from main at $main_sha"
    gh api "repos/$repo/git/refs" --silent -f ref="refs/heads/$lane" -f sha="$main_sha"
}

prepare_repo() {
    local repo="ChilliCream/$1"
    local lanes exists newest_key base_key base_sha lane_version sha lane_major lane_minor key default_branch
    lanes=$(gh api --paginate "repos/$repo/git/matching-refs/heads/release/v" \
        --jq '.[] | select(.ref | test("/v[0-9]+\\.[0-9]+$")) | "\(.ref | ltrimstr("refs/heads/release/v")) \(.object.sha)"')

    exists=false
    newest_key=$lane_key
    base_key=-1
    base_sha=""
    while read -r lane_version sha; do
        if [[ -z "$lane_version" ]]; then
            continue
        fi
        IFS=. read -r lane_major lane_minor <<< "$lane_version"
        key=$(( lane_major * 1000 + lane_minor ))
        if (( key > newest_key )); then
            newest_key=$key
        fi
        if (( key == lane_key )); then
            exists=true
        elif (( key < lane_key && key > base_key )); then
            base_key=$key
            base_sha="$sha"
        fi
    done <<< "$lanes"

    if [[ "$exists" == "false" && -n "$base_sha" ]]; then
        echo "$repo: creating $lane"
        gh api "repos/$repo/git/refs" --silent -f ref="refs/heads/$lane" -f sha="$base_sha"
        exists=true
    fi

    if [[ "$exists" == "true" ]] && (( newest_key == lane_key )); then
        default_branch=$(gh api "repos/$repo" --jq .default_branch)
        if [[ "$default_branch" != "$lane" ]]; then
            echo "$repo: making $lane the default branch"
            gh api --method PATCH "repos/$repo" --silent -f default_branch="$lane"
        fi
    fi
}

# Each repository is independent, so prepare them all at once and report every failure at the end.
process_ids=()
for name in "${repos[@]}"; do
    if [[ "$name" == "graphql-platform" ]]; then
        prepare_platform &
    else
        prepare_repo "$name" &
    fi
    process_ids+=("$!")
done

failed=()
for i in "${!process_ids[@]}"; do
    if ! wait "${process_ids[$i]}"; then
        failed+=("${repos[$i]}")
    fi
done

if (( ${#failed[@]} > 0 )); then
    echo "Failed to prepare: ${failed[*]}" >&2
    exit 1
fi
