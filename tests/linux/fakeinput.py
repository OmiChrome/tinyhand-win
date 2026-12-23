#!/usr/bin/env python3
"""A virtual mouse and keyboard for the Wayland tests (wlroots' protocols or KWin's, no dependencies).

Reads commands from standard input, one per line:
  move X Y | down [button] | up [button] | click [button] | wheel N | key NAME... (a chord) |
  press NAME | release NAME | sleep SECONDS | quit
"""
import array
import os
import socket
import struct
import sys
import tempfile
import time

WIDTH, HEIGHT = int(sys.argv[1]), int(sys.argv[2])
BUTTONS = {"left": 0x110, "right": 0x111, "middle": 0x112}
KEYS = {"esc": 1, "ctrl": 29, "shift": 42, "alt": 56, "super": 125, "space": 57, "enter": 28}
for start, row in ((2, "1234567890"), (16, "qwertyuiop"), (30, "asdfghjkl"), (44, "zxcvbnm")):
    KEYS.update({c: start + i for i, c in enumerate(row)})
MODS = {"shift": 1, "ctrl": 4, "alt": 8, "super": 64}
KEYMAP = b"""xkb_keymap {
  xkb_keycodes { include "evdev+aliases(qwerty)" };
  xkb_types { include "complete" };
  xkb_compat { include "complete" };
  xkb_symbols { include "pc+us+inet(evdev)" };
};\0"""

path = os.path.join(os.environ["XDG_RUNTIME_DIR"], os.environ["WAYLAND_DISPLAY"])
sock = socket.socket(socket.AF_UNIX)
sock.connect(path)
last_id = 1


def new():
    global last_id
    last_id += 1
    return last_id


def text(s):
    b = s.encode() + b"\0"
    return struct.pack("I", len(b)) + b + b"\0" * (-len(b) % 4)


def send(obj, op, body=b"", fd=None):
    message = struct.pack("II", obj, (8 + len(body)) << 16 | op) + body
    extra = [(socket.SOL_SOCKET, socket.SCM_RIGHTS, array.array("i", [fd]))] if fd is not None else []
    sock.sendmsg([message], extra)


def receive(until):
    data = b""
    while True:
        data += sock.recv(65536)
        while len(data) >= 8:
            obj, word = struct.unpack("II", data[:8])
            if len(data) < word >> 16:
                break
            body, data = data[8 : word >> 16], data[word >> 16 :]
            if obj == 1 and word & 0xFFFF == 0:
                sys.exit(f"protocol error: {body}")
            if until(obj, word & 0xFFFF, body):
                return


registry, sync = new(), new()
send(1, 1, struct.pack("I", registry))
send(1, 0, struct.pack("I", sync))
names = {}


def collect(obj, op, body):
    if obj == registry and op == 0:
        name, n = struct.unpack("II", body[:8])
        names[body[8 : 8 + n - 1].decode()] = name
    return obj == sync


receive(collect)


def bind(interface, version=1):
    i = new()
    send(registry, 0, struct.pack("I", names[interface]) + text(interface) + struct.pack("II", version, i))
    return i


KWIN = "org_kde_kwin_fake_input" in names
if KWIN:
    fake = bind("org_kde_kwin_fake_input", 4)
    send(fake, 0, text("TinyHand tests") + text("testing"))
else:
    seat = bind("wl_seat")
    pointers, keyboards = bind("zwlr_virtual_pointer_manager_v1"), bind("zwp_virtual_keyboard_manager_v1")
    pointer = new()
    send(pointers, 0, struct.pack("II", seat, pointer))
    keyboard = new()
    send(keyboards, 0, struct.pack("II", seat, keyboard))
    with tempfile.TemporaryFile() as f:
        f.write(KEYMAP)
        f.flush()
        send(keyboard, 0, struct.pack("II", 1, len(KEYMAP)), f.fileno())
sync = new()
send(1, 0, struct.pack("I", sync))
receive(lambda obj, op, body: obj == sync)
print("ready", flush=True)
held = 0


def now():
    return int(time.monotonic() * 1000) & 0xFFFFFFFF


def frame():
    send(pointer, 4)


def move(x, y):
    if KWIN:
        send(fake, 9, struct.pack("ii", x * 256, y * 256))
    else:
        send(pointer, 1, struct.pack("IIIII", now(), x, y, WIDTH, HEIGHT))
        frame()


def button(name, down):
    if KWIN:
        send(fake, 2, struct.pack("II", BUTTONS[name], down))
    else:
        send(pointer, 2, struct.pack("III", now(), BUTTONS[name], down))
        frame()


def wheel(steps):
    if KWIN:
        send(fake, 3, struct.pack("Ii", 0, steps * 15 * 256))
    else:
        send(pointer, 3, struct.pack("IIi", now(), 0, steps * 15 * 256))
        frame()


def key(name, down):
    global held
    if KWIN:
        send(fake, 10, struct.pack("II", KEYS[name], down))
        return
    send(keyboard, 1, struct.pack("III", now(), KEYS[name], down))
    if name in MODS:
        held = held | MODS[name] if down else held & ~MODS[name]
        send(keyboard, 2, struct.pack("IIII", held, 0, 0, 0))


for line in sys.stdin:
    word, *rest = line.split() or [""]
    if word == "move":
        move(int(rest[0]), int(rest[1]))
    elif word in ("down", "up"):
        button(rest[0] if rest else "left", word == "down")
    elif word == "click":
        button(rest[0] if rest else "left", 1)
        time.sleep(0.03)
        button(rest[0] if rest else "left", 0)
    elif word == "wheel":
        wheel(int(rest[0]))
    elif word in ("press", "release"):
        key(rest[0], word == "press")
    elif word == "key":
        for k in rest:
            key(k, 1)
        time.sleep(0.02)
        for k in reversed(rest):
            key(k, 0)
    elif word == "sleep":
        time.sleep(float(rest[0]))
    elif word == "quit":
        break
