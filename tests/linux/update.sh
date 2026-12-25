#!/usr/bin/env bash
# Updates the tar.gz and the installed Arch package from a feed on this machine, on a virtual X11 screen.
# Usage: update.sh <tinyhand program> <output folder> tar <the tar.gz>
#        update.sh <tinyhand program> <output folder> pacman <the Arch package>   (as root; changes the system)
KIND=$3
FILE=$(readlink -f "$4")
source "$(dirname "$0")/common.sh" "update-$KIND" "$1" "$2"

screen() { import -window root "$1"; }
FEED=$WORK/feed
mkdir "$FEED" "$WORK/new" "$WORK/bin"

# The "new" version is this one with one more file in it, so it is easy to tell apart.
if [ "$KIND" = tar ]; then
    tar -C "$WORK" -xzf "$FILE"
    TINYHAND=$WORK/tinyhand/tinyhand
    echo mine >"$WORK/tinyhand/my-notes.txt"
    tar -C "$WORK/new" -xzf "$FILE"
    echo yes >"$WORK/new/tinyhand/Assets/new-file"
    tar -C "$WORK/new" -czf "$FEED/update" tinyhand
    key=tar.gz
else
    (cd "$WORK/new" && bsdtar -xf "$FILE" && echo yes >usr/lib/tinyhand/Assets/new-file &&
        sed -i 's/^pkgver = .*/pkgver = 99.0.0-1/' .PKGINFO && rm -f .MTREE && bsdtar --zstd -cf "$FEED/update" .PKGINFO .BUILDINFO usr)
    key=pacman
fi
NEW=$(dirname "$TINYHAND")/Assets/new-file
offer() { # offer <sha256>
    jq -n --arg key $key --arg sha "$1" --argjson size "$(stat -c %s "$FEED/update")" \
        '{version: "99.0.0", ($key): {url: "update", sha256: $sha, size: $size}}' >"$FEED/packages.linux.json"
}
asks() { # stands in for the desktop's password question: asks <exit code, or nothing to agree>
    printf '#!/bin/sh\necho "$@" >>"%s"\n%s\n' "$WORK/asked" "${1:+exit $1}" >"$WORK/bin/pkexec"
    [ -n "${1:-}" ] || echo 'exec "$@"' >>"$WORK/bin/pkexec"
    chmod +x "$WORK/bin/pkexec"
}
logged() { [ "$(grep -c "$1" "$LOG")" -ge "${2:-1}" ]; }
press_restart() {
    xdotool windowfocus --sync "$(xdotool search --onlyvisible --name '^TinyHand update$' | tail -1)"
    xdotool key Return
}

exec {fd}<> <(:)
start xvfb Xvfb -displayfd $fd -screen 0 1280x800x24 -nolisten tcp -noreset
read -r -t 10 number <&$fd
export DISPLAY=:$number
start openbox openbox
start feed python3 -m http.server 18099 --bind 127.0.0.1 --directory "$FEED"
export TH_UPDATE_FEED=http://127.0.0.1:18099 PATH=$WORK/bin:$PATH no_proxy=127.0.0.1

echo "$NAME"
offer "$(printf '0%.0s' {1..64})"
start app "$TINYHAND" on
check "starts" status_is on || exit
"$TINYHAND" update
check "finds the new version" logged "update 99.0.0 found"
check "refuses a download that was changed" logged "doesn't match its checksum"
never "and doesn't install it" test -e "$NEW"

offer "$(sha256sum "$FEED/update" | cut -d' ' -f1)"
echo "  ...   waiting for the automatic check"
for _ in $(seq 250); do logged "update 99.0.0 downloaded" && break; sleep 0.1; done
check "downloads it without being asked" logged "update 99.0.0 downloaded"
sleep 0.5
shot ready
never "and waits before installing it" test -e "$NEW"

if [ "$KIND" = tar ]; then
    "$TINYHAND" quit
    check "quitting installs it" test -e "$NEW"
    check "nothing is left behind" test ! -e "$WORK/tinyhand/.update"
    check "other files in the folder stay" test -e "$WORK/tinyhand/my-notes.txt"
    rm "$NEW"
    start again "$TINYHAND" on
    check "still starts" status_is on
    "$TINYHAND" update
    check "downloads it again" logged "update 99.0.0 downloaded" 2
else
    asks 126
    press_restart
    check "asks for the password" test -e "$WORK/asked"
    never "closing the question installs nothing" test -e "$NEW"
    check "and TinyHand keeps running" status_is o
    asks 127
    press_restart
    check "says so when nothing can ask" logged "pacman ended with 127"
    sleep 0.5
    shot by-hand
    "$TINYHAND" update
    asks
fi
sleep 0.5
press_restart
for _ in $(seq 100); do test -e "$NEW" && break; sleep 0.1; done
check "Restart now installs it" test -e "$NEW"
check "and starts TinyHand again" logged " launch " $([ "$KIND" = tar ] && echo 3 || echo 2)
check "which works" status_is off
[ "$KIND" = tar ] || check "pacman knows the new version" grep -q 99.0.0 <(pacman -Q tinyhand)
never "no errors in the log" grep -E "crash|UI error|install failed|on exit failed" "$LOG"
