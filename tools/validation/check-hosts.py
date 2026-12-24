"""Verify trusted host archives, script workers and the local headless service without a display."""
import argparse
from hashlib import sha256
import json
import math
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


def check(archive, root, installed):
    data, meta = deploy["read_archive"](archive)
    rid, app = meta["rid"], meta["app"]
    assert meta["format"] == deploy["PORTABLE"]
    exe = deploy["install"](root / (app + "-" + rid), archive)
    assert exe.name == meta["entry"]
    reject(lambda: deploy["verify"]({**data, "Ate.Checks.dll": b"extra"}))
    reject(lambda: deploy["verify"]({**data, exe.name: b"wrong machine"}))
    scope = "Ate.Instruments.Zus.dll"
    if scope in data:
        assert app in deploy["APPS"] and meta["readOnlyInstruments"] == ["zus.scope"]
        reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != scope}))
        if app == "Ate.Studio":
            graph = json.loads(data[app + ".deps.json"])
            targets = graph["targets"][graph["runtimeTarget"]["name"]]
            studio, = [v for k, v in targets.items() if k.startswith("Ate.Studio/")]
            studio["dependencies"].pop("Ate.Instruments.Zus")
            partial = {k: v for k, v in data.items() if k != deploy["MANIFEST"]}
            partial[app + ".deps.json"] = json.dumps(graph).encode()
            reject(lambda: deploy["host_checklist"](partial, app, meta["version"], rid))
    else:
        assert "readOnlyInstruments" not in meta
        reject(lambda: deploy["verify"]({**data, scope: b"unexpected scope driver"}))
    bench = {name + ".dll" for name in deploy["DESKTOP_ADAPTERS"]}
    if "Ate.Desktop.Instruments.dll" in data:
        assert app in deploy["APPS"] and bench <= data.keys() and scope in data
        assert not meta["simulationOnly"] and meta["manualInstrumentTests"] == [
            "signal.dual-generator", "measurement.waveform-recorder"]
        for omit in bench:
            reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != omit}))
        for owner, dependency in ((app, "Ate.Desktop.Instruments"),
                                  ("Ate.Desktop.Instruments", "Ate.Instruments.Fy3900"),
                                  ("Ate.Desktop.Instruments", "Ate.Instruments.Zus")):
            graph = json.loads(data[app + ".deps.json"])
            targets = graph["targets"][graph["runtimeTarget"]["name"]]
            entry, = [v for k, v in targets.items() if k.startswith(owner + "/")]
            entry["dependencies"].pop(dependency)
            partial = {k: v for k, v in data.items() if k != deploy["MANIFEST"]}
            partial[app + ".deps.json"] = json.dumps(graph).encode()
            reject(lambda: deploy["host_checklist"](partial, app, meta["version"], rid))
    else:
        assert meta["simulationOnly"] and "manualInstrumentTests" not in meta
        reject(lambda: deploy["verify"]({**data, "Ate.Instruments.Fy3900.dll": b"unexpected generator driver"}))
    compiler = {"Microsoft.CodeAnalysis.dll", "Microsoft.CodeAnalysis.CSharp.dll"}
    if app == "Ate.Studio" and compiler.intersection(data):
        assert compiler <= data.keys()
        for omit in compiler:
            reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != omit}))
    elif app != "Ate.Studio":
        assert compiler.isdisjoint(data)
        reject(lambda: deploy["verify"]({**data, **dict.fromkeys(compiler, b"authoring only")}))
    authoring = {name + ".dll" for name in deploy["AUTHORING"]}
    measurement = "SimpleSharp.Gui.Measurement.dll"
    if "SimpleSharp.TestEngine.Results.dll" in data:
        required = {name + ".dll" for name in deploy["SHARED_RESULTS"]}
        if app == "Ate.Studio":
            required.update(authoring | compiler)
        if app != deploy["HEADLESS"]:
            required.add(measurement)
        assert required <= data.keys()
        for omit in required:
            reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != omit}))
    if app != "Ate.Studio":
        assert authoring.isdisjoint(data)
        for extra in authoring:
            reject(lambda: deploy["verify"]({**data, extra: b"authoring only"}))
    if app == deploy["HEADLESS"]:
        assert not any(name.startswith("SimpleSharp.Gui") for name in data)
        reject(lambda: deploy["verify"]({**data, measurement: b"desktop only"}))
    local = {"AMD64": "x64", "x86_64": "x64", "arm64": "arm64", "aarch64": "arm64"}.get(platform.machine())
    native = rid == (("win-" if os.name == "nt" else "linux-") + str(local))
    env = {k: v for k, v in os.environ.items() if k not in {"DISPLAY", "WAYLAND_DISPLAY", "SIMPLESHARP_NATIVE_DIR"}}
    if native:
        check_worker(exe, env)
        installed[app] = exe
        print(app, rid, "standalone script worker passed")
    if "Ate.DeviceRuntime.dll" in data:
        if "Ate.DeviceSdk.dll" in data:
            reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != "Ate.DeviceSdk.dll"}))
            graph = json.loads(data[app + ".deps.json"])
            targets = graph["targets"][graph["runtimeTarget"]["name"]]
            engine, = [v for k, v in targets.items() if k.startswith("Ate.Engine/")]
            engine["dependencies"].pop("Ate.DeviceSdk")
            partial = {k: v for k, v in data.items() if k != deploy["MANIFEST"]}
            partial[app + ".deps.json"] = json.dumps(graph).encode()
            reject(lambda: deploy["host_checklist"](partial, app, meta["version"], rid))
        for required in ("Ate.DeviceRuntime.dll", "Ate.Power.dll", "SimpleSharp.TestEngine.Communication.dll"):
            reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != required}))
        if "Ate.Instruments.dll" in data:
            reject(lambda: deploy["verify"]({k: v for k, v in data.items() if k != "Ate.Instruments.dll"}))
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


