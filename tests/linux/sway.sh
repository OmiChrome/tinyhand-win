#!/usr/bin/env bash
# Drives the real app in Sway, on a virtual Wayland screen.
# Usage: sway.sh <tinyhand program> [output folder] [exclusive]
#   "exclusive" hides Sway from TinyHand, so that it behaves as on a desktop without key bindings for apps.
source "$(dirname "$0")/common.sh" "sway${3:+-$3}" "$1" "${2:-}"

screen() { grim "$1"; }
input() { printf '%s\n' "$@" >&"$INPUT"; }
clicks() { grep -c 'button: 272 (left), state: 1 (pressed)' "$OUT/wev.log"; }
clicks_over() { [ "$(clicks)" -gt "$1" ]; }
typed() { grep "key: $1; state: 1 (pressed)" "$OUT/wev.log" >/dev/null; } # X11 key code

cat >"$WORK/sway.conf" <<'S'
output * resolution 1280x800 position 0,0
output * background #406040 solid_color
seat * hide_cursor 0
default_border none
for_window [app_id="wev"] floating enable, resize set 400 300, move absolute position 100 100
for_window [app_id="tinyhand"] floating enable
bar {
    position bottom
    height 30
    status_command while true; do echo test; sleep 60; done
    colors {
        background #303090
    }
}
S
export WLR_BACKENDS=headless WLR_LIBINPUT_NO_DEVICES=1 WLR_RENDERER=pixman XDG_CURRENT_DESKTOP=sway
eval "$(dbus-launch --sh-syntax)"
PIDS+=("$DBUS_SESSION_BUS_PID")
start sway sway -c "$WORK/sway.conf"
for _ in $(seq 50); do
    SWAYSOCK=$(ls "$XDG_RUNTIME_DIR"/sway-ipc.*.sock 2>/dev/null) && break
    sleep 0.1
done
export SWAYSOCK
WAYLAND_DISPLAY=$(basename "$(ls "$XDG_RUNTIME_DIR"/wayland-? | head -1)")
export WAYLAND_DISPLAY
swaymsg exec "echo \$DISPLAY >$WORK/display" >/dev/null
for _ in $(seq 50); do [ -s "$WORK/display" ] && break; sleep 0.1; done
DISPLAY=$(cat "$WORK/display")
export DISPLAY
mkfifo "$WORK/input"
exec {INPUT}<>"$WORK/input"
start fakeinput bash -c "exec python3 '$HERE/fakeinput.py' 1280 800 <'$WORK/input'"
sleep 0.5
start wev stdbuf -oL wev
sleep 1
input "move 300 250"

echo "$NAME"
if [ "${3:-}" = exclusive ]; then
    KEYS="none"
    start app env -u SWAYSOCK "$TINYHAND" on
else
    KEYS="sway"
    start app "$TINYHAND" on
fi
APP=$LAST
check "turns on" status_is "on overlay=wayland shortcuts=$KEYS" || exit
input "move 700 400"
check "the hand is drawn" has_colour 120x120+690+390 12 "#c5aff0"
check "the toolbar shows at first" has_colour 200x40+440+710 4 "#1c1c1e"
shot hand
check "finds the panel" grep -q "panels leave 1280x770+0+0" "$LOG"

n=$(clicks)
input "move 300 250" "click"
never "a click doesn't reach the app" clicks_over "$n"
input "press alt" "sleep 0.3" "click" "sleep 0.1" "wheel 1" "sleep 0.1" "release alt"
check "a click with Alt held does" clicks_over "$n"
check "so does the wheel" grep -q "axis: 0 (vertical)" "$OUT/wev.log"
sleep 0.3
n=$(clicks)
input "move 305 255" "sleep 0.1" "click"
never "and not after Alt is let go" clicks_over "$n"
if [ "$KEYS" = sway ]; then
    input "key b"
    check "typing reaches the app" typed 56
fi

input "move 600 200" "down"
for x in $(seq 600 20 900); do input "move $x 200" "sleep 0.02"; done
input "up" "move 1000 400" "sleep 1"
check "a drag draws a line" has_colour 40x20+700+190 12 "#8754f2"
shot drawing
input "key ctrl alt x"
check "Ctrl+Alt+X clears it" lacks_colour 200x20+650+190 12 "#8754f2"

# What was repainted bit by bit has to look the same as the whole picture drawn anew.
for x in $(seq 700 20 1240) 1180; do input "move $x 420" "sleep 0.02"; done
sleep 2; shot moved
"$TINYHAND" off; sleep 0.2; "$TINYHAND" on; sleep 0.3
input "move 1181 420" "move 1180 420"; sleep 1.5
check "no traces are left when the hand moves" looks_like moved 400x800+880+0
input "move 640 760" "sleep 0.8"
shot toolbar
input "move 495 727" "sleep 0.3" "click"
check "the toolbar picks another hand" saved pointerStyle glove
input "move 830 727" "sleep 0.3" "click"
check "the toolbar's x turns it off" status_is off
n=$(clicks)
input "move 300 250" "sleep 0.1" "click"
check "clicks are normal again" clicks_over "$n"

if [ "$KEYS" = sway ]; then
    input "key ctrl alt a"
    check "Ctrl+Alt+A turns it on" status_is on
    input "key ctrl alt a"
    check "Ctrl+Alt+A turns it off" status_is off
    swaymsg reload >/dev/null
    sleep 0.5
    input "key ctrl alt a"
    check "Ctrl+Alt+A works after Sway reloads" status_is on
else
    "$TINYHAND" toggle
    check "tinyhand toggle turns it on" status_is on
    sleep 0.3
    input "key ctrl alt a"
    check "Ctrl+Alt+A turns it off" status_is off
    "$TINYHAND" toggle
    check "tinyhand toggle turns it on again" status_is on
fi
sleep 0.3
input "key esc"
check "Esc turns it off" status_is off
never "the app didn't get that Esc" typed 9

settings_pages

"$TINYHAND" on
check "turns on for the crash test" status_is on
kill -9 "$APP"
sleep 0.3
n=$(clicks)
input "move 300 250" "sleep 0.1" "click"
check "clicks work after TinyHand is killed" clicks_over "$n"
