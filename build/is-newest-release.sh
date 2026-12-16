#!/usr/bin/env bash
# Says whether a release tag is the newest release, so that only the newest is
# marked Latest on GitHub and written to the Homebrew tap.
#
# Publishing always used to mark the release Latest and update the tap. That is
# right for every release cut in order, and wrong for one re-run late: on 16 Dec
# 2026 0.130.0's Release was re-run after 0.131.0 had published, so 0.130.0
# became Latest, the tap went back to it, and anybody updating was handed the
# older version.
#
# A tag is the newest when no published release (drafts and prereleases left
# out) carries a higher version. Equal counts as newest, so a re-run of the
# newest release still marks itself Latest.
#
# Writes newest=true or newest=false to $GITHUB_OUTPUT when it is set, and
# prints it either way.
#
# Usage: is-newest-release.sh <tag>          (asks gh, reads GITHUB_REPOSITORY)
#        PUBLISHED="v1.2.0 v1.3.0" is-newest-release.sh <tag>
set -euo pipefail

tag=${1:?Usage: is-newest-release.sh <tag>}
version=${tag#v}

if [ -z "${PUBLISHED+set}" ]; then
    PUBLISHED=$(gh release list --repo "${GITHUB_REPOSITORY:?}" --limit 100 \
        --exclude-drafts --exclude-pre-releases --json tagName --jq '.[].tagName')
fi

highest=$(
    for published in $PUBLISHED; do
        printf '%s\n' "${published#v}"
    done | sort -V | tail -n 1
)

if [ -z "$highest" ] ||
    [ "$(printf '%s\n%s\n' "$highest" "$version" | sort -V | tail -n 1)" = "$version" ]; then
    newest=true
else
    newest=false
fi

if [ "$newest" = false ]; then
    echo "::warning::$tag is older than $highest, which is already published, so it is not marked Latest and the Homebrew tap is left on $highest." >&2
fi

echo "newest=$newest"

if [ -n "${GITHUB_OUTPUT:-}" ]; then
    echo "newest=$newest" >> "$GITHUB_OUTPUT"
fi
