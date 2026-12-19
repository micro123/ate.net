"""Verify trusted host archives, script workers and the local headless service without a display."""
import argparse
import json
import os
from pathlib import Path
import platform
from runpy import run_path
import subprocess
import tempfile

HERE = Path(__file__).resolve().parents[1]
deploy = run_path(str(HERE / "deploy.py"))


def reject(call):
    try:
        call()
    except (ValueError, KeyError):
        return
    raise AssertionError("invalid host accepted")


def check_worker(exe, env):
    # Exercise the installed executable with no sibling hosts or native search overrides.
    message = json.dumps({"Action": "scalar", "Value": 2.5, "Expression": "input * 2"}) + "\n"
    result = subprocess.run([exe, "--script-worker"], cwd=exe.parent, env=env,
                            input=message, capture_output=True, encoding="utf-8", timeout=12, check=True)
    reply = json.loads(result.stdout)
    if reply.get("Error") or reply.get("Value") != 5:
        raise AssertionError(f"{exe.name} standalone script response: {reply}")


def check(archive, root):
    data, meta = deploy["read_archive"](archive)
    rid, app = meta["rid"], meta["app"]
    assert meta["format"] == deploy["PORTABLE"]
    exe = deploy["install"](root / (app + "-" + rid), archive)
    assert exe.name == meta["entry"]
    reject(lambda: deploy["verify"]({**data, "Ate.Checks.dll": b"extra"}))
    reject(lambda: deploy["verify"]({**data, exe.name: b"wrong machine"}))
    local = {"AMD64": "x64", "x86_64": "x64", "arm64": "arm64", "aarch64": "arm64"}.get(platform.machine())
    native = rid == (("win-" if os.name == "nt" else "linux-") + str(local))
    env = {k: v for k, v in os.environ.items() if k not in {"DISPLAY", "WAYLAND_DISPLAY", "SIMPLESHARP_NATIVE_DIR"}}
    if native:
        check_worker(exe, env)
        print(app, rid, "standalone script worker passed")
    if "Ate.DeviceRuntime.dll" in data:
        for required in ("Ate.DeviceRuntime.dll", "Ate.Power.dll", "SimpleSharp.TestEngine.Communication.dll"):
            reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != required}))
    if app != deploy["HEADLESS"]:
        reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != "Ate.Controls.dll"}))
        if rid == "win-x64":
            runtime = {name: body for name, body in data.items() if name != deploy["MANIFEST"]}
            def check_windows(items):
                deploy["host_checklist"](items, app, meta["version"], rid)
            check_windows(runtime)
            reject(lambda: check_windows({**runtime, "z.dll": data[exe.name], "zlib1.dll": data[exe.name]}))
            reject(lambda: check_windows({k: v for k, v in runtime.items() if k not in {"z.dll", "zlib1.dll"}}))
        print(app, rid, "desktop manifest passed")
        return
    reject(lambda: deploy["verify"]({**data, "SimpleSharp.Gui.dll": b"unwanted"}))
    reject(lambda: deploy["verify"]({**data, "libsimple_sharp_native.so": b"unwanted"}))
    if not native:
        print(app, rid, "manifest and binary only")
        return
    storage = root / "service"
    with subprocess.Popen([exe, "--service", storage], cwd=exe.parent, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, encoding="utf-8", env=env) as process:
        try:
            def manage(command):
                result = subprocess.run([exe, "--manage", storage, command], cwd=exe.parent, env=env,
                                        capture_output=True, timeout=8, check=True)
                return json.loads(result.stdout)
            assert process.stderr.readline().startswith("ATE.NET Runner")
            assert not manage("status")["Listening"]
            manage("exit")
            assert process.wait(8) == 0
        finally:
            if process.poll() is None:
                process.kill()
    print(app, rid, "standalone service, status and shutdown passed")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archives", type=Path, nargs="+")
    args = parser.parse_args()
    folder = HERE.parent / "build" / "validation"
    folder.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(dir=folder) as root:
        for archive in args.archives:
            check(archive.resolve(), Path(root))


if __name__ == "__main__":
    main()
