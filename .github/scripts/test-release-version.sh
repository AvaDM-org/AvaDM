#!/usr/bin/env bash
# Checks release-version.sh. Run before changing it or release.yml: bash .github/scripts/test-release-version.sh
set -uo pipefail
script="$(dirname "$0")/release-version.sh"
fail=0

expect() { # tag, expected output with \n separators
  local got
  got="$(bash "$script" "$1" 2>/dev/null | tr '\n' ' ')"
  if [ "$got" != "$2 " ]; then echo "FAIL $1: got '$got' expected '$2 '"; fail=1; fi
}
reject() {
  if bash "$script" "$1" >/dev/null 2>&1; then echo "FAIL $1: should be rejected"; fail=1; fi
}

# Stable: every value is the old "${tag#v}".
expect v4.1.0    "version=4.1.0 numeric=4.1.0 deb=4.1.0 prerelease=false"
expect v10.20.30 "version=10.20.30 numeric=10.20.30 deb=10.20.30 prerelease=false"
for tag in v0.0.1 v4.1.0 v12.3.45; do
  [ "$(bash "$script" "$tag" | sed -n 's/^version=//p')" = "${tag#v}" ] || { echo "FAIL $tag: version differs from \${tag#v}"; fail=1; }
done

expect v4.1.1-rc.1     "version=4.1.1-rc.1 numeric=4.1.1 deb=4.1.1~rc.1 prerelease=true"
expect v4.2.0-beta.12  "version=4.2.0-beta.12 numeric=4.2.0 deb=4.2.0~beta.12 prerelease=true"
expect v5.0.0-alpha.1  "version=5.0.0-alpha.1 numeric=5.0.0 deb=5.0.0~alpha.1 prerelease=true"

for tag in v1.2 v1 v1.2.3.4 1.2.3 v1.2.3-foo v1.2.3-rc v1.2.3-rc. v1.2.3-rc.x v1.2.3-RC.1 v1.2.3-rc.1.2 v1.2.3- v1.2.3+meta "v1.2.3 " ""; do
  reject "$tag"
done

[ $fail = 0 ] && echo "release-version: all checks passed"
exit $fail
