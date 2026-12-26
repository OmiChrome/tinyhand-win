#!/bin/bash
# Drives the real app on a Mac that may be changed freely (a GitHub runner): it allows TinyHand to control
# the mouse, moves the mouse, and updates a copy of the app from a feed on this machine.
# Usage: test.sh <TinyHand-mac.zip> <output folder for logs and screenshots>
set -u
zip=$(cd "$(dirname "$1")" && pwd)/$(basename "$1")
mkdir -p "$2"
out=$(cd "$2" && pwd)
work=$(cd "$(mktemp -d)" && pwd -P) # as TinyHand writes it in its log
id=io.github.omichrome.tinyhand
log=~/Library/Logs/TinyHand.log
app=$work/Applications/TinyHand.app
bin=$app/Contents/MacOS/TinyHand
passed=0
failed=0

check() { # check <what> <command...>: has to succeed within 6 seconds
    local what=$1
    shift
    for _ in $(seq 30); do
        if "$@" >/dev/null 2>&1; then
            echo "  ok    $what"
            passed=$((passed + 1))
            return
        fi
        sleep 0.2
    done
    echo "  FAIL  $what"
    failed=$((failed + 1))
    screencapture -x "$out/failed-$failed.png"
}
logged() { [ "$(grep -c "$1" "$log")" -ge "${2:-1}" ]; }
said() { grep -qE "$1" "$out/mouse.txt"; }
running() { pgrep -x TinyHand; }
stopped() { ! running; }
press() { osascript -e "tell application \"System Events\" to key code $1"; }
start() { open --env TH_UPDATE_FEED=http://127.0.0.1:18099 "$app"; }

finish() {
    pkill -x TinyHand
    kill "$server" 2>/dev/null
    cp "$log" "$out/"
    echo
    echo "$passed passed, $failed failed"
    if [ $failed -gt 0 ]; then
        cat "$out/mouse.txt"
        tail -40 "$log"
    fi
}
trap 'finish; exit $((failed > 0))' EXIT # a plain exit here would always report success

mkdir -p "$work/Applications" "$work/new" "$work/feed"
ditto -x -k "$zip" "$work/Applications"
rm -f "$log"
defaults write $id welcomeShown -bool true
sudo sqlite3 "/Library/Application Support/com.apple.TCC/TCC.db" \
    "INSERT OR REPLACE INTO access (service, client, client_type, auth_value, auth_reason, auth_version, indirect_object_identifier, flags)
     VALUES ('kTCCServiceAccessibility', '$id', 0, 2, 3, 1, 'UNUSED', 0);"

echo "Pictures"
"$bin" --render-test "$out/hands.png" >/dev/null
"$bin" --toolbar-test "$out/toolbar.png" --hint --ink >/dev/null
check "draws every hand" test -s "$out/hands.png"
check "draws the toolbar" test -s "$out/toolbar.png"
for page in general pointers appearance drawing sound about; do
    "$bin" --settings-test "$out/settings-$page.png" $page >/dev/null
done
check "opens the settings" test -s "$out/settings-about.png"

echo "Mouse"
open -W --stdout "$out/mouse.txt" "$app" --args --e2e-test
check "may handle clicks" said "tap installed: true"
check "a press holds the hand down" said "^pressed .*held=true"
check "dragging draws" said "^dragged .*drawing=true"
check "letting go ends the line" said "^released .*held=false .*drawing=false"
check "a click draws nothing" said "plain click added strokes: 0"
check "scrolling reaches the app" said "reached the app \(of 5\): [1-9]"
check "the toolbar picks a pointer" said "laser button: laser"
check "clicks don't reach the app" said "leaked to the catcher window: 0"
check "not even while TinyHand is busy" said "leaked during the stall: 0"
check "Esc turns it off" said "active after Esc: false"

echo "Shortcut"
start
sleep 3
osascript -e 'tell application "System Events" to key code 0 using {control down, option down}'
check "Control+Option+A turns it on" logged "activate trusted=true tapInstalled=true"
sleep 1
screencapture -x "$out/on.png"
press 53
osascript -e "quit app id \"$id\""
check "quits" stopped

echo "Updates"
ditto "$app" "$work/new/TinyHand.app"
touch "$work/new/TinyHand.app/Contents/Resources/new-file"
plutil -replace CFBundleShortVersionString -string 99.0.0 "$work/new/TinyHand.app/Contents/Info.plist"
codesign --force --sign - "$work/new/TinyHand.app"
ditto -c -k --keepParent "$work/new/TinyHand.app" "$work/feed/update.zip"
offer() { # offer <sha256>
    printf '{"version": "99.0.0", "zip": {"url": "update.zip", "sha256": "%s", "size": %s}}' \
        "$1" "$(stat -f %z "$work/feed/update.zip")" >"$work/feed/packages.macos.json"
}
python3 -m http.server 18099 --bind 127.0.0.1 --directory "$work/feed" >"$out/feed.log" 2>&1 &
server=$!
new=$app/Contents/Resources/new-file

offer "$(printf '0%.0s' {1..64})"
start
for _ in $(seq 60); do logged "update failed" && break; sleep 0.5; done
check "refuses a download that was changed" logged "doesn't match its checksum"
check "and doesn't install it" test ! -e "$new"
osascript -e "quit app id \"$id\""
check "quits" stopped

offer "$(shasum -a 256 "$work/feed/update.zip" | cut -d' ' -f1)"
start
for _ in $(seq 60); do logged "update 99.0.0 downloaded" && break; sleep 0.5; done
check "downloads an update by itself" logged "update 99.0.0 downloaded"
sleep 1
screencapture -x "$out/update.png"
check "and waits before installing it" test ! -e "$new"
osascript -e "quit app id \"$id\""
check "quitting without an answer installs it" test -e "$new"
check "the installed app is intact" codesign --verify --deep --strict "$app"

check "quits" stopped
rm -r "$app"
ditto -x -k "$zip" "$work/Applications"
start
for _ in $(seq 60); do logged "update 99.0.0 downloaded" 2 && break; sleep 0.5; done
launches=$(grep -c "launch $app" "$log")
check "asks to restart" osascript -e 'tell application "System Events" to click button "Restart Now" of window 1 of process "TinyHand"'
for _ in $(seq 50); do test -e "$new" && break; sleep 0.2; done
check "Restart Now installs it" test -e "$new"
check "and starts the new version" logged "launch $app" $((launches + 1))
check "which runs" running
sleep 2
screencapture -x "$out/restarted.png"