def check_dc_module(run, root, hosts):
    """Use the same Studio sample and station profile on native and emulated hosts."""
    source = root / "DcModule.atevis"
    run("Ate.Studio", "--create-device-example", source)
    original = source.read_bytes()
    run("Ate.Studio", "--create-device-example", source, expected=2)
    assert source.read_bytes() == original
    run("Ate.Studio", "--publish-visual", source, root / "packages")
    package, = (root / "packages").glob("*.atepkg")
    source.unlink()
    for host, transport in hosts:
        profile = root / (host + ".atestations")
        stations = ["A", "B"]
        profile.write_text(json.dumps({
            "Schema": 2, "Stations": stations, "Mode": "Batch", "MaxParallel": 2,
            "Mappings": [{"Role": "supply", "Resource": "rail-" + station, "Access": "Exclusive",
                          "Capacity": 1, "Ports": {station: 1}, "Connection": {"Transport": transport}}
                         for station in stations]}), encoding="utf-8")
        storage = root / ("data-" + host)
        run(host, "--stations", profile, "--run", package, storage, "ITEM-A", "ITEM-B")
        reports = sorted(storage.glob("*/reports/*/result.json"))
        assert len(reports) == len(stations), host
        devices = {}
        for report in reports:
            result = json.loads(report.read_bytes())["Result"]
            devices[result["StationId"]] = result["DutId"]
            assert result["Simulation"] and result["EvidenceComplete"] and result["Verdict"] == "Pass"
            assert result["State"] == "Completed" and len(result["Steps"]) == 45 and len(result["Operations"]) == 24
            assert {op["Role"] for op in result["Operations"]} == {"supply", "load", "meter", "probe"}
            assert report.with_name("report.html").stat().st_size > 0
        assert devices == {station: "ITEM-" + station for station in stations}, devices
        print(host, "four-device simulation,", transport, "two stations and reports passed")


