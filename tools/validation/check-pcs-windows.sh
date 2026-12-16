#!/bin/sh
# Run only the generated examples on a private X server, without a window manager.
set -eu
cd "$(dirname "$0")/../.."
unset WAYLAND_DISPLAY
export XDG_SESSION_TYPE=x11 LIBGL_ALWAYS_SOFTWARE=1
exec xvfb-run -a -s '-screen 0 1600x1000x24' python3 - "$@" <<'PY'
import ctypes as c
from hashlib import sha256
from pathlib import Path
import os
import subprocess
import sys
import tempfile
import time

from PIL import ImageGrab


# Xvfb has no manager to forward an EWMH close request. Use the client protocol.
class ClientMessage(c.Structure):
    _fields_ = [
        ("type", c.c_int), ("serial", c.c_ulong), ("send_event", c.c_int),
        ("display", c.c_void_p), ("window", c.c_ulong), ("message_type", c.c_ulong),
        ("format", c.c_int), ("data", c.c_long * 5), ("padding", c.c_long * 15)
    ]


x = c.CDLL("libX11.so.6")
x.XOpenDisplay.restype = c.c_void_p
x.XInternAtom.restype = c.c_ulong
display = c.c_void_p(x.XOpenDisplay(None))
if not display:
    raise RuntimeError("Xvfb is unavailable")


def close(window):
    message = ClientMessage(type=33, display=display, window=window, format=32,
                            message_type=x.XInternAtom(display, b"WM_PROTOCOLS", 0))
    message.data[0] = x.XInternAtom(display, b"WM_DELETE_WINDOW", 0)
    if not x.XSendEvent(display, c.c_ulong(window), 0, 0, c.byref(message)):
        raise RuntimeError("Could not request window close")
    x.XSync(display, 0)


def fingerprint(path):
    return sha256(path.read_bytes()).digest(), path.stat().st_mtime_ns


output = Path("build/validation")
for name, extension, size in [("Studio", ".atevis", (1576, 936)), ("Runner", "-v1.atepkg", (1080, 680))]:
    source = output / "pcs" / ("PCS-Simulation" + extension)
    exe = f"build/managed/bin/Ate.{name}/debug/Ate.{name}"
    before = fingerprint(source)
    with tempfile.TemporaryDirectory(dir=output) as folder:
        app = subprocess.Popen([exe, "--data-root", folder, source])
        try:
            window = int(subprocess.check_output(
                ["xdotool", "search", "--sync", "--onlyvisible", "--name", "^ATE.NET " + name], timeout=30))
            deadline = time.monotonic() + 20
            while time.monotonic() < deadline and app.poll() is None:
                frame = ImageGrab.grab(xdisplay=os.environ["DISPLAY"])
                if frame.getbbox() and frame.getcolors(128) is None:
                    break
                time.sleep(.1)
            else:
                raise RuntimeError(name + " did not paint")
            frame = frame.crop(frame.getbbox())
            if frame.size != size:
                raise RuntimeError(f"{name} expected {size}, got {frame.size}")
            if "--capture" in sys.argv:
                frame.save(output / f"pcs-x11-{name.lower()}.png")
            close(window)
            if app.wait(timeout=15) != 0 or fingerprint(source) != before:
                raise RuntimeError(name + " failed to exit cleanly or changed the sample")
            files = {p.name for p in Path(folder).rglob("*") if p.is_file()}
            expected = {"recent.txt", "workspace.json"} if name == "Studio" else set()
            if files != expected:
                raise RuntimeError(f"{name} unexpected startup or shutdown files {files}")
            print(f"{name} {size} rendered, closed and left the input unchanged")
        finally:
            if app.poll() is None:
                app.kill()
                app.wait()
x.XCloseDisplay(display)
PY
