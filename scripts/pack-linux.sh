#!/usr/bin/env bash
# Build TinyHand for Linux and package it into Releases/: the AppImage with its update packages
# (Velopack), and a tar.gz, which the Arch package is made from (packaging/arch).
#
#   ./scripts/pack-linux.sh            # version from VERSION
#   ./scripts/pack-linux.sh 1.2.3      # override
#
# Put the previous release's full package in Releases/ first and Velopack also makes a small delta update.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${1:-$(tr -d '[:space:]' <VERSION)}
out=${OUTPUT_DIR:-Releases}
stage=$(mktemp -d)
app=$stage/tinyhand
trap 'rm -r "$stage"' EXIT
mkdir -p "$out"

echo "Building TinyHand $version for Linux..."
dotnet publish src/TinyHand.Linux -c Release -r linux-x64 -p:Version="$version" -o "$app"
find "$app" \( -name '*.dbg' -o -name '*.pdb' \) -delete

echo "Packing the AppImage..."
dotnet tool restore >/dev/null
dotnet vpk pack \
    --packId TinyHand \
    --packVersion "$version" \
    --packDir "$app" \
    --mainExe tinyhand \
    --packTitle TinyHand \
    --packAuthors OmiChrome \
    --categories Utility \
    --icon assets/AppIcon.png \
    --channel linux \
    --outputDir "$out"
mv "$out/TinyHand.AppImage" "$out/TinyHand-linux-x86_64.AppImage"

echo "Packing the tar.gz..."
cp LICENSE packaging/linux/tinyhand.desktop "$app/"
cp assets/AppIcon.png "$app/tinyhand.png"
echo tar.gz >"$app/package" # how this copy updates itself (PackageUpdate.cs)
tar -C "$stage" --owner=0 --group=0 -czf "$out/TinyHand-linux-x86_64.tar.gz" tinyhand
ls -lh "$out"
