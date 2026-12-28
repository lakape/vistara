#!/bin/sh
# Plants one leak at a time in an empty repository. scripts/privacy must find it without repeating it.
set -eu
script=$(cd "$(dirname "$0")/.." && pwd)/scripts/privacy
dir=$(mktemp -d)
trap 'rm -rf "$dir"' EXIT
cd "$dir"
git init -q
git config core.autocrlf false
export VISTARA_BLOCKLIST="$dir/.git/blocklist"
printf '\\bgrandma\\b\r\n\r\n' >"$VISTARA_BLOCKLIST"
failed=0

fail() {
  echo "FAIL $1" >&2
  failed=1
}

# leak <name> <file> <text>
leak() {
  mkdir -p "$(dirname "$2")"
  printf '%s' "$3" >"$2"
  git add -A
  if sh "$script" 2>.git/out; then fail "$1: not found"; fi
  grep -qF "$2" .git/out || fail "$1: place missing"
  if [ -n "$3" ] && grep -qF -- "$3" .git/out; then fail "$1: text repeated"; fi
  git rm -rqf .
}

# clean <name> <file> <text>
clean() {
  mkdir -p "$(dirname "$2")"
  printf '%s' "$3" >"$2"
  git add -A
  sh "$script" 2>.git/out || fail "$1: false alarm"
  git rm -rqf .
}

# Split in two, so that this file does not trip the check itself.
at=@
home=/home
users=Users

leak "email address" a.txt "jane${at}mailbox.org"
leak "email beside an allowed one" a.txt "x${at}example.com jane${at}mailbox.org"
leak "Linux home" a.txt "$home/jane/room"
leak "macOS home" a.txt "/$users/jane/room"
leak "Windows home" a.cs "C:\\$users\\jane\\room"
leak "Windows home, escaped" a.json "C:\\\\$users\\\\jane\\\\room"
leak "private key" a.pem "-----BEGIN OPENSSH ""PRIVATE KEY-----"
leak "Apple team" a.pbxproj "DEVELOPMENT_TEAM"" = AB12CD34EF;"
leak "Unity account" a.asset "  organizationId"": jane-studio"
leak "blocklist, any case" a.txt "Grandma"
leak "blocklist in a file name" "grandma room.txt" ""
leak "photo with Exif" a.JPG "$(printf '\377\330\377\341Exif')"
leak "photo with XMP" a.png "$(printf '\211PNG\001<x:xmpmeta')"
leak "real scan" scans/a.usdz "points"
leak "floor plan" "docs/my plan.PDF" "drawing"

clean "noreply, example and image scale" a.txt "1+a${at}users.noreply.github.com b${at}example.com icon${at}2x.png git${at}github.com"
clean "pinned action" a.yml "uses: actions/checkout${at}3d3c42e5aac5ba805825da76410c181273ba90b1"
clean "CI home" a.txt "$home/runner/work"
clean "Unity project without an account" a.asset "  cloudProjectId"": "
clean "part of a longer word" a.txt "grandmaster"
clean "photo without metadata" a.jpg "$(printf '\377\330\377\333')"
clean "invented scan" fixtures/invented/a.ply "points"

printf 'room: fix\n\nThanks jane%smailbox.org\n' "$at" >.git/message
if sh "$script" .git/message 2>/dev/null; then fail "commit message: not found"; fi
printf 'room: fix the door swing\n' >.git/message
sh "$script" .git/message || fail "commit message: false alarm"

[ "$failed" = 0 ] && echo "privacy: 24 cases passed"
exit "$failed"
