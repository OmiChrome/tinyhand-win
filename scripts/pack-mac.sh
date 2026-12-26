#!/bin/bash
# Build TinyHand for the Mac (Apple silicon and Intel) into Releases/: a disk image to download, and the
# zip that installed copies update from.
#
#   ./scripts/pack-mac.sh            # version from VERSION
#   ./scripts/pack-mac.sh 1.2.3      # override
#
# There is no Apple developer account behind it, so it is signed "ad hoc": it runs, but macOS asks the
# first time.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${1:-$(tr -d '[:space:]' <VERSION)}
out=${OUTPUT_DIR:-Releases}
source=src/TinyHand.Mac
stage=$(mktemp -d)
trap 'rm -r "$stage"' EXIT
app=$stage/TinyHand.app
mkdir -p "$out" "$app/Contents/MacOS" "$app/Contents/Resources"

echo "Building TinyHand $version for the Mac..."
swift build --package-path $source -c release --arch arm64 --arch x86_64 -Xswiftc -Osize -Xlinker -dead_strip
cp $source/.build/apple/Products/Release/TinyHand "$app/Contents/MacOS/"
strip -rSTx "$app/Contents/MacOS/TinyHand"

cp assets/hand_*.png assets/sounds/tap_*.wav $source/Resources/* "$app/Contents/Resources/"
for icon in assets/tray_*.png; do
    cp "$icon" "$app/Contents/Resources/menubar_${icon#assets/tray_}"
done
cp LICENSE "$app/Contents/Resources/"
cat >"$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>TinyHand</string>
    <key>CFBundleDisplayName</key><string>TinyHand</string>
    <key>CFBundleIdentifier</key><string>io.github.omichrome.tinyhand</string>
    <key>CFBundleExecutable</key><string>TinyHand</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>CFBundleIconName</key><string>AppIcon</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$version</string>
    <key>CFBundleVersion</key><string>$version</string>
    <key>LSMinimumSystemVersion</key><string>13.0</string>
    <key>LSUIElement</key><true/>
    <key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
    <key>NSHumanReadableCopyright</key><string>© 2026 Kamran Ahmed and OmiChrome. MIT License.</string>
</dict>
</plist>
PLIST
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"

echo "Packing..."
rm -f "$out/TinyHand-mac.zip" "$out/TinyHand-mac.dmg"
ditto -c -k --keepParent "$app" "$out/TinyHand-mac.zip"
ln -s /Applications "$stage/Applications"
hdiutil create -quiet -volname TinyHand -srcfolder "$stage" -format ULMO "$out/TinyHand-mac.dmg"
ls -lh "$out"
