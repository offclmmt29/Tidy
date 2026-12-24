#!/bin/bash
# Makes an older copy of the Tidy.app that was just built and lets it update itself: download, check,
# replace itself, close and reopen. Usage: check-update.sh <version> [Tidy.dmg]
# With a Tidy.dmg, GitHub is pretend and serves that file. Without one, it's the real GitHub.
set -uo pipefail
cd "$(dirname "$0")/.."
V="$1"; DMG="${2:-}"
WORK="$(mktemp -d)"; DIR="$WORK/app"; LOG="$WORK/update.log"
mkdir -p "$DIR" && ditto dist/Tidy.app "$DIR/Tidy.app"
plutil -replace CFBundleShortVersionString -string 1.0.0 "$DIR/Tidy.app/Contents/Info.plist"
codesign --force --deep --sign - "$DIR/Tidy.app"
if [ -n "$DMG" ]; then set -- --dmg "$DMG" "$V"; else set --; fi
"$DIR/Tidy.app/Contents/MacOS/Tidy" --updatetest "$LOG" "$@"
for _ in $(seq 1 40); do grep -q REOPENED "$LOG" && break; sleep 1; done
cat "$LOG"
pkill -f "$DIR/Tidy.app"
codesign --verify --deep --strict "$DIR/Tidy.app" && grep -q "REOPENED version=$V windows=1 folder=Tidy.app$" "$LOG"
OK=$?
rm -rf "$WORK"
exit $OK
