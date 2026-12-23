#!/bin/sh
# Checks an installed calterm: check.sh PATH. On a release, TAG is its tag.
set -eu
"$1" --demo event list
"$1" --selftest
result=$("$1" --selftest | tail -1 | tr -d '\r')
version=$("$1" --version | tr -d '\r')
if [ -n "${TAG:-}" ]; then
  test "$result" = "selftest ok, built-in Google client, built-in Outlook client"
  test "$version" = "calterm ${TAG#v}"
fi
