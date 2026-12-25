# Shared by the Linux test scripts: an isolated home, checks that keep going, and a summary.
# Usage: source common.sh <name> <tinyhand program> [folder for logs and screenshots]
set -u
NAME=$1
TINYHAND=$(readlink -f "$2")
OUT=${3:-$(mktemp -d)}/$NAME
mkdir -p "$OUT"
OUT=$(readlink -f "$OUT")
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)

WORK=$(mktemp -d)
export HOME=$WORK XDG_CONFIG_HOME=$WORK/config XDG_DATA_HOME=$WORK/data XDG_CACHE_HOME=$WORK/cache XDG_RUNTIME_DIR=$WORK/run
mkdir -p "$WORK"/{config,data,cache,run}
chmod 700 "$XDG_RUNTIME_DIR"
unset DISPLAY WAYLAND_DISPLAY SWAYSOCK HYPRLAND_INSTANCE_SIGNATURE XDG_CURRENT_DESKTOP DBUS_SESSION_BUS_ADDRESS
export GALLIUM_DRIVER=llvmpipe LIBGL_ALWAYS_SOFTWARE=1 NO_AT_BRIDGE=1

LOG=$XDG_DATA_HOME/TinyHand.Data/TinyHand.log
SETTINGS=$XDG_CONFIG_HOME/TinyHand/settings.json
PIDS=()
PASSED=0
FAILED=()

start() { # start <log name> <command...>: in the background, stopped at the end
    local log=$1
    shift
    "$@" >"$OUT/$log.log" 2>&1 &
    LAST=$!
    PIDS+=("$LAST")
}

finish() {
    "$TINYHAND" quit >/dev/null 2>&1
    sleep 0.3
    for ((i = ${#PIDS[@]} - 1; i >= 0; i--)); do kill "${PIDS[i]}" 2>/dev/null; done
    cp "$LOG" "$SETTINGS" "$OUT/" 2>/dev/null
    echo
    echo "$NAME: $PASSED passed, ${#FAILED[@]} failed"
    for f in "${FAILED[@]}"; do echo "  failed: $f"; done
    [ ${#FAILED[@]} -eq 0 ] || { echo "--- TinyHand.log"; tail -40 "$OUT/TinyHand.log"; }
}
# "exit" alone would keep the status from before the trap: always success.
trap 'finish; exit $((${#FAILED[@]} > 0))' EXIT

check() { # check <what> <command...>: the command has to succeed within 4 seconds
    local what=$1
    shift
    for _ in $(seq 40); do
        if "$@" >/dev/null 2>&1; then
            echo "  ok    $what"
            PASSED=$((PASSED + 1))
            return 0
        fi
        sleep 0.1
    done
    echo "  FAIL  $what"
    FAILED+=("$what")
    shot "failed-$(tr -c 'a-zA-Z0-9\n' '-' <<<"$what")" 2>/dev/null
    return 1
}

never() { # never <what> <command...>: the command has to keep failing for half a second
    local what=$1
    shift
    for _ in $(seq 5); do
        if "$@" >/dev/null 2>&1; then
            echo "  FAIL  $what"
            FAILED+=("$what")
            return 1
        fi
        sleep 0.1
    done
    echo "  ok    $what"
    PASSED=$((PASSED + 1))
}

status_is() { [[ $("$TINYHAND" status) == "$1"* ]]; }
status_has() { [[ $("$TINYHAND" status) == *"$1"* ]]; }
saved() { [ "$(jq -r ".\"$1\"" "$SETTINGS")" = "$2" ]; }

# has_colour <WxH+X+Y> <tolerance %> <colour>: anywhere in that part of the screen
has_colour() {
    screen "$WORK/screen.png" &&
        [ "$(convert "$WORK/screen.png" -crop "$1" +repage -alpha off -fuzz "$2%" -fill black +opaque "$3" -fill white -opaque "$3" -format '%[fx:maxima>0.5]' info:)" = 1 ]
}
lacks_colour() { ! has_colour "$@"; }
# looks_like <earlier shot> <WxH+X+Y>: blurred, because the stick may rest half a pixel to the side
looks_like() {
    screen "$WORK/screen.png" &&
        [ "$(convert "$OUT/$1.png" "$WORK/screen.png" -alpha off -crop "$2" +repage -blur 0x3 -metric AE -fuzz 8% -compare -format '%[distortion]' info:)" = 0 ]
}
shot() { screen "$OUT/$1.png"; }

settings_pages() { # open every settings page and look for errors
    for page in general pointers appearance drawing sound about; do
        "$TINYHAND" settings $page
        sleep 0.8
        shot "settings-$page"
    done
    never "no errors in the log" grep -E "crash|UI error|overlay error|shortcuts: System|sound error|unhandled" "$LOG"
}