def check_device_system(installed, root):
    """Use the installed Studio and two independent Runner installations, without any build-tree assemblies."""
    missing = set(deploy["HOSTS"]) - installed.keys()
    if missing:
        raise ValueError("missing native hosts for device check: " + ", ".join(sorted(missing)))
    env = {k: v for k, v in os.environ.items() if k not in {"DISPLAY", "WAYLAND_DISPLAY", "SIMPLESHARP_NATIVE_DIR"}}
    env["ATE_DEVICE_EXTENSION_ROOT"] = str(root / "extensions")

    def run(host, *args, expected=0):
        exe = installed[host]
        proc = subprocess.run([exe, *args], cwd=exe.parent, env=env, timeout=90,
                              capture_output=True, encoding="utf-8", errors="replace")
        if proc.returncode != expected:
            raise AssertionError(f"{host} returned {proc.returncode}: {proc.stderr} {proc.stdout}")

    check_dc_module(run, root, [("Ate.Runner", "tcp"), ("Ate.Runner.Headless", "uart")])

    for command, name, minimum, roles in [
            ("--create-instrument-example", "InstrumentCircuit", 4, {"source", "matrix", "relay", "volts", "amps", "power", "scope", "oven"}),
            ("--create-signal-example", "FY3900_Scope", 10, {"afg", "scope"}),
            ("--create-protocol-example", "ProtocolCheck", 4, {"busRtu", "busTcp", "can", "sensor"})]:
        source = root / (name + ".atevis")
        run("Ate.Studio", command, source)
        run("Ate.Studio", "--publish-visual", source, root / name)
        package, = (root / name).glob("*.atepkg")
        assert json.loads(package.read_bytes())["MinimumRunner"] == minimum
        source.unlink()
        profile = root / (name + ".atestations")
        profile.write_text(json.dumps({"Schema": 1, "Stations": ["A"], "Mode": "Batch",
                                       "MaxParallel": 1, "Mappings": []}), encoding="utf-8")
        for host in ("Ate.Runner", "Ate.Runner.Headless"):
            storage = root / (host + "-" + name)
            run(host, "--stations", profile, "--run", package, storage, "ITEM-A")
            report, = storage.glob("*/reports/*/result.json")
            result = json.loads(report.read_bytes())["Result"]
            assert result["Simulation"] and result["Verdict"] == "Pass" and result["State"] == "Completed"
            assert {op["Role"] for op in result["Operations"]} == roles
            assert report.with_name("report.html").stat().st_size > 0
            print(host, name, "installed host and report passed")


