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

# many calterms changing the accounts at once must not undo each other's changes
dir=$HOME/.config/calterm
if [ -e "$dir/accounts.json" ]; then echo "Skipped the accounts check: this computer has accounts."; exit; fi
mkdir -p "$dir"
{
  printf '['
  for i in 0 1 2 3 4 5 6 7 8 9; do
    [ $i = 0 ] || printf ','
    printf '{"provider":"outlook","email":"u%s@test.invalid","calendars":[]}' $i
  done
  printf ']'
} >"$dir/accounts.json"
for i in 1 2 3 4 5 6 7 8 9; do "$1" account remove "u$i@test.invalid" & done
wait
left=$("$1" account list)
rm "$dir/accounts.json"
echo "left: $left"
test "$(echo "$left" | wc -l)" -eq 1
