#!/bin/bash
# Builds dist/Snaphint.app (Intel + Apple Silicon) and dist/Snaphint-mac-<version>.dmg.
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION=$(tr -d '[:space:]' < VERSION)
# Assembled and signed outside the project: Finder and iCloud tag files in Documents, and codesign refuses those tags.
STAGE=$(mktemp -d)
trap 'rm -rf "$STAGE"' EXIT
APP="$STAGE/Snaphint.app"
ID=io.github.denshysh.snaphint

swift build -c release --arch arm64 --arch x86_64
BIN=$(swift build -c release --arch arm64 --arch x86_64 --show-bin-path)

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN/Snaphint" "$APP/Contents/MacOS/"
cp Resources/AppIcon.icns "$APP/Contents/Resources/"
cp Resources/Info.plist "$APP/Contents/"
plutil -replace CFBundleShortVersionString -string "$VERSION" "$APP/Contents/Info.plist"
plutil -replace CFBundleVersion -string "$VERSION" "$APP/Contents/Info.plist"

xattr -cr "$APP"

# Ad-hoc signature (no Apple developer account). By default macOS ties the Screen Recording permission
# to the exact build and forgets it after every update; this requirement ties it to the app ID instead.
# Trade-off: another app claiming the same ID would match too. Drop -r once there is a real certificate.
codesign --force --sign - --identifier "$ID" -r="designated => identifier \"$ID\"" "$APP"
codesign --verify --strict "$APP"

# Disk image: the app, a shortcut to Applications to drag it to, and how to open it the first time.
mkdir "$STAGE/dmg"
ditto "$APP" "$STAGE/dmg/Snaphint.app"
ln -s /Applications "$STAGE/dmg/Applications"
cp Resources/first-start.txt "$STAGE/dmg/Перший запуск - First start.txt"
DMG="dist/Snaphint-mac-$VERSION.dmg"
mkdir -p dist
rm -rf "$DMG" dist/Snaphint.app
hdiutil create -quiet -volname "Snaphint $VERSION" -srcfolder "$STAGE/dmg" -fs HFS+ -format UDZO "$DMG"
hdiutil verify -quiet "$DMG"
ditto "$APP" dist/Snaphint.app
echo "$DMG"
