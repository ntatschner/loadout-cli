#!/usr/bin/env bash
# Works out the version a release cut from the Actions page ships, and refuses
# one it may not.
#
# Loadout follows semver, and while it is on 0.x a release adding something
# people can use takes a minor bump and a release of repairs only takes a
# patch. The kind names that choice in the words it is made in:
#
#   fix       0.4.2 -> 0.4.3
#   feature   0.4.2 -> 0.5.0
#   breaking  0.4.2 -> 1.0.0
#   exact     the version given, which has to be newer than the newest release
#
# A version given with fix, feature or breaking has to be the one that kind
# works out. It is a check on the person, not an override: somebody who typed
# 0.136.0 and chose fix after 0.134.0 meant one of the two, and guessing which
# would publish the wrong one.
#
# Usage: next-version.sh <newest released version> <kind> [<version>]
# Prints the version to release.
set -euo pipefail

refuse() {
    echo "::error::$1" >&2
    exit 1
}

semver='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'

newest=${1:?the newest released version}
kind=${2:?the kind of release}
asked=${3:-}
asked=${asked#v}
asked=${asked//[[:space:]]/}

[[ $newest =~ $semver ]] ||
    refuse "The newest release, '$newest', is not a version of the form X.Y.Z."

major=${BASH_REMATCH[1]}
minor=${BASH_REMATCH[2]}
patch=${BASH_REMATCH[3]}

if [ -n "$asked" ] && ! [[ $asked =~ $semver ]]; then
    refuse "'$asked' is not a version of the form X.Y.Z, such as $major.$((minor + 1)).0."
fi

case $kind in
    fix) next="$major.$minor.$((patch + 1))" ;;
    feature) next="$major.$((minor + 1)).0" ;;
    breaking) next="$((major + 1)).0.0" ;;
    exact)
        [ -n "$asked" ] || refuse "An exact release needs the version, such as $major.$((minor + 1)).0."
        next=$asked
        ;;
    *) refuse "'$kind' is not a kind of release. Choose fix, feature, breaking or exact." ;;
esac

if [ -n "$asked" ] && [ "$asked" != "$next" ]; then
    refuse "You asked for $asked, but a $kind release after $newest is $next. Leave the version empty, correct it, or choose exact."
fi

if [ "$next" = "$newest" ] || [ "$(printf '%s\n%s\n' "$newest" "$next" | sort -V | tail -1)" != "$next" ]; then
    refuse "$next is not newer than $newest, the newest release."
fi

echo "$next"
