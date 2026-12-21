"""Verify one trusted library across three independent releases, including an actual Headless replay."""
import argparse
import json
import os
from pathlib import Path
import platform
from runpy import run_path
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[2]
BIN = ROOT / "build/managed/bin"
TOOLS = ROOT / "tools/deploy.py"
DEPLOY = run_path(str(TOOLS))
STUDIO, RUNNER, SERVICE = DEPLOY["HOSTS"]
HOST_ENV = {k: v for k, v in os.environ.items() if k not in
            ("DISPLAY", "WAYLAND_DISPLAY", "SIMPLESHARP_NATIVE_DIR", "ATE_DEVICE_EXTENSION_ROOT")}


def command(*args, expected=0, desktop=False):
    result = subprocess.run(args, cwd=ROOT, env=None if desktop else HOST_ENV, capture_output=True,
                            encoding="utf-8", errors="replace", timeout=120)
    if result.returncode != expected:
        raise AssertionError(f"{args[0]} returned {result.returncode}: {result.stdout} {result.stderr}")
    return (result.stdout + result.stderr).strip()


def deploy(*args, fail=False):
    return command(sys.executable, TOOLS, *args, expected=2 if fail else 0)


def dll(name):
    return BIN / name / "release" / (name + ".dll")


def results(folder):
    facts = {}
    for report in folder.glob("*/reports/*/result.json"):
        row = json.loads(report.read_bytes())["Result"]
        assert row["Simulation"] and row["EvidenceComplete"] and row["State"] == "Completed" and row["Verdict"] == "Pass"
        assert report.with_name("report.html").stat().st_size > 0
        outputs, = [s["Outputs"] for s in row["Steps"] if "extensionHash" in s["Outputs"]]
        assert len(outputs["out_spectrum"]["value"]) == 8 and outputs["out_thd"]["unit"] == "%"
        facts[row["StationId"]] = row["PlanHash"], row["Inputs"], row["Verdict"], outputs
    assert set(facts) == set("ABCD")
    return facts


