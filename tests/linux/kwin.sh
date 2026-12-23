#!/usr/bin/env bash
# Drives the real app in KDE's window manager, on a virtual Wayland screen.
# Usage: kwin.sh <tinyhand program> [output folder]
source "$(dirname "$0")/common.sh" kwin "$1" "${2:-}"

screen() { false; } # KWin gives screenshots only to its own programs, so this looks at behaviour alone
input() { printf '%s\n' "$@" >&"$INPUT"; }
clicks() { grep -c 'button: 272 (left), state: 1 (pressed)' "$OUT/wev.log"; }
clicks_over() { [ "$(clicks)" -gt "$1" ]; }
typed() { grep "key: $1; state: 1 (pressed)" "$OUT/wev.log" >/dev/null; } # X11 key code

export XDG_CURRENT_DESKTOP=KDE KDE_FULL_SESSION=true KWIN_WAYLAND_NO_PERMISSION_CHECKS=1 LIBGL_ALWAYS_SOFTWARE=1
unset DISPLAY WAYLAND_DISPLAY
eval "$(dbus-launch --sh-syntax)"
PIDS+=("$DBUS_SESSION_BUS_PID")
printf '[Windows]\nPlacement=Centered\n' >"$XDG_CONFIG_HOME/kwinrc"
cp "$(command -v kwin_wayland)" "$WORK/kwin_wayland" # a copy lacks the file capability that containers refuse
start kwin "$WORK/kwin_wayland" --virtual --width 1280 --height 800 --no-lockscreen --socket wayland-test
for _ in $(seq 100); do
    [ -S "$XDG_RUNTIME_DIR/wayland-test" ] && break
    sleep 0.1
done
export WAYLAND_DISPLAY=wayland-test
sleep 2


mkfifo "$WORK/input"
exec {INPUT}<>"$WORK/input"
start fakeinput bash -c "exec python3 '$HERE/fakeinput.py' 1280 800 <'$WORK/input'"
start wev stdbuf -oL wev
sleep 1.5
input "move 640 400" "click"
check "the test window gets clicks" clicks_over 0 || exit

echo "$NAME"
start app "$TINYHAND" on
APP=$LAST
check "turns on" status_is "on overlay=wayland" || exit
"$TINYHAND" status
sleep 0.5
n=$(clicks)
input "move 645 405" "click"
never "a click doesn't reach the app" clicks_over "$n"
input "press alt" "sleep 0.5" "click" "sleep 0.1" "release alt"
check "a click with Alt held does" clicks_over "$n"
sleep 0.3
n=$(clicks)
input "click"
never "and not after Alt is let go" clicks_over "$n"
input "key esc"
check "Esc turns it off" status_is off
never "the app didn't get that Esc" typed 9
input "key ctrl alt a"
check "Ctrl+Alt+A turns it on" status_is on
input "key ctrl alt a"
check "Ctrl+Alt+A turns it off" status_is off
n=$(clicks)
input "click"
check "clicks are normal again" clicks_over "$n"
input "key esc"
check "so is Esc" typed 9
"$TINYHAND" on
check "turns on for the crash test" status_is on
kill -9 "$APP"
sleep 0.3
n=$(clicks)
input "move 640 400" "sleep 0.1" "click"
check "clicks work after TinyHand is killed" clicks_over "$n"
