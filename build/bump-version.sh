#!/usr/bin/env bash
# Moves the repository from one version to the next, as a release commit does.
#
# The version is declared once, in Directory.Build.props, and repeated where a
# reader sees it: the install examples name the file to download, and the
# launcher screenshot shows the version in its menu bar. A release commit
# changes all of them, and InstallExampleVersionTests fails CI on any install
# example left behind. Only those shapes are changed, so a page saying
# something happened "in 0.120.0" keeps saying so.
#
# Usage: bump-version.sh <old version> <new version>   (from the repository root)
set -euo pipefail

refuse() {
    echo "::error::$1" >&2
    exit 1
}

old=${1:?the old version}
new=${2:?the new version}

grep -q "<Version>$old</Version>" Directory.Build.props ||
    refuse "Directory.Build.props does not declare $old, so it is not the version to move from."

export OLD=$old NEW=$new

# The install examples: artefact names, version flags and a feed's version
# field; the declaration; the screenshot's menu bar.
mapfile -t files < <({
    echo Directory.Build.props
    find . -maxdepth 1 -name '*.md'
    [ -d docs ] && find docs -name '*.md'
    [ -f docs/images/launcher.svg ] && echo docs/images/launcher.svg
} | sed 's|^\./||' | sort -u)

perl -pi -e '
    s/<Version>\Q$ENV{OLD}\E<\/Version>/<Version>$ENV{NEW}<\/Version>/g;
    s/(loadout[-_])\Q$ENV{OLD}\E([-_])/$1$ENV{NEW}$2/g;
    s/((?:-Version|--version)\s+)\Q$ENV{OLD}\E\b/$1$ENV{NEW}/g;
    s/("version":\s*")\Q$ENV{OLD}\E"/$1$ENV{NEW}"/g;
    s/\bv\Q$ENV{OLD}\E(<\/text>)/v$ENV{NEW}$1/g;
' "${files[@]}"

grep -q "<Version>$new</Version>" Directory.Build.props ||
    refuse "Directory.Build.props was not moved to $new."

if left=$(grep -rnE "loadout[-_]${old//./\\.}[-_]" "${files[@]}"); then
    refuse "These still offer $old for download: $left"
fi

git diff --stat
