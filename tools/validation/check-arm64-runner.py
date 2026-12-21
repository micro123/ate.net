"""Run trusted local Studio examples on a Linux ARM64 Headless package under QEMU user mode."""
import argparse
import json
import os
from pathlib import Path
from runpy import run_path
import shlex
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
DEPLOY = run_path(str(ROOT / "tools/deploy.py"))


def run(executable, *args, expected=0, message=None):
    result = subprocess.run([*executable, *args], cwd=ROOT, input=message, capture_output=True,
                            encoding="utf-8", errors="replace", timeout=180)
    if result.returncode != expected:
        raise RuntimeError(f"{args[0]} exited {result.returncode}: {result.stdout} {result.stderr}")
    return result.stdout


def verify(checks, data, expected, managed):
    reports = sorted(data.glob("*/reports/*/result.json"))
    assert len(reports) == len(expected)
    results = {}
    for report in reports:
        item = json.loads(report.read_bytes())["Result"]
        assert item["Simulation"] and item["EvidenceComplete"] and item["State"] == "Completed"
        assert report.with_name("report.html").stat().st_size > 0
        results[item["StationId"]] = item["Verdict"]
        if managed:
            assert len(item["Steps"]) == 9 and len(item["Operations"]) == 14
    assert results == expected, results
    print(run(checks, "--verify-batch", data).strip(), results)


def check(root, args):
    for key in ("DISPLAY", "WAYLAND_DISPLAY", "SIMPLESHARP_NATIVE_DIR"):
        os.environ.pop(key, None)
    os.environ["ATE_DEVICE_EXTENSION_ROOT"] = str(root / "extensions")
    checks = ["dotnet", args.checks.resolve()]
    sysroot = args.sysroot.resolve()
    runtime = args.dotnet_root.resolve()
    qemu = ["qemu-aarch64", "-L", str(sysroot), "-E", "LD_LIBRARY_PATH=" + str(sysroot / "lib"),
            "-E", "DOTNET_ROOT_ARM64=" + str(runtime), "-E", "DOTNET_ROOT=" + str(runtime),
            "-E", "DOTNET_PROCESSOR_COUNT=4"]
    for path, app, rid in [(args.studio, "Ate.Studio", "linux-x64"),
                           (args.runner, "Ate.Runner.Headless", "linux-arm64")]:
        _, meta = DEPLOY["read_archive"](path)
        if (meta["app"], meta["rid"]) != (app, rid):
            raise ValueError(f"Expected {app} for {rid}")
    run(checks, "--domain-fixtures", root)
    domains = [root / (name + ".atedomain") for name in ("Meter", "Efficiency")]
    for domain in domains:
        DEPLOY["pack_domain"](domain.with_suffix(".atelib"), domain)
    studio = [DEPLOY["install"](root / "studio", args.studio, domains=domains)]
    runner = [*qemu, DEPLOY["install"](root / "runner", args.runner, domains=domains)]
    assert run(runner, "--domains").count("Runtime") == 2
    request = {"Action": "scalar", "Value": 2.5, "Expression": "input * 2"}
    reply = json.loads(run(runner, "--script-worker", message=json.dumps(request) + "\n"))
    assert not reply.get("Error") and reply["Value"] == 5
    run(studio, "--publish-visual", root / "Pure.atevis", root / "packages")
    package, = (root / "packages").glob("*.atepkg")
    serials = ["SIM-" + id_ for id_ in "ABCD"]
    verdicts = dict.fromkeys("ABCD", "Pass")
    # LoadSweep injects an out-of-limit reading on D.
    run(runner, "--run", package, root / "visual", *serials, expected=1)
    verify(checks, root / "visual", {**verdicts, "D": "Fail"}, managed=False)

    # On hosts without binfmt_misc a child cannot execute the foreign apphost directly.
    # Only the disposable second installation gets a launcher. Both processes use
    # the original ARM64 apphost and assemblies, with the production deadlines.
    entry = DEPLOY["install"](root / "managed-runner", args.runner)
    raw = entry.rename(entry.with_suffix(entry.suffix + ".arm64"))
    entry.write_text("#!/bin/sh\nexec " + shlex.join([*qemu, str(raw)]) + ' "$@"\n', encoding="utf-8")
    entry.chmod(0o700)
    managed = root / "managed.atepkg"
    with tempfile.TemporaryDirectory(dir=root) as workspace:
        project = Path(workspace) / "Sweep"
        run(studio, "--create-managed", project)
        run(studio, "--publish-managed", project, "1", managed)
    run([entry], "--run", managed, root / "managed", *serials)
    verify(checks, root / "managed", verdicts, managed=True)

    if args.device_system:
        directory = root / "device"
        directory.mkdir()
        installed = {"Ate.Studio": studio, "Ate.Runner.Headless": [entry]}

        def execute(host, *options, expected=0):
            return run(installed[host], *options, expected=expected)

        host_checks = run_path(str(Path(__file__).with_name("check-hosts.py")))
        host_checks["check_dc_module"](execute, directory, [("Ate.Runner.Headless", "uart")])
        verify(checks, directory / "data-Ate.Runner.Headless", {"A": "Pass", "B": "Pass"}, managed=False)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("studio", type=Path)
    parser.add_argument("runner", type=Path)
    parser.add_argument("--device-system", action="store_true",
                        help="also test two stations with four JS drivers each under real process deadlines")
    parser.add_argument("--checks", type=Path, default=ROOT / "build/managed/bin/Ate.Checks/release/Ate.Checks.dll")
    parser.add_argument("--sysroot", type=Path, required=True, help="ARM64 sysroot with loader and shared libraries")
    parser.add_argument("--dotnet-root", type=Path, required=True, help="ARM64 .NET root with host and shared directories")
    folder = ROOT / "build/validation"
    folder.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(dir=folder, prefix="arm64-") as work:
        check(Path(work), parser.parse_args())
