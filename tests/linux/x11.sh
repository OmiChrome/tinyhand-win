#!/usr/bin/env bash
# Drives the real app on a virtual X11 screen.
# Usage: x11.sh <tinyhand program> [output folder] [plain]   ("plain" leaves out the compositor)
source "$(dirname "$0")/common.sh" "x11${3:+-$3}" "$1" "${2:-}"

screen() { import -window root "$1"; }
count() { grep -A3 "$1" "$OUT/xev.log" | grep -c "$2"; }
got_more_than() { [ "$(count "$1" "$2")" -gt "$3" ]; }
heard_something() { [ "$(tr -d '\0' <"$WORK/sound.raw" | wc -c)" -gt 2000 ]; }

exec {fd}<> <(:)
start xvfb Xvfb -displayfd $fd -screen 0 1280x800x24 -nolisten tcp -noreset
read -r -t 10 number <&$fd
export DISPLAY=:$number
start openbox openbox
for _ in $(seq 50); do xprop -root _NET_SUPPORTING_WM_CHECK | grep -q '#' && break; sleep 0.1; done
if [ "${3:-}" != plain ]; then
    # Without a graphics card, picom's own tracking of what changed leaves black blocks behind.
    start picom picom --backend xrender --config /dev/null --no-use-damage
fi
start pulseaudio pulseaudio --exit-idle-time=-1 --use-pid-file=no -n -L module-native-protocol-unix -L "module-null-sink sink_name=test"
xsetroot -solid "#406040"
start xev xev -geometry 400x300+100+100
XEV=$(timeout 10 xdotool search --sync --onlyvisible --name "Event Tester")
has_focus() { [ "$(xdotool getwindowfocus)" = "$XEV" ]; }
for _ in $(seq 10); do # Openbox may still be busy with the new window and take the focus back
    xdotool windowfocus "$XEV"
    sleep 0.3
    has_focus && break
done
xdotool mousemove 300 250

echo "$NAME"
start app "$TINYHAND" on
APP=$LAST
check "turns on" status_is "on overlay=x11 shortcuts=x11" || exit
xdotool mousemove 700 400
check "the hand is drawn" has_colour 120x120+690+390 12 "#c5aff0"
check "the toolbar shows at first" has_colour 200x40+440+740 4 "#1c1c1e"
shot hand

check "the app keeps the keyboard" has_focus

n=$(count ButtonPress "button 1")
xdotool mousemove 300 250 click 1
never "a click doesn't reach the app" got_more_than ButtonPress "button 1" "$n"
# Openbox moves windows with Alt+click, which TinyHand has to notice and use Ctrl instead.
xdotool keydown ctrl; sleep 0.2; xdotool click 1; sleep 0.1; xdotool keyup ctrl
check "a click with Ctrl held does" got_more_than ButtonPress "button 1" "$n"
xdotool click 5
check "the wheel reaches the app" got_more_than ButtonPress "button 5" 0
xdotool key b
check "typing reaches the app" got_more_than KeyPress "keysym 0x62, b" 0

start parec parec -d test.monitor --raw "$WORK/sound.raw"
for _ in $(seq 50); do [ -s "$WORK/sound.raw" ] && break; sleep 0.1; done
xdotool click 1
check "a tap makes a sound" heard_something

xdotool mousemove 600 200 mousedown 1
for x in $(seq 600 20 900); do xdotool mousemove "$x" 200; sleep 0.02; done
xdotool mouseup 1 mousemove 1000 400
sleep 1
check "a drag draws a line" has_colour 40x20+700+190 12 "#8754f2"
shot drawing
xdotool key ctrl+alt+x
check "Ctrl+Alt+X clears it" lacks_colour 200x20+650+190 12 "#8754f2"
kill -STOP "$APP"
xdotool mousemove 600 200 mousedown 1 mousemove 900 200 mouseup 1
kill -CONT "$APP"
check "so does one that is over before TinyHand gets to it" has_colour 40x20+700+190 12 "#8754f2"
xdotool key ctrl+alt+x
check "Ctrl+Alt+X clears that too" lacks_colour 200x20+650+190 12 "#8754f2"

# What was repainted bit by bit has to look the same as the whole picture drawn anew.
for x in $(seq 700 20 1240) 1180; do xdotool mousemove "$x" 420; sleep 0.02; done
sleep 1.5; shot moved
"$TINYHAND" off; sleep 0.2; "$TINYHAND" on; sleep 1.5
check "no traces are left when the hand moves" looks_like moved 400x800+880+0
xdotool mousemove 640 790; sleep 0.6; shot toolbar
xdotool mousemove 495 757; sleep 0.3; xdotool click 1
check "the toolbar picks another hand" saved pointerStyle glove
xdotool mousemove 830 757; sleep 0.2; xdotool click 1
check "the toolbar's x turns it off" status_is off
n=$(count ButtonPress "button 1")
xdotool mousemove 300 250 click 1
check "clicks are normal again" got_more_than ButtonPress "button 1" "$n"

xdotool key ctrl+alt+a
check "Ctrl+Alt+A turns it on" status_is on
xdotool key ctrl+alt+a
check "Ctrl+Alt+A turns it off" status_is off
"$TINYHAND" toggle
check "tinyhand toggle turns it on" status_is on
sleep 0.2
xdotool key Escape
check "Esc turns it off" status_is off
never "the app didn't get that Esc" got_more_than KeyPress "Escape" 0

settings_pages

"$TINYHAND" on
check "turns on for the crash test" status_is on
kill -9 "$APP"
sleep 0.3
n=$(count ButtonPress "button 1")
xdotool mousemove 300 250 click 1
check "clicks work after TinyHand is killed" got_more_than ButtonPress "button 1" "$n"
start app2 "$TINYHAND" on
check "starts again after being killed" status_is on
"$TINYHAND" quit