def check_managed(installed, root):
    """Author through installed Studio, then run each binary without the workspace or a compiler on PATH."""
    missing = set(deploy["HOSTS"]) - installed.keys()
    if missing:
        raise ValueError("missing native hosts for C# check: " + ", ".join(sorted(missing)))
    env = {k: v for k, v in os.environ.items() if k not in {"DISPLAY", "WAYLAND_DISPLAY", "SIMPLESHARP_NATIVE_DIR"}}
    env["PATH"] = str(Path(os.environ["SystemRoot"]) / "System32") if os.name == "nt" else ""

    def run(host, *args, expected=0):
        exe = installed[host]
        proc = subprocess.run([exe, *args], cwd=exe.parent, env=env, timeout=35,
                              capture_output=True, encoding="utf-8", errors="replace")
        if proc.returncode != expected:
            raise AssertionError(f"{host} {args[0]} returned {proc.returncode}: {proc.stderr} {proc.stdout}")
        return proc

    package = root / "Sweep-v1.atepkg"
    overload = root / "Sweep-v2.atepkg"
    with tempfile.TemporaryDirectory(dir=root) as workspace:
        project = Path(workspace) / "Sweep"
        run("Ate.Studio", "--create-managed", project)
        run("Ate.Studio", "--create-managed", project, expected=2)
        run("Ate.Studio", "--check-managed", project)
        for path in (package, project / "repeat.atepkg"):
            run("Ate.Studio", "--publish-managed", project, "1", path)
        assert package.read_bytes() == (project / "repeat.atepkg").read_bytes()
        lab = project / "lab.json"
        plan = json.loads(lab.read_bytes())
        plan["Sequence"][-1]["Argument"] = 2
        lab.write_text(json.dumps(plan), encoding="utf-8")
        run("Ate.Studio", "--publish-managed", project, "2", overload)
        run("Ate.Studio", "--publish-managed", project, "2", package, expected=2)
        flow = project / "LoadSweep.cs"
        flow.write_text(flow.read_text(encoding="utf-8").replace("bench.Nominal", "new Amperes(5)"), encoding="utf-8")
        bad = run("Ate.Studio", "--check-managed", project, expected=2)
        assert "CS1503" in bad.stderr and "LoadSweep.cs(" in bad.stderr, bad.stderr
        run("Ate.Studio", "--publish-managed", project, "3", root / "bad.atepkg", expected=2)
        assert not (root / "bad.atepkg").exists()

    assert not project.exists()
    damaged = root / "damaged.atepkg"
    data = json.loads(package.read_bytes())
    assert data["Format"] == "ATE.NET/ManagedSimulation/1"
    data["Release"]["Managed"]["Procedure"]["Pdb"] = ""
    damaged.write_text(json.dumps(data), encoding="utf-8")
    for host in ("Ate.Runner", "Ate.Runner.Headless"):
        folder = installed[host].parent
        assert not any(f.name.startswith(("Microsoft.CodeAnalysis", "Ate.Studio", "BenchSdk", "Meter.", "LoadSweep."))
                       or f.suffix in {".cs", ".csproj"} for f in folder.rglob("*"))
        rejected = root / (host + "-rejected")
        run(host, "--run", damaged, rejected, "A", "B", "C", "D", expected=2)
        assert not rejected.exists()
        for version, path in enumerate((package, overload), 1):
            info = json.loads(path.read_bytes())["Release"]
            assert info["Version"] == version and info["Managed"]["Contract"] == "DC/1"
            storage = root / f"{host}-managed-{version}"
            run(host, "--run", path, storage, "CS-A", "CS-B", "CS-C", "CS-D", expected=version - 1)
            reports = sorted(storage.glob("*/reports/*/result.json"))
            assert len(reports) == 4
            for station, report in zip("ABCD", reports):
                r = json.loads(report.read_bytes())["Result"]
                assert r["Simulation"] and r["State"] == "Completed" and r["EvidenceComplete"]
                assert r["Verdict"] == ("Pass" if version == 1 else "Fail")
                assert r["StationId"] == station and r["DutId"] == "CS-" + station and r["PlanVersion"] == version
                assert r["Inputs"]["packageId"]["value"] == sha256(path.read_bytes()).hexdigest().upper()
                assert r["Inputs"]["managedImageHash"]["value"] == info["ImageHash"]
                assert r["Inputs"]["sourceHash"]["value"] == info["Digest"]
                assert len(r["Steps"]) == 9 and len(r["Operations"]) == 14
                assert [(op["Role"], op["Operation"]) for op in r["Operations"]] == (
                    [("supply", "setVoltage")] +
                    [("load", "setCurrent"), ("meter", "measureVoltage"), ("meter", "measureCurrent")] * 3 +
                    [("load", "disableInput"), ("supply", "disableOutput"), ("load", "readInput"), ("supply", "readOutput")])
                assert all(op["StateKnown"] and op["Retirement"] and op["CallbackReturned"] for op in r["Operations"])
                assert all(op["Invocation"]["StepPath"] == "cleanup/managed-off" for op in r["Operations"][-4:])
                for i, amps in enumerate((0, .5, version)):
                    volts = 4.99 - .03 * amps
                    for step, unit, target in zip(r["Steps"][3*i:3*i+3], "VAW", (volts, amps, volts * amps)):
                        output = step["Outputs"]
                        assert output["unit"]["value"] == unit and output["recipeNumber"]["value"] == i + 1
                        assert math.isclose(output["value"]["value"], target, abs_tol=1e-10)
                assert report.with_name("report.html").stat().st_size > 0
            print(host, "frozen C# v" + str(version), "four stations, nine values, shutdown and reports passed")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--device-system", action="store_true", help="exercise all three native hosts with a simulated DC module")
    parser.add_argument("--driver-series", type=Path, metavar="CHECKS_DLL",
                        help="exercise model-specific steps and waveform packages in both installed Runners")
    parser.add_argument("--managed", action="store_true", help="compile a C# project and run frozen packages in both installed Runners")
    parser.add_argument("archives", type=Path, nargs="+")
    args = parser.parse_args()
    folder = HERE.parent / "build" / "validation"
    folder.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(dir=folder) as root:
        installed = {}
        for archive in args.archives:
            check(archive.resolve(), Path(root), installed)
        if args.device_system:
            check_device_system(installed, Path(root))
        if args.driver_series:
            env = {k: v for k, v in os.environ.items() if k not in {"DISPLAY", "WAYLAND_DISPLAY", "SIMPLESHARP_NATIVE_DIR"}}
            subprocess.run(["dotnet", args.driver_series.resolve(), "--driver-series",
                            installed["Ate.Runner"], installed["Ate.Runner.Headless"]],
                           cwd=HERE.parent, env=env, check=True, timeout=360)
        if args.managed:
            check_managed(installed, Path(root))


if __name__ == "__main__":
    main()