def validate(root, rid, checks, capture, cross_rids):
    command("dotnet", dll("Ate.Harmonics"), "--stage", root)
    library = root / "Harmonics.atelib"
    source = root / "Harmonics.atevis"
    audio = root / "Harmonics.atedomain"
    viewer = dll("Ate.Harmonics.Viewer")
    designer = dll("Ate.Harmonics.Designer")
    registry = root / "extensions"
    deploy("pack-domain", library, audio, fail=True)
    deploy("pack-domain", library, audio, "--extensions", registry, "--viewer", viewer, "--designer", viewer, fail=True)
    options = ("--extensions", registry, "--viewer", viewer, "--designer", designer)
    deploy("pack-domain", library, audio, *options)
    second = root / "copy.atedomain"
    deploy("pack-domain", library, second, *options)
    assert second.read_bytes() == audio.read_bytes()
    with zipfile.ZipFile(audio) as archive:
        contents = {key: archive.read(key) for key in archive.namelist()}
    assert len(contents) == 6 and contents["Runtime/library.atelib"] == library.read_bytes()
    for target in cross_rids:
        release = DEPLOY["collect_host"](SERVICE, "domain-check", target)
        DEPLOY["pack"](SERVICE, release, root)
        archive = root / (SERVICE + "-" + target + ".zip")
        exe = Path(deploy("install", archive, root / target, "--domain", audio))
        assert Path(deploy("locate", root / target)) == exe
        assert not list((exe.parent / "domains").glob("*.dll")) and not (exe.parent / "Ate.Controls.dll").exists()
        assert not list(exe.parent.glob("SimpleSharp.Gui*"))
        assert {p.name: p.read_bytes() for p in (exe.parent / "extensions").iterdir()} == {
            p.name: p.read_bytes() for p in registry.iterdir()}
        print(SERVICE, target, "package and installed files verified, no execution")
    command("dotnet", checks, "--domain-fixtures", root, desktop=True)
    meter, efficiency = root / "Meter.atedomain", root / "Efficiency.atedomain"
    for dest in (meter, efficiency):
        deploy("pack-domain", dest.with_suffix(".atelib"), dest)
        with zipfile.ZipFile(dest) as archive:
            assert set(archive.namelist()) == {"manifest.json", "Runtime/library.atelib"}

    hosts = {}
    archives = {}
    for host, roles in ((STUDIO, "Runtime · Viewer · Designer"), (RUNNER, "Runtime · Viewer"), (SERVICE, "Runtime")):
        release = DEPLOY["collect_host"](host, "domain-check", rid)
        DEPLOY["pack"](host, release, root)
        archive = archives[host] = root / (host + "-" + rid + ".zip")
        home = root / host
        bare = Path(deploy("install", archive, home))
        assert "未安装" in command(bare, "--domains")
        exe = Path(deploy("install", archive, home, "--domain", audio))
        assert exe != bare and Path(deploy("install", archive, home, "--domain", audio)) == exe
        assert roles + "  " in command(exe, "--domains")
        files = list((exe.parent / "domains").glob("*.dll"))
        expected = set()
        if host != SERVICE:
            expected.add(viewer.read_bytes())
        if host == STUDIO:
            expected.add(designer.read_bytes())
        assert {p.read_bytes() for p in files} == expected
        assert {p.name for p in (exe.parent / "extensions").iterdir()} == {p.name for p in registry.iterdir()}
        if host == SERVICE:
            assert not (exe.parent / "Ate.Controls.dll").exists() and not list(exe.parent.glob("SimpleSharp.Gui*"))
        assert Path(deploy("rollback", home)) == bare
        assert Path(deploy("rollback", home)) == exe
        hosts[host] = exe
        print(host, roles, "verified, idempotent installation and rollback passed")

    # A Studio-only update must not produce a new installation or replace the prior rollback target on a Runner.
    playback = root / "playback.atedomain"
    runtime = root / "runtime.atedomain"
    deploy("export-domain", audio, audio, "--app", SERVICE, fail=True)
    for host, target in ((RUNNER, playback), (SERVICE, runtime)):
        deploy("export-domain", audio, target, "--app", host)
        deploy("pack-domain", library, second, "--extensions", registry,
               *(["--viewer", viewer] if host == RUNNER else []))
        assert target.read_bytes() == second.read_bytes()
        with zipfile.ZipFile(target) as archive:
            assert "Desktop/Designer.dll" not in archive.namelist()
            assert ("Desktop/Viewer.dll" in archive.namelist()) == (host == RUNNER)
            assert all(archive.read(k) == body for k, body in contents.items() if k.startswith("Runtime/"))
    for host, bundle in ((SERVICE, runtime), (SERVICE, playback), (RUNNER, playback)):
        assert Path(deploy("install", archives[host], root / host, "--domain", bundle)) == hosts[host]
    viewer_only = Path(deploy("install", archives[STUDIO], root / STUDIO, "--domain", playback))
    assert viewer_only != hosts[STUDIO] and "Designer" not in command(viewer_only, "--domains")
    assert Path(deploy("rollback", root / STUDIO)) == hosts[STUDIO]
    print("Changing optional modules affects only the hosts that install them")

    # An all-method domain has no algorithm node or DLL. Exercise the installed CLIs and the
    # retry path from a committed record, including the intentional station D failure.
    program = root / "program.atevis"
    methods = root / "methods.atelib"
    domain = root / "methods.atedomain"
    command(hosts[STUDIO], "--create-program-example", program)
    command(hosts[STUDIO], "--export-program-library", program, "test.power", "1", methods)
    deploy("pack-domain", methods, domain)
    method_host = Path(deploy("install", archives[SERVICE], root / "method-service", "--domain", domain))
    assert "test.power@1" in command(method_host, "--domains")
    generated = root / "generated.atevis"
    command(hosts[STUDIO], "--create-domain-project", methods, "NewProduct", generated)
    command(hosts[STUDIO], "--publish-visual", generated, root / "method-packages")
    exported, = (root / "method-packages").glob("*.atepkg")
    methods.unlink()
    capabilities = json.loads(command(method_host, "--capabilities", exported))
    assert any(c["Identity"] == "test.power@1" for c in capabilities) and all(c["Available"] for c in capabilities)
    directory = root / "method-data"
    command(method_host, "--run", exported, directory, "A1", "B2", "C3", "D4", expected=1)
    reports = list(directory.glob("*/reports/*/result.json"))
    assert len(reports) == 4
    for report in reports:
        result = json.loads(report.read_bytes())["Result"]
        assert result["State"] == "Completed" and result["EvidenceComplete"]
        assert result["Verdict"] == ("Fail" if result["StationId"] == "D" else "Pass")
    folder = root / "summary"
    deliver = (method_host, "--deliver-json", directory, report.parents[2].name, result["StationRunId"], folder)
    assert command(*deliver) == command(*deliver)
    summary, = folder.glob("*.json")
    assert json.loads(summary.read_bytes())["StationRunId"] == result["StationRunId"]
    print("Program library, template, capability inspection, four stations and idempotent summary passed")

    # The payload stays identical regardless of installed presentation modules.
    libraries_only = Path(deploy("install", archives[STUDIO], root / "legacy", "--extensions", registry))
    command(libraries_only, "--publish-visual", source, root / "without-desktop")
    command(hosts[STUDIO], "--publish-visual", source, root / "packages")
    package, = (root / "packages").glob("*.atepkg")
    previous, = (root / "without-desktop").glob("*.atepkg")
    frozen = package.read_bytes()
    assert previous.read_bytes() == frozen and b".dll" not in frozen and b"Desktop/" not in frozen
    source.unlink()
    serials = ["PART-" + key for key in "ABCD"]
    outcomes = {}
    for host in (RUNNER, SERVICE):
        storage = root / (host + "-results")
        command(hosts[host], "--run", package, storage, *serials)
        outcomes[host] = results(storage)
    assert outcomes[RUNNER] == outcomes[SERVICE] and package.read_bytes() == frozen
    print("One unchanged package, four stations, matching plan, verdict, spectrum, THD and algorithm identity")
    command("dotnet", checks, "--domain-ui", *(hosts[k].parent for k in (STUDIO, RUNNER, SERVICE)),
            root / (SERVICE + "-results"), *(["--capture"] if capture else []), desktop=True)
    print("Offscreen reference, editor, undo, review of Headless evidence and viewer fallback passed")

    for case, name in (("damaged", "Desktop/Viewer.dll"), ("missing", "Runtime/library.atelib"),
                       ("unexpected", "Desktop/Unknown.dll")):
        altered = contents.copy()
        if case == "missing":
            del altered[name]
        else:
            altered[name] = altered.get(name, b"") + b"changed"
        bad = root / (case + ".atedomain")
        with zipfile.ZipFile(bad, "w") as output:
            for entry, body in altered.items():
                output.writestr(entry, body)
        deploy("install", archives[SERVICE], root / SERVICE, "--domain", bad, fail=True)
        deploy("export-domain", bad, second, "--app", SERVICE, fail=True)
    for extra in (("--domain", efficiency), ("--domain", audio, "--domain", audio)):
        deploy("install", archives[SERVICE], root / SERVICE, *extra, fail=True)
    assert Path(deploy("install", archives[SERVICE], root / SERVICE, "--domain", audio,
                       "--extensions", registry)) == hosts[SERVICE]
    conflict = root / "conflict"
    conflict.mkdir()
    descriptor = json.loads(next(registry.glob("*.ateext")).read_bytes())
    image = designer.read_bytes()
    stem = descriptor["Module"]["Digest"] = DEPLOY["digest"](image).upper()
    (conflict / (stem + ".ateext")).write_bytes(DEPLOY["encode"](descriptor))
    (conflict / (stem + ".dll")).write_bytes(image)
    assert "different images" in deploy("install", archives[SERVICE], root / SERVICE,
                                        "--domain", audio, "--extensions", conflict, fail=True)
    assert Path(deploy("locate", root / SERVICE)) == hosts[SERVICE]
    bad_view = next((hosts[RUNNER].parent / "domains").glob("*.dll"))
    bad_view.write_bytes(bad_view.read_bytes() + b"corrupt")
    deploy("locate", root / RUNNER, fail=True)
    command(hosts[RUNNER], "--domains", expected=2)
    print("Tampering, missing dependencies, extra files and conflicting installation rejected")

    # The CLR references are checked without running the extension or requiring a display.
    wrong = root / "wrong.atedomain"
    deploy("pack-domain", library, wrong, "--extensions", registry, "--viewer", designer)
    wrong_host = Path(deploy("install", archives[STUDIO], root / "wrong", "--domain", wrong))
    assert "IDomainViewer" in command(wrong_host, "--domains", expected=2)

    mixed = root / "Mixed.atedomain"
    deploy("pack-domain", root / "Mixed.atelib", mixed, "--extensions", root / "mixed")
    hybrid = Path(deploy("install", archives[STUDIO], root / "mixed-host", "--domain", mixed))
    assert "Runtime" in command(hybrid, "--domains", expected=2)
    assert "Runtime" in command(hybrid, "--publish-visual", root / "Mixed.atevis", root / "invalid", expected=2)
    assert not list((root / "invalid").glob("*.atepkg"))
    print("Runtime with desktop dependencies blocked at verification and publication")

    pcs = root / "pcs"
    command("dotnet", dll("Ate.Pcs.Analysis"), "--stage", pcs)
    bundle = root / "PCS.atedomain"
    deploy("pack-domain", pcs / "PCS.atelib", bundle, "--extensions", pcs / "extensions")
    combined = Path(deploy("install", archives[SERVICE], root / SERVICE, "--domain", audio, "--domain", bundle))
    listing = command(combined, "--domains")
    assert "demo.audio@1" in listing and "pcs.inspections@1" in listing and listing.count("Runtime") == 2
    assert not list((combined.parent / "domains").glob("*.dll"))
    assert Path(deploy("rollback", root / SERVICE)) == hosts[SERVICE]
    print("Wrong desktop contract diagnosed, PCS and harmonics installed side by side without desktop modules")

    pure = {}
    for host in (STUDIO, SERVICE):
        exe = Path(deploy("install", archives[host], root / ("pure-" + host),
                          "--domain", efficiency, "--domain", meter))
        assert not (exe.parent / "extensions").exists() and not list((exe.parent / "domains").glob("*.dll"))
        assert command(exe, "--domains").count("Runtime") == 2
        pure[host] = exe
    rejected = root / "rejected"
    assert "ate.harmonics" in command(pure[SERVICE], "--run", package, rejected, *serials, expected=2)
    assert not list(rejected.glob("*/reports/*/result.json"))
    command(pure[STUDIO], "--publish-visual", root / "Pure.atevis", root / "pure-packages")
    plain, = (root / "pure-packages").glob("*.atepkg")
    # LoadSweep deliberately injects an out-of-tolerance measurement at station D.
    command(pure[SERVICE], "--run", plain, root / "pure-data", *serials, expected=1)
    reports = [json.loads(p.read_bytes())["Result"] for p in (root / "pure-data").glob("*/reports/*/result.json")]
    assert len(reports) == 4 and all(r["State"] == "Completed" and r["EvidenceComplete"] for r in reports)
    assert {r["StationId"]: r["Verdict"] for r in reports} == {"A":"Pass", "B":"Pass", "C":"Pass", "D":"Fail"}
    print("Unmet managed requirement blocked, two declarative libraries ran without any extension assembly")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--checks", type=Path, default=BIN / "Ate.Checks/debug/Ate.Checks.dll")
    parser.add_argument("--capture", action="store_true")
    parser.add_argument("--cross-rid", choices=DEPLOY["RIDS"], action="append", default=[],
                        help="also inspect a published Headless installation without executing it")
    args = parser.parse_args()
    assert platform.machine().lower() in ("x86_64", "amd64") and platform.system() in ("Windows", "Linux")
    directory = ROOT / "build/validation"
    directory.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=directory, prefix="domains-") as work:
        validate(Path(work), "win-x64" if os.name == "nt" else "linux-x64", args.checks.resolve(), args.capture,
                 args.cross_rid)
