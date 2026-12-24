#!/bin/bash
# Opens the Tidy.app that was just built, walks through every button with pretend files and saves
# pictures to dist/screenshots. Fails if any check fails. The settings of the Tidy on this Mac are put back.
set -uo pipefail
cd "$(dirname "$0")/.."
OUT="$PWD/dist/screenshots"; rm -rf "$OUT"; mkdir -p "$OUT"
SAVED="$(mktemp)"; defaults export app.tidy.mac "$SAVED" 2>/dev/null && HAD=1 || HAD=0
dist/Tidy.app/Contents/MacOS/Tidy --screenshots "$OUT" --dmg "$PWD/dist/Tidy.dmg" > /dev/null 2> "$OUT/stderr.txt" &
PID=$!
for _ in $(seq 1 300); do kill -0 $PID 2>/dev/null || break; sleep 1; done
kill $PID 2>/dev/null && echo "The window check didn't finish in time."
wait $PID 2>/dev/null
defaults delete app.tidy.mac 2>/dev/null
[ $HAD = 1 ] && defaults import app.tidy.mac "$SAVED"
rm -f "$SAVED"
cat "$OUT/log.txt"
tail -20 "$OUT/stderr.txt"
grep -q "CHECKS: [0-9]* passed, 0 failed" "$OUT/log.txt"
