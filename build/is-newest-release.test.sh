#!/usr/bin/env bash
# Cases for build/is-newest-release.sh, run by the release job before it
# decides. Run from the repository root.
set -uo pipefail
s=build/is-newest-release.sh
fail=0
check() { # expected tag published
    got=$(GITHUB_OUTPUT= PUBLISHED="$3" bash "$s" "$2" 2>/dev/null)
    if [ "$got" = "newest=$1" ]; then echo "ok   $2 over [$3] -> $1"
    else echo "FAIL $2 over [$3] -> got '$got', wanted $1"; fail=1; fi
}
check false v0.130.0 "v0.131.0 v0.130.0 v0.129.1"
check true  v0.132.0 "v0.131.0 v0.130.0"
check true  v0.132.0 "v0.132.0 v0.131.0"
check true  v0.10.0  "v0.9.0 v0.9.9"
check false v0.9.9   "v0.10.0"
check true  v1.0.0   ""
check false v0.131.1 "v0.132.0"
check true  v0.131.1 "v0.131.0 v0.130.0"
check false v0.9.5   "v0.10.0 v0.9.0"
exit $fail
