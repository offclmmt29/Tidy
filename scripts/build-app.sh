#!/bin/bash
# Builds Tidy.app (for both Apple-chip and Intel Macs) and packs it into Tidy.dmg.
# Runs on GitHub's Mac computers; nobody needs Xcode on their own Mac.
set -euo pipefail
VERSION="${1:-0.0.0}"
BUILD="${2:-1}"
cd "$(dirname "$0")/.."

swift build -c release --arch arm64 --arch x86_64 --product Tidy
BIN="$(swift build -c release --arch arm64 --arch x86_64 --show-bin-path)/Tidy"

rm -rf dist && mkdir -p dist/Tidy.app/Contents/MacOS dist/Tidy.app/Contents/Resources
cp "$BIN" dist/Tidy.app/Contents/MacOS/Tidy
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
