#!/bin/bash
# Builds Tidy.app (for both Apple-chip and Intel Macs) and packs it into Tidy.dmg.
# Runs on GitHub's Mac computers, or on any Mac with Apple's free Command Line Tools.
set -euo pipefail
VERSION="${1:-0.0.0}"
BUILD="${2:-1}"
cd "$(dirname "$0")/.."

# One build per chip, joined afterwards: building both at once needs the full Xcode.
PARTS=()
for CHIP in arm64 x86_64; do
  FLAGS=(-c release --triple "$CHIP-apple-macosx13.0" --scratch-path ".build/$CHIP" --product Tidy)
  swift build "${FLAGS[@]}"
  PARTS+=("$(swift build "${FLAGS[@]}" --show-bin-path)/Tidy")
done

rm -rf dist && mkdir -p dist/Tidy.app/Contents/MacOS dist/Tidy.app/Contents/Resources
lipo -create "${PARTS[@]}" -output dist/Tidy.app/Contents/MacOS/Tidy
sed -e "s/__VERSION__/$VERSION/" -e "s/__BUILD__/$BUILD/" Resources/Info.plist > dist/Tidy.app/Contents/Info.plist
iconutil -c icns Resources/AppIcon.iconset -o dist/Tidy.app/Contents/Resources/AppIcon.icns
cp Resources/CHANGELOG.txt dist/Tidy.app/Contents/Resources/CHANGELOG.txt
printf 'APPL????' > dist/Tidy.app/Contents/PkgInfo

# Free "ad-hoc" signature (no paid Apple account). macOS asks once before the first open.
codesign --force --deep --sign - dist/Tidy.app
codesign --verify --verbose dist/Tidy.app
lipo -info dist/Tidy.app/Contents/MacOS/Tidy

mkdir -p dist/dmg
cp -R dist/Tidy.app dist/dmg/
ln -s /Applications dist/dmg/Applications
hdiutil create -volname "Tidy" -srcfolder dist/dmg -ov -format UDZO dist/Tidy.dmg
rm -rf dist/dmg
echo "Built dist/Tidy.dmg (version $VERSION)"
